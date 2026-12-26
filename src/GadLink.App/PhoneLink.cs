using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace GadLink.App;

/// <summary>
/// Phone side of GadLink, both directions:
/// - PC controls phone: mirror + control through scrcpy over adb
///   (USB or wireless debugging), no companion app on the phone.
/// - Phone controls PC: a token-protected touchpad/keyboard web page
///   served on the LAN; the phone just opens it in its browser.
/// </summary>
public sealed class PhoneLink : IDisposable
{
    public const int TouchpadPort = 47823;

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Process? _scrcpy;

    public string TouchpadToken { get; } =
        Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6))
            .ToLowerInvariant();
    public bool TouchpadRunning => _listener?.IsListening == true;

    public event Action<string>? Log;

    // ---------------------------------------------------------- PC -> phone

    public static string? FindScrcpy()
    {
        var candidates = new List<string>();
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(';'))
            if (dir.Length > 0) candidates.Add(Path.Combine(dir, "scrcpy.exe"));
        var winget = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WinGet", "Packages");
        if (Directory.Exists(winget))
        {
            foreach (var dir in Directory.EnumerateDirectories(winget, "*scrcpy*"))
            {
                candidates.AddRange(Directory.EnumerateFiles(
                    dir, "scrcpy.exe", SearchOption.AllDirectories));
            }
        }
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "scrcpy", "scrcpy.exe"));
        return candidates.FirstOrDefault(File.Exists);
    }

    public static string? FindAdb(string? scrcpyPath)
    {
        if (scrcpyPath is not null)
        {
            var beside = Path.Combine(Path.GetDirectoryName(scrcpyPath)!, "adb.exe");
            if (File.Exists(beside)) return beside;
        }
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(';'))
        {
            if (dir.Length == 0) continue;
            var candidate = Path.Combine(dir, "adb.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static async Task<string> RunCaptureAsync(string exe, string args)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(psi)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (output + error).Trim();
    }

    /// <summary>Serials of adb devices in "device" state (deduplicated by base serial).</summary>
    public async Task<List<string>> ListPhonesAsync()
    {
        var adb = FindAdb(FindScrcpy());
        if (adb is null) return new List<string>();
        var output = await RunCaptureAsync(adb, "devices");
        var serials = new List<string>();
        foreach (var line in output.Split('\n'))
        {
            var parts = line.Trim().Split('\t', ' ');
            if (parts.Length >= 2 && parts[1] == "device")
                serials.Add(parts[0]);
        }
        // Same phone over USB + WiFi shows twice; keep one entry per base id.
        return serials
            .GroupBy(s => s.Replace("adb-", "").Split('-')[0])
            .Select(g => g.First())
            .ToList();
    }

    public async Task<string> PairPhoneAsync(string ipPort, string code)
    {
        var adb = FindAdb(FindScrcpy());
        if (adb is null) return "adb tidak ditemukan. Pasang scrcpy dulu (winget install Genymobile.scrcpy).";
        return await RunCaptureAsync(adb, $"pair {ipPort} {code}");
    }

    public async Task StartMirrorAsync()
    {
        var scrcpy = FindScrcpy();
        if (scrcpy is null)
        {
            Log?.Invoke("scrcpy belum terpasang. Pasang dengan: winget install Genymobile.scrcpy");
            return;
        }
        var phones = await ListPhonesAsync();
        if (phones.Count == 0)
        {
            Log?.Invoke("HP belum terdeteksi adb. Sambungkan USB, atau nyalakan Wireless debugging di HP lalu pairing pakai kode di bawah.");
            return;
        }
        if (_scrcpy is { HasExited: false })
        {
            Log?.Invoke("Mirror HP sudah jalan.");
            return;
        }
        var psi = new ProcessStartInfo(scrcpy,
            $"-s {phones[0]} --window-title \"GadLink HP\" --stay-awake")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        _scrcpy = Process.Start(psi);
        Log?.Invoke($"Mirror HP jalan ({phones[0]}). Kendalikan HP dari jendela GadLink HP.");
    }

    public void StopMirror()
    {
        try
        {
            if (_scrcpy is { HasExited: false }) _scrcpy.Kill();
        }
        catch { /* already gone */ }
        _scrcpy = null;
    }

    // ---------------------------------------------------------- phone -> PC

    public string TouchpadUrl()
    {
        var ip = LocalLanIp() ?? "127.0.0.1";
        return $"http://{ip}:{TouchpadPort}/?t={TouchpadToken}";
    }

    private static string? LocalLanIp()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback) continue;
            foreach (var addr in nic.GetIPProperties().UnicastAddresses)
            {
                if (addr.Address.AddressFamily == AddressFamily.InterNetwork
                    && !addr.Address.ToString().StartsWith("100.")) // skip Tailscale CGNAT
                    return addr.Address.ToString();
            }
        }
        return null;
    }

    public void StartTouchpad()
    {
        if (TouchpadRunning) return;
        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://+:{TouchpadPort}/");
        try
        {
            _listener.Start();
        }
        catch (HttpListenerException)
        {
            // Binding all interfaces needs a URL ACL; fall back to localhost
            // plus the LAN IP explicitly.
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://127.0.0.1:{TouchpadPort}/");
            var ip = LocalLanIp();
            if (ip is not null) _listener.Prefixes.Add($"http://{ip}:{TouchpadPort}/");
            _listener.Start();
        }
        _cts = new CancellationTokenSource();
        _ = ServeLoop(_cts.Token);
        Log?.Invoke($"Touchpad HP aktif: buka {TouchpadUrl()} di browser HP.");
    }

    public void StopTouchpad()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); } catch { /* already stopped */ }
        _listener = null;
    }

    private async Task ServeLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _listener is not null)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }
            _ = HandleRequest(context);
        }
    }

    private async Task HandleRequest(HttpListenerContext context)
    {
        try
        {
            var request = context.Request;
            var query = request.QueryString;
            if (query["t"] != TouchpadToken)
            {
                context.Response.StatusCode = 403;
                context.Response.Close();
                return;
            }

            switch (request.Url?.AbsolutePath)
            {
                case "/":
                    await Respond(context, TouchpadPage, "text/html; charset=utf-8");
                    break;
                case "/move":
                    InputSender.MoveRel(ParseInt(query["dx"]), ParseInt(query["dy"]));
                    await Respond(context, "ok", "text/plain");
                    break;
                case "/click":
                    var button = ParseInt(query["b"]);
                    InputSender.Button(button, true);
                    InputSender.Button(button, false);
                    await Respond(context, "ok", "text/plain");
                    break;
                case "/scroll":
                    InputSender.Wheel(ParseInt(query["d"]), false);
                    await Respond(context, "ok", "text/plain");
                    break;
                case "/type":
                    using (var reader = new StreamReader(request.InputStream, Encoding.UTF8))
                        InputSender.TypeText(await reader.ReadToEndAsync());
                    await Respond(context, "ok", "text/plain");
                    break;
                case "/key":
                    InputSender.Key(ParseInt(query["vk"]), 0, true, false);
                    InputSender.Key(ParseInt(query["vk"]), 0, false, false);
                    await Respond(context, "ok", "text/plain");
                    break;
                default:
                    context.Response.StatusCode = 404;
                    context.Response.Close();
                    break;
            }
        }
        catch
        {
            try { context.Response.Close(); } catch { /* client gone */ }
        }
    }

    private static int ParseInt(string? value) =>
        int.TryParse(value, out var parsed) ? parsed : 0;

    private static async Task Respond(HttpListenerContext context, string body, string type)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        context.Response.ContentType = type;
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }

    private const string TouchpadPage = """
        <!DOCTYPE html>
        <html lang="id"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1, user-scalable=no">
        <title>GadLink Touchpad</title>
        <style>
        body{margin:0;background:#0b1220;color:#e6edf3;font-family:sans-serif;touch-action:none}
        #pad{height:62vh;margin:12px;border:2px solid #14b8a6;border-radius:16px;
        display:flex;align-items:center;justify-content:center;color:#5eead4;font-size:18px}
        .row{display:flex;gap:10px;margin:0 12px 12px}
        button{flex:1;padding:16px;font-size:16px;border-radius:12px;border:1px solid #1e293b;
        background:#111c30;color:#e6edf3}
        input{flex:3;padding:14px;font-size:16px;border-radius:12px;border:1px solid #1e293b;
        background:#111c30;color:#e6edf3}
        </style></head><body>
        <div id="pad">Geser jari = gerakkan kursor PC<br>Ketuk = klik kiri · tahan = klik kanan</div>
        <div class="row">
          <button onclick="clickBtn(0)">Klik kiri</button>
          <button onclick="clickBtn(1)">Klik kanan</button>
          <button onclick="scrollBy(240)">Scroll atas</button>
          <button onclick="scrollBy(-240)">Scroll bawah</button>
        </div>
        <div class="row">
          <input id="text" placeholder="Ketik untuk PC...">
          <button onclick="sendText()">Kirim</button>
          <button onclick="sendKey(13)">Enter</button>
          <button onclick="sendKey(8)">Hapus</button>
        </div>
        <script>
        const t=new URLSearchParams(location.search).get('t');
        const pad=document.getElementById('pad');
        let last=null,downAt=0,moved=0;
        function post(path,body){fetch(path+(path.includes('?')?'&':'?')+'t='+t,{method:'POST',body:body||''});}
        function clickBtn(b){post('/click?b='+b);}
        function scrollBy(d){post('/scroll?d='+d);}
        function sendKey(vk){post('/key?vk='+vk);}
        function sendText(){const i=document.getElementById('text');post('/type',i.value);i.value='';}
        pad.addEventListener('touchstart',e=>{const p=e.touches[0];last=[p.clientX,p.clientY];downAt=Date.now();moved=0;});
        pad.addEventListener('touchmove',e=>{e.preventDefault();const p=e.touches[0];
          if(e.touches.length===2){post('/scroll?d='+Math.round((p.clientY-last[1])*3));}
          else{const dx=Math.round((p.clientX-last[0])*2.2),dy=Math.round((p.clientY-last[1])*2.2);
          moved+=Math.abs(dx)+Math.abs(dy);if(dx||dy)post('/move?dx='+dx+'&dy='+dy);}
          last=[p.clientX,p.clientY];},{passive:false});
        pad.addEventListener('touchend',()=>{const dt=Date.now()-downAt;
          if(moved<8&&dt<300)clickBtn(0);else if(moved<8&&dt>=600)clickBtn(1);});
        </script></body></html>
        """;

    public void Dispose()
    {
        StopMirror();
        StopTouchpad();
    }
}

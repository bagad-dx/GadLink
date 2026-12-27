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
    public const int ScanPort = 47824;

    private TcpListener? _listener;
    private UdpClient? _scanListener;
    private CancellationTokenSource? _cts;
    private Process? _scrcpy;

    public string TouchpadToken { get; set; } =
        Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6))
            .ToLowerInvariant();
    public bool TouchpadRunning => _listener is not null;

    public event Action<string>? Log;
    // Touchpad input goes through MainForm so it can be forwarded to the
    // peer PC while the cursor lives there (HP -> PC -> laptop).
    public Action<int, int>? OnTouchMove { get; set; }
    public Action<int>? OnTouchClick { get; set; }
    public Action<int>? OnTouchScroll { get; set; }
    public Action<string>? OnTouchType { get; set; }
    public Action<int>? OnTouchKey { get; set; }
    // Scan-then-connect approval: MainForm shows an Izinkan/Tolak popup
    // on this PC; only on Izinkan does the phone receive the token.
    // The token is never in the broadcast scan reply.
    public Func<string, string, Task<bool>>? OnPairRequest { get; set; }
    private int _pairPending;
    public string? SharedFilePath { get; set; }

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
        // Raw TcpListener, not HttpListener: HttpListener URL prefixes need
        // a netsh URL ACL for non-admin users and died with Access Denied
        // on the user's PC (2026-12-26). A plain socket needs no ACL.
        _listener = new TcpListener(IPAddress.Any, TouchpadPort);
        _listener.Start();
        _cts = new CancellationTokenSource();
        _ = ServeLoop(_cts.Token);
        StartScanResponder(_cts.Token);
        Log?.Invoke($"Touchpad HP aktif: buka {TouchpadUrl()} di browser HP.");
    }

    public void StopTouchpad()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); } catch { /* already stopped */ }
        _listener = null;
        try { _scanListener?.Dispose(); } catch { /* already stopped */ }
        _scanListener = null;
    }

    // APK "Scan PC di WiFi": phone broadcasts GADLINK_SCAN on UDP 47824,
    // we reply unicast with PC name + LAN IP + touchpad port so the user
    // never types an IP. The token is deliberately NOT in the reply;
    // the phone gets it only after the user taps Izinkan on the
    // /pair-request popup on this PC, then saves it per device.
    private void StartScanResponder(CancellationToken token)
    {
        try
        {
            _scanListener = new UdpClient(ScanPort);
        }
        catch (SocketException ex)
        {
            Log?.Invoke($"Scan PC tidak aktif (port UDP {ScanPort}): {ex.Message}");
            _scanListener = null;
            return;
        }
        _ = ScanLoop(_scanListener, token);
    }

    private async Task ScanLoop(UdpClient udp, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await udp.ReceiveAsync(token);
            }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { break; }
            catch (ObjectDisposedException) { break; }
            var payload = Encoding.ASCII.GetString(result.Buffer).Trim();
            if (payload != "GADLINK_SCAN") continue;
            var ip = LocalLanIp() ?? "127.0.0.1";
            var name = Environment.MachineName.Replace("|", " ");
            var reply = Encoding.UTF8.GetBytes(
                $"GADLINK_PC|{name}|{ip}|{TouchpadPort}");
            try
            {
                await udp.SendAsync(reply, result.RemoteEndPoint, token);
                Log?.Invoke($"Scan PC dibalas ke {result.RemoteEndPoint.Address} ({name} {ip}).");
            }
            catch { /* phone went away */ }
        }
    }

    private async Task ServeLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _listener is not null)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(token);
            }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { break; }
            catch (ObjectDisposedException) { break; }
            _ = HandleClient(client);
        }
    }

    private async Task HandleClient(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var buffer = new byte[8192];
                var received = new MemoryStream();
                var headerEnd = -1;
                while (headerEnd < 0 && received.Length < 65536)
                {
                    var read = await stream.ReadAsync(buffer);
                    if (read == 0) return;
                    received.Write(buffer, 0, read);
                    headerEnd = IndexOfHeaderEnd(received.ToArray());
                }
                if (headerEnd < 0) return;
                var raw = received.ToArray();
                var headerText = Encoding.ASCII.GetString(raw, 0, headerEnd);
                var lines = headerText.Split("\r\n");
                var parts = lines[0].Split(' ');
                if (parts.Length < 2) return;
                var target = parts[1];
                var contentLength = 0;
                foreach (var line in lines.Skip(1))
                {
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        int.TryParse(line[15..].Trim(), out contentLength);
                }
                var bodyStart = headerEnd + 4;
                while (raw.Length - bodyStart < contentLength)
                {
                    var read = await stream.ReadAsync(buffer);
                    if (read == 0) break;
                    received.Write(buffer, 0, read);
                    raw = received.ToArray();
                }
                var body = contentLength > 0
                    ? Encoding.UTF8.GetString(raw, bodyStart,
                        Math.Min(contentLength, raw.Length - bodyStart))
                    : "";

                var uri = new Uri("http://localhost" + target);
                var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
                if (uri.AbsolutePath == "/pair-request")
                {
                    await HandlePairRequest(client, stream, query["name"]);
                    return;
                }
                if (query["t"] != TouchpadToken)
                {
                    await Respond(stream, 403, "text/plain", "token salah");
                    return;
                }
                switch (uri.AbsolutePath)
                {
                    case "/":
                        await Respond(stream, 200, "text/html; charset=utf-8", TouchpadPage);
                        break;
                    case "/manifest.json":
                        await Respond(stream, 200, "application/manifest+json",
                            "{\"name\":\"GadLink Touchpad\",\"short_name\":\"GadLink\"," +
                            "\"start_url\":\"/?t=" + TouchpadToken + "\",\"display\":\"standalone\"," +
                            "\"background_color\":\"#0b1220\",\"theme_color\":\"#0b1220\"," +
                            "\"icons\":[{\"src\":\"/icon.svg?t=" + TouchpadToken +
                            "\",\"sizes\":\"any\",\"type\":\"image/svg+xml\"}]}");
                        break;
                    case "/icon.svg":
                        await Respond(stream, 200, "image/svg+xml",
                            "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 100 100'>" +
                            "<rect width='100' height='100' rx='20' fill='#0b1220'/>" +
                            "<rect x='15' y='25' width='70' height='50' rx='10' fill='none' stroke='#14b8a6' stroke-width='6'/>" +
                            "<circle cx='50' cy='50' r='8' fill='#5eead4'/></svg>");
                        break;
                    case "/move":
                        OnTouchMove?.Invoke(ParseInt(query["dx"]), ParseInt(query["dy"]));
                        await Respond(stream, 200, "text/plain", "ok");
                        break;
                    case "/click":
                        var button = ParseInt(query["b"]);
OnTouchClick?.Invoke(button);
                        await Respond(stream, 200, "text/plain", "ok");
                        break;
                    case "/scroll":
                        OnTouchScroll?.Invoke(ParseInt(query["d"]));
                        await Respond(stream, 200, "text/plain", "ok");
                        break;
                    case "/type":
                        OnTouchType?.Invoke(body);
                        await Respond(stream, 200, "text/plain", "ok");
                        break;
                    case "/download":
                        if (SharedFilePath is null || !File.Exists(SharedFilePath))
                        {
                            await Respond(stream, 404, "text/plain", "belum ada file dipilih di PC");
                            break;
                        }
                        var fileInfo = new FileInfo(SharedFilePath);
                        var safeName = Uri.EscapeDataString(fileInfo.Name);
                        var fileHeader = Encoding.ASCII.GetBytes(
                            "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\n" +
                            $"Content-Length: {fileInfo.Length}\r\n" +
                            $"Content-Disposition: attachment; filename*=UTF-8''{safeName}\r\n" +
                            "Connection: close\r\n\r\n");
                        await stream.WriteAsync(fileHeader);
                        await using (var fileStream = File.OpenRead(SharedFilePath))
                            await fileStream.CopyToAsync(stream);
                        Log?.Invoke($"File {fileInfo.Name} diunduh HP.");
                        break;
                    case "/key":
OnTouchKey?.Invoke(ParseInt(query["vk"]));
                        await Respond(stream, 200, "text/plain", "ok");
                        break;
                    default:
                        await Respond(stream, 404, "text/plain", "tidak ada");
                        break;
                }
            }
            catch
            {
                // Client went away mid-request; nothing to do.
            }
        }
    }

    private async Task HandlePairRequest(TcpClient client, NetworkStream stream, string? rawName)
    {
        var remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "?";
        var phoneName = SanitizePhoneName(rawName);
        if (OnPairRequest is null)
        {
            await Respond(stream, 403, "text/plain", "ditolak");
            return;
        }
        if (Interlocked.Exchange(ref _pairPending, 1) == 1)
        {
            await Respond(stream, 429, "text/plain", "sibuk");
            return;
        }
        try
        {
            Log?.Invoke($"HP {phoneName} ({remoteIp}) minta tersambung, menunggu izin di PC ini.");
            var approval = OnPairRequest(phoneName, remoteIp);
            var finished = await Task.WhenAny(approval, Task.Delay(TimeSpan.FromSeconds(60)));
            if (finished != approval)
            {
                Log?.Invoke($"Permintaan HP {phoneName} ({remoteIp}) kedaluwarsa tanpa izin.");
                await Respond(stream, 408, "text/plain", "kedaluwarsa");
                return;
            }
            if (await approval)
            {
                Log?.Invoke($"HP {phoneName} ({remoteIp}) diizinkan tersambung.");
                await Respond(stream, 200, "text/plain", TouchpadToken);
            }
            else
            {
                Log?.Invoke($"HP {phoneName} ({remoteIp}) ditolak di PC ini.");
                await Respond(stream, 403, "text/plain", "ditolak");
            }
        }
        finally
        {
            Interlocked.Exchange(ref _pairPending, 0);
        }
    }

    private static string SanitizePhoneName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "HP";
        var clean = new string(raw.Where(c => !char.IsControl(c)).Take(40).ToArray()).Trim();
        return clean.Length == 0 ? "HP" : clean;
    }

    private static int IndexOfHeaderEnd(byte[] data)
    {
        for (var i = 0; i + 3 < data.Length; i++)
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                return i;
        return -1;
    }

    private static async Task Respond(NetworkStream stream, int status, string type, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var reason = status switch
        {
            200 => "OK",
            403 => "Forbidden",
            408 => "Request Timeout",
            429 => "Too Many Requests",
            _ => "Not Found",
        };
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status} {reason}\r\nContent-Type: {type}\r\n" +
            $"Content-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header);
        await stream.WriteAsync(bytes);
    }

    private static int ParseInt(string? value) =>
        int.TryParse(value, out var parsed) ? parsed : 0;


    private const string TouchpadPage = """
        <!DOCTYPE html>
        <html lang="id"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1, user-scalable=no">
        <title>GadLink Touchpad</title>
        <link rel="manifest" href="/manifest.json">
        <meta name="theme-color" content="#0b1220">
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

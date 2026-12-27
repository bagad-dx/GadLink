using System.Runtime.InteropServices;
using System.Text.Json;
using GadLink.Core;

namespace GadLink.App;

public sealed class TrustedPeer
{
    public Guid DeviceId { get; set; }
    public string Name { get; set; } = "";
    public string LastIp { get; set; } = "";
    /// <summary>Shared secret, DPAPI-protected, base64. Never stored in plain text.</summary>
    public string SecretProtected { get; set; } = "";
}

public sealed class AppSettings
{
    public Guid DeviceId { get; set; } = Guid.NewGuid();
    public string DeviceName { get; set; } = Environment.MachineName;
    public bool AllowControl { get; set; }
    /// <summary>Fitur Saling Kendali: boleh menyeberang dua arah.</summary>
    public bool MutualControl { get; set; } = true;
    /// <summary>Token touchpad HP, tetap supaya pintasan di HP tidak basi.</summary>
    public string TouchpadToken { get; set; } = "";
    public EdgePosition PeerPosition { get; set; } = EdgePosition.Right;
    public bool AutoConnect { get; set; } = true;
    /// <summary>Tema tampilan: "system" (Ikuti Windows), "light", "dark".</summary>
    public string ThemeMode { get; set; } = "system";
    public string LastPeerIp { get; set; } = "";
    public List<TrustedPeer> TrustedPeers { get; set; } = new();
}

public sealed class SettingsStore
{
    private readonly string _path;
    public AppSettings Settings { get; private set; }

    public SettingsStore()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GadLink");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "settings.json");
        Settings = Load();
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path));
                if (loaded is not null) return loaded;
            }
        }
        catch
        {
            // Corrupt settings: start fresh rather than crash.
        }
        return new AppSettings();
    }

    public void Save()
    {
        var json = JsonSerializer.Serialize(Settings, new JsonSerializerOptions { WriteIndented = true });
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, _path, overwrite: true);
    }

    public TrustedPeer? FindPeer(Guid deviceId) =>
        Settings.TrustedPeers.FirstOrDefault(p => p.DeviceId == deviceId);

    public void UpsertPeer(Guid deviceId, string name, string ip, byte[] secret)
    {
        var peer = FindPeer(deviceId);
        if (peer is null)
        {
            peer = new TrustedPeer { DeviceId = deviceId };
            Settings.TrustedPeers.Add(peer);
        }
        peer.Name = name;
        peer.LastIp = ip;
        peer.SecretProtected = Convert.ToBase64String(Dpapi.Protect(secret));
        Settings.LastPeerIp = ip;
        Save();
    }

    public byte[]? GetSecret(TrustedPeer peer)
    {
        try
        {
            return Dpapi.Unprotect(Convert.FromBase64String(peer.SecretProtected));
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>Windows DPAPI (per-user) protection for the shared secret at rest.</summary>
internal static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptProtectData(ref DataBlob dataIn, string? description,
        IntPtr optionalEntropy, IntPtr reserved, IntPtr promptStruct, int flags, ref DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description,
        IntPtr optionalEntropy, IntPtr reserved, IntPtr promptStruct, int flags, ref DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);

    private const int CryptProtectUiForbidden = 0x1;

    public static byte[] Protect(byte[] plain) => Transform(plain, protect: true);
    public static byte[] Unprotect(byte[] cipher) => Transform(cipher, protect: false);

    private static byte[] Transform(byte[] input, bool protect)
    {
        var inBlob = new DataBlob
        {
            Size = input.Length,
            Data = Marshal.AllocHGlobal(input.Length),
        };
        Marshal.Copy(input, 0, inBlob.Data, input.Length);
        var outBlob = new DataBlob();
        try
        {
            var ok = protect
                ? CryptProtectData(ref inBlob, "GadLink", IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero, CryptProtectUiForbidden, ref outBlob)
                : CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero, CryptProtectUiForbidden, ref outBlob);
            if (!ok) throw new InvalidOperationException("DPAPI gagal.");
            var result = new byte[outBlob.Size];
            Marshal.Copy(outBlob.Data, result, 0, outBlob.Size);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(inBlob.Data);
            if (outBlob.Data != IntPtr.Zero) LocalFree(outBlob.Data);
        }
    }
}

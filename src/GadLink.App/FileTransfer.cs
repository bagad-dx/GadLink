using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using GadLink.Core;

namespace GadLink.App;

/// <summary>
/// Continuity channel: clipboard files and images over a dedicated TCP
/// connection (UDP input stays lossy-fast, files need reliability).
/// Every frame is AES-GCM encrypted with the session key, length-prefixed.
/// Received files land in a staging folder and are put on the clipboard as a
/// file-drop list, so Ctrl+V in Explorer pastes them like a local copy.
/// </summary>
public sealed class FileTransfer : IDisposable
{
    public const int Port = 47822;
    private const int ChunkBytes = 64 * 1024;
    private const long MaxTotalBytes = 64L * 1024 * 1024 * 1024; // 64 GB, streamed in chunks

    private readonly PeerLink _link;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    public event Action<string>? Log;
    public event Action<string[]>? FilesReceived;
    public event Action<byte[]>? ImageReceived;

    /// <summary>Live transfer state for the UI progress banner, both sides.</summary>
    public sealed record TransferProgress(
        bool Sending, string Name, long Done, long Total,
        double BytesPerSecond, bool Finished, bool Failed, string? Error);

    public event Action<TransferProgress>? ProgressChanged;

    /// <summary>Throttled progress emitter with a smoothed speed estimate.</summary>
    private sealed class ProgressTracker
    {
        private readonly FileTransfer _owner;
        private readonly bool _sending;
        private readonly string _name;
        private readonly long _total;
        private readonly DateTime _started = DateTime.UtcNow;
        private DateTime _lastEmit = DateTime.MinValue;
        private long _lastDone;
        private double _speed;

        public ProgressTracker(FileTransfer owner, bool sending, string name, long total)
        {
            _owner = owner;
            _sending = sending;
            _name = name;
            _total = total;
        }

        public void Report(long done, bool force = false)
        {
            var now = DateTime.UtcNow;
            var elapsed = (now - _lastEmit).TotalSeconds;
            if (!force && elapsed < 0.5) return;
            if (_lastEmit != DateTime.MinValue && elapsed > 0)
            {
                var instant = (done - _lastDone) / elapsed;
                _speed = _speed <= 0 ? instant : _speed * 0.6 + instant * 0.4;
            }
            _lastEmit = now;
            _lastDone = done;
            _owner.ProgressChanged?.Invoke(new TransferProgress(
                _sending, _name, done, _total, _speed, false, false, null));
        }

        public void Finished() => _owner.ProgressChanged?.Invoke(new TransferProgress(
            _sending, _name, _total, _total, _speed, true, false, null));

        public void Failed(long done, string error) =>
            _owner.ProgressChanged?.Invoke(new TransferProgress(
                _sending, _name, done, _total, _speed, false, true, error));
    }

    public FileTransfer(PeerLink link) => _link = link;

    private sealed class Manifest
    {
        public string Kind { get; set; } = "files"; // files | image
        public List<ManifestFile> Files { get; set; } = new();
        public List<string> TopLevel { get; set; } = new();
        public List<string> Directories { get; set; } = new();
    }

    private sealed class ManifestFile
    {
        public string Name { get; set; } = "";
        public long Size { get; set; }
    }

    public void Start()
    {
        if (_listener is not null) return;
        _listener = new TcpListener(IPAddress.Any, Port);
        _listener.Start();
        _cts = new CancellationTokenSource();
        _ = AcceptLoop(_cts.Token);
    }

    // ------------------------------------------------------------------ send

    public async Task SendFilesAsync(IReadOnlyList<string> paths)
    {
        // Expand folders recursively; manifest names are relative paths so
        // the folder structure is recreated in the receiver staging area.
        var entries = new List<(string FullPath, string Relative, long Size)>();
        var topLevel = new List<string>();
        var directories = new List<string>();
        foreach (var path in paths)
        {
            if (File.Exists(path))
            {
                var info = new FileInfo(path);
                entries.Add((info.FullName, info.Name, info.Length));
                topLevel.Add(info.Name);
            }
            else if (Directory.Exists(path))
            {
                var root = new DirectoryInfo(path);
                topLevel.Add(root.Name);
                directories.Add(root.Name);
                foreach (var dir in root.EnumerateDirectories("*", SearchOption.AllDirectories))
                    directories.Add(root.Name + "/" + Path.GetRelativePath(root.FullName, dir.FullName).Replace('\\', '/'));
                foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories))
                    entries.Add((file.FullName,
                        root.Name + "/" + Path.GetRelativePath(root.FullName, file.FullName).Replace('\\', '/'),
                        file.Length));
            }
        }
        if (entries.Count == 0 && directories.Count == 0) return;
        var total = entries.Sum(e => e.Size);
        if (total > MaxTotalBytes)
        {
            Log?.Invoke($"File terlalu besar ({total / 1024 / 1024 / 1024} GB), batas {MaxTotalBytes / 1024 / 1024 / 1024} GB. Tidak dikirim.");
            return;
        }

        var manifest = new Manifest
        {
            Kind = "files",
            Files = entries.Select(e => new ManifestFile { Name = e.Relative, Size = e.Size }).ToList(),
            TopLevel = topLevel,
            Directories = directories,
        };
        Log?.Invoke($"Mengirim {topLevel.Count} item ({FormatBytes(total)}) ke {_link.PeerName}...");
        var sent = 0L;
        var lastLogged = 0L;
        var progress = new ProgressTracker(this, sending: true,
            string.Join(", ", topLevel), total);
        progress.Report(0, force: true);
        try
        {
        await SendAsync(manifest, async stream =>
        {
            foreach (var entry in entries)
            {
                await using var input = File.OpenRead(entry.FullPath);
                var buffer = new byte[ChunkBytes];
                int read;
                while ((read = await input.ReadAsync(buffer)) > 0)
                {
                    await stream.WriteAsync(buffer.AsMemory(0, read));
                    sent += read;
                    progress.Report(sent);
                    if (total > 100L * 1024 * 1024 && sent - lastLogged >= 256L * 1024 * 1024)
                    {
                        lastLogged = sent;
                        Log?.Invoke($"Mengirim file: {sent * 100 / Math.Max(1, total)}% ({FormatBytes(sent)} / {FormatBytes(total)})");
                    }
                }
            }
        });
        progress.Finished();
        Log?.Invoke($"File terkirim ke {_link.PeerName} ({FormatBytes(total)}). Paste di sana dengan Ctrl+V.");
        }
        catch (Exception ex)
        {
            progress.Failed(sent, ex.Message);
            Log?.Invoke("Mengirim file gagal: " + ex.Message);
        }
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024 / 1024:0.00} GB",
        >= 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.0} MB",
        >= 1024 => $"{bytes / 1024} KB",
        _ => $"{bytes} B",
    };

    public async Task SendImageAsync(byte[] png)
    {
        if (png.Length > MaxTotalBytes) return;
        var manifest = new Manifest
        {
            Kind = "image",
            Files = new List<ManifestFile> { new() { Name = "clipboard.png", Size = png.Length } },
        };
        await SendAsync(manifest, async stream =>
        {
            using var input = new MemoryStream(png);
            await CopyChunksAsync(input, stream);
        });
        Log?.Invoke($"Clipboard gambar terkirim ke {_link.PeerName} ({png.Length / 1024} KB).");
    }

    private async Task SendAsync(Manifest manifest, Func<Stream, Task> writeBody)
    {
        var address = _link.PeerAddress;
        var key = _link.SessionKeySnapshot;
        if (address is null || key is null) return;

        using var client = new TcpClient();
        await client.ConnectAsync(address, Port);
        await using var stream = client.GetStream();
        await WriteFrameAsync(stream, key, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest)));
        // Body writer needs encrypted framing too; wrap via a forwarding stream.
        var framing = new FramingStream(stream, key);
        await writeBody(framing);
        await framing.FlushAsync();
        // Wait for the receiver ACK before closing, so the tail of a large
        // transfer cannot be lost to a socket reset on close.
        using var ackTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ack = await ReadFrameAsync(stream, key);
        if (ack is null || Encoding.UTF8.GetString(ack) != "OK")
            throw new InvalidDataException("Penerima tidak mengonfirmasi transfer.");
    }

    private static async Task CopyChunksAsync(Stream input, Stream output)
    {
        var buffer = new byte[ChunkBytes];
        int read;
        while ((read = await input.ReadAsync(buffer)) > 0)
            await output.WriteAsync(buffer.AsMemory(0, read));
    }

    /// <summary>Buffers plaintext and emits encrypted length-prefixed frames.</summary>
    private sealed class FramingStream : Stream
    {
        private readonly NetworkStream _inner;
        private readonly byte[] _key;
        private readonly MemoryStream _buffer = new();

        public FramingStream(NetworkStream inner, byte[] key)
        {
            _inner = inner;
            _key = key;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
        {
            await _buffer.WriteAsync(data, ct);
            while (_buffer.Length >= ChunkBytes)
            {
                var all = _buffer.ToArray();
                await WriteFrameAsync(_inner, _key, all.AsSpan(0, ChunkBytes).ToArray());
                _buffer.SetLength(0);
                if (all.Length > ChunkBytes)
                    await _buffer.WriteAsync(all.AsMemory(ChunkBytes), ct);
            }
        }

        public override async Task FlushAsync(CancellationToken ct = default)
        {
            if (_buffer.Length > 0)
            {
                await WriteFrameAsync(_inner, _key, _buffer.ToArray());
                _buffer.SetLength(0);
            }
            await _inner.FlushAsync(ct);
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() => FlushAsync().GetAwaiter().GetResult();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            WriteAsync(buffer.AsMemory(offset, count)).GetAwaiter().GetResult();
    }

    private static async Task WriteFrameAsync(NetworkStream stream, byte[] key, byte[] plain)
    {
        var encrypted = GadCrypto.Encrypt(key, plain);
        var header = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)encrypted.Length);
        await stream.WriteAsync(header);
        await stream.WriteAsync(encrypted);
    }

    private static async Task<byte[]?> ReadFrameAsync(NetworkStream stream, byte[] key)
    {
        var header = new byte[4];
        if (!await ReadExactAsync(stream, header)) return null;
        var length = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (length > ChunkBytes + 1024) return null;
        var encrypted = new byte[length];
        if (!await ReadExactAsync(stream, encrypted)) return null;
        return GadCrypto.TryDecrypt(key, encrypted, out var plain) ? plain : null;
    }

    private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset));
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }

    /// <summary>
    /// Decrypted byte stream over frames. Frames do not align with file
    /// boundaries when several files share one transfer, so leftover bytes
    /// from a frame must carry into the next file instead of being dropped.
    /// </summary>
    private sealed class FrameReader
    {
        private readonly NetworkStream _stream;
        private readonly byte[] _key;
        private byte[] _leftover = Array.Empty<byte>();
        private int _leftoverOffset;

        public FrameReader(NetworkStream stream, byte[] key)
        {
            _stream = stream;
            _key = key;
        }

        public async Task CopyExactAsync(long count, Stream output,
            Action<long>? onProgress = null)
        {
            var remaining = count;
            while (remaining > 0)
            {
                if (_leftoverOffset >= _leftover.Length)
                {
                    _leftover = await ReadFrameAsync(_stream, _key)
                                ?? throw new InvalidDataException(
                                    "Sambungan terputus di tengah transfer.");
                    _leftoverOffset = 0;
                }
                var take = (int)Math.Min(_leftover.Length - _leftoverOffset, remaining);
                await output.WriteAsync(_leftover.AsMemory(_leftoverOffset, take));
                _leftoverOffset += take;
                remaining -= take;
                onProgress?.Invoke(take);
            }
        }
    }

    // --------------------------------------------------------------- receive

    private async Task AcceptLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _listener is not null)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(token);
            }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { continue; }
            _ = HandleClientAsync(client);
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            ProgressTracker? receiveProgress = null;
            Func<long> receiveDone = () => 0;
            try
            {
                var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                var key = _link.SessionKeySnapshot;
                if (!_link.IsConnected || key is null || remote is null
                    || _link.PeerAddress is null || !remote.Equals(_link.PeerAddress))
                    return;

                await using var stream = client.GetStream();
                var manifestBytes = await ReadFrameAsync(stream, key);
                if (manifestBytes is null) return;
                var manifest = JsonSerializer.Deserialize<Manifest>(
                    Encoding.UTF8.GetString(manifestBytes));
                if (manifest is null || (manifest.Files.Count == 0 && manifest.Directories.Count == 0)) return;
                var total = manifest.Files.Sum(f => f.Size);
                if (total < 0 || total > MaxTotalBytes) return;

                if (manifest.Kind == "image")
                {
                    using var image = new MemoryStream();
                    await ReadBodyAsync(stream, key, total, image);
                    if (image.Length == total)
                    {
                        await WriteFrameAsync(stream, key, Encoding.UTF8.GetBytes("OK"));
                        ImageReceived?.Invoke(image.ToArray());
                    }
                    return;
                }

                var stagingRoot = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "GadLink", "incoming");
                // Refuse up front when the staging drive cannot hold the files.
                try
                {
                    var drive = new DriveInfo(Path.GetPathRoot(stagingRoot)!);
                    if (drive.AvailableFreeSpace < total + 100L * 1024 * 1024)
                    {
                        Log?.Invoke($"Transfer ditolak: butuh {FormatBytes(total)} tapi ruang bebas tinggal {FormatBytes(drive.AvailableFreeSpace)}.");
                        return;
                    }
                }
                catch { /* free-space check is best effort */ }

                var staging = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(staging);
                foreach (var dir in manifest.Directories)
                {
                    var safeDir = SafeRelativePath(staging, dir);
                    if (safeDir is not null) Directory.CreateDirectory(safeDir);
                }
                var receivedTop = new List<string>();
                foreach (var top in manifest.TopLevel)
                {
                    var safeTop = SafeRelativePath(staging, top);
                    if (safeTop is not null) receivedTop.Add(safeTop);
                }
                Log?.Invoke($"Menerima {FormatBytes(total)} dari {_link.PeerName}...");
                var reader = new FrameReader(stream, key);
                var receivedBytes = 0L;
                var lastLogged = 0L;
                var progress = new ProgressTracker(this, sending: false,
                    manifest.TopLevel.Count > 0
                        ? string.Join(", ", manifest.TopLevel)
                        : "File dari " + _link.PeerName, total);
                progress.Report(0, force: true);
                receiveProgress = progress;
                receiveDone = () => receivedBytes;
                foreach (var file in manifest.Files)
                {
                    var path = SafeRelativePath(staging, file.Name)
                               ?? Path.Combine(staging, Path.GetFileName(file.Name));
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await using var output = File.Create(path);
                    await reader.CopyExactAsync(file.Size, output, take =>
                    {
                        receivedBytes += take;
                        progress.Report(receivedBytes);
                        if (total > 100L * 1024 * 1024
                            && receivedBytes - lastLogged >= 256L * 1024 * 1024)
                        {
                            lastLogged = receivedBytes;
                            Log?.Invoke($"Menerima file: {receivedBytes * 100 / Math.Max(1, total)}% ({FormatBytes(receivedBytes)} / {FormatBytes(total)})");
                        }
                    });
                }
                if (receivedTop.Count == 0)
                    receivedTop.AddRange(Directory.GetFileSystemEntries(staging));
                progress.Finished();
                receiveProgress = null;
                Log?.Invoke($"Menerima {receivedTop.Count} item dari {_link.PeerName} ({FormatBytes(total)}). Paste dengan Ctrl+V.");
                await WriteFrameAsync(stream, key, Encoding.UTF8.GetBytes("OK"));
                FilesReceived?.Invoke(receivedTop.ToArray());
            }
            catch (Exception ex)
            {
                receiveProgress?.Failed(receiveDone(), ex.Message);
                Log?.Invoke("Transfer file gagal: " + ex.Message);
            }
        }
    }

    /// <summary>Resolve a manifest relative path inside staging, rejecting traversal.</summary>
    private static string? SafeRelativePath(string staging, string relative)
    {
        var segments = relative.Split('/', '\\')
            .Where(seg => seg.Length > 0 && seg != "." && seg != "..")
            .Select(seg => string.Join("_", seg.Split(Path.GetInvalidFileNameChars())))
            .ToArray();
        if (segments.Length == 0) return null;
        var full = Path.GetFullPath(Path.Combine(new[] { staging }.Concat(segments).ToArray()));
        var root = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static async Task ReadBodyAsync(
        NetworkStream stream, byte[] key, long total, Stream output)
    {
        var remaining = total;
        while (remaining > 0)
        {
            var chunk = await ReadFrameAsync(stream, key)
                        ?? throw new InvalidDataException("Sambungan terputus di tengah transfer.");
            var take = (int)Math.Min(chunk.Length, remaining);
            await output.WriteAsync(chunk.AsMemory(0, take));
            remaining -= take;
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _listener?.Stop();
    }
}

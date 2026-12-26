using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using GadLink.Core;

namespace GadLink.App;

public enum LinkRole { None, Main, Linked }

/// <summary>
/// UDP transport + pairing/trusted handshake + encrypted session.
/// One peer at a time. The Main side controls, the Linked side is controlled.
/// </summary>
public sealed class PeerLink : IDisposable
{
    public const int Port = 47821;
    private const int ClipboardChunkBytes = 40_000;
    public const int MaxClipboardBytes = 200_000;

    private readonly SettingsStore _store;
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private System.Threading.Timer? _heartbeatTimer;

    private byte[]? _sessionKey;
    private IPEndPoint? _peerEndPoint;
    private uint _seq;
    private uint _lastMouseSeq;
    private DateTime _lastSeenUtc = DateTime.MinValue;

    private TaskCompletionSource<(Packet Packet, IPEndPoint From)>? _handshakeWaiter;
    private bool _handshakeInProgress;
    private int _failedPairAttempts;
    private readonly Dictionary<uint, ClipboardAssembly> _clipboardAssemblies = new();

    public LinkRole Role { get; private set; } = LinkRole.None;
    public bool IsConnected => Role != LinkRole.None && _sessionKey is not null;
    public string PeerName { get; private set; } = "";
    public Guid PeerDeviceId { get; private set; }
    public int RemoteScreenWidth { get; private set; } = 1920;
    public int RemoteScreenHeight { get; private set; } = 1080;
    public string CurrentPairingCode { get; private set; } = GadCrypto.GeneratePairingCode();

    /// <summary>Peer IP and a copy of the session key, for the TCP file channel.</summary>
    public IPAddress? PeerAddress => _peerEndPoint?.Address;
    public byte[]? SessionKeySnapshot => _sessionKey is null ? null : (byte[])_sessionKey.Clone();

    /// <summary>Local virtual screen size, supplied by the UI.</summary>
    public Func<(int Width, int Height)> LocalScreenSize { get; set; } = () => (1920, 1080);

    public event Action<string>? Log;
    public event Action? StateChanged;
    public event Action<Packet>? RemoteInput;          // apply this input (symmetric session)
    public event Action<bool>? PeerRemoteChanged;      // peer cursor entered/left this PC

    /// <summary>True while our cursor lives on the peer screen. Carried in
    /// every heartbeat so a single lost RemoteExit packet can never leave
    /// the peer locked out of crossing back (proven on the user's laptop:
    /// PC crossed in, exit packet lost, laptop could not cross to PC).</summary>
    public bool LocalRemote { get; set; }
    public bool PeerMutualControl { get; private set; } = true;
    public event Action? TakeoverRequested;
    public event Action<bool>? PeerMutualChanged;
    private bool _peerRemote;
    public event Action<string>? ClipboardReceived;
    public event Action<string, string>? Discovered;   // name, ip
    public event Action? PairingCodeConsumed;

    private AppSettings Settings => _store.Settings;

    public PeerLink(SettingsStore store) => _store = store;

    public void RegeneratePairingCode()
    {
        CurrentPairingCode = GadCrypto.GeneratePairingCode();
        StateChanged?.Invoke();
    }

    public void Start()
    {
        if (_udp is not null) return;
        _udp = new UdpClient(new IPEndPoint(IPAddress.Any, Port));
        _udp.EnableBroadcast = true;
        _cts = new CancellationTokenSource();
        _ = ReceiveLoop(_cts.Token);
        _heartbeatTimer = new System.Threading.Timer(_ => HeartbeatTick(), null, 1000, 1000);
        Log?.Invoke($"GadLink mendengarkan di port UDP {Port}.");
    }

    // ------------------------------------------------------------------ connect

    /// <summary>First-time pairing with the 6-digit code shown on the other PC.</summary>
    public async Task<bool> PairAsync(string ip, string code)
    {
        if (!IPAddress.TryParse(ip, out var address))
        {
            Log?.Invoke($"IP tidak valid: {ip}");
            return false;
        }
        var target = new IPEndPoint(address, Port);
        var clientNonce = GadCrypto.RandomBytes(GadCrypto.NonceSize);
        var proof = GadCrypto.PairingProof(code, Settings.DeviceId, clientNonce);
        var payload = Payloads.Identity(Settings.DeviceId, Settings.DeviceName, clientNonce, proof);

        var reply = await HandshakeAsync(target, PacketType.PairRequest, payload,
            PacketType.PairAccept, PacketType.PairReject);
        if (reply is null)
        {
            Log?.Invoke($"Tidak ada jawaban dari {ip}. Pastikan GadLink jalan di sana dan firewall mengizinkan UDP {Port}.");
            return false;
        }
        if (reply.Value.Packet.Type == PacketType.PairReject)
        {
            Log?.Invoke("Pairing ditolak: " + Encoding.UTF8.GetString(reply.Value.Packet.Payload));
            return false;
        }

        if (!Payloads.TryParseIdentity(reply.Value.Packet.Payload,
                out var peerId, out var peerName, out var serverNonce, out var tail)
            || tail.Length < 4)
        {
            Log?.Invoke("Jawaban pairing tidak dikenal.");
            return false;
        }
        Payloads.TryParseScreenInfo(tail, out var remoteW, out var remoteH);
        var transportKey = GadCrypto.PairingTransportKey(code, clientNonce, serverNonce);
        if (!GadCrypto.TryDecrypt(transportKey, tail.AsSpan(4), out var secret))
        {
            Log?.Invoke("Kode pairing salah (rahasia tidak bisa dibuka).");
            return false;
        }

        _store.UpsertPeer(peerId, peerName, ip, secret);
        BeginSession(LinkRole.Main, target, peerId, peerName, remoteW, remoteH,
            GadCrypto.SessionKey(secret, clientNonce, serverNonce));
        Log?.Invoke($"Terhubung ke {peerName} ({ip}). Perangkat ini dipercaya, berikutnya tersambung otomatis.");
        return true;
    }

    /// <summary>Reconnect to an already trusted peer, no code needed.</summary>
    public async Task<bool> ConnectTrustedAsync(string ip, bool quiet = false)
    {
        if (!IPAddress.TryParse(ip, out var address)) return false;
        var peer = Settings.TrustedPeers.FirstOrDefault(p => p.LastIp == ip)
                   ?? (Settings.TrustedPeers.Count == 1 ? Settings.TrustedPeers[0] : null);
        if (peer is null)
        {
            if (!quiet) Log?.Invoke("Belum ada perangkat terpercaya untuk IP itu. Pairing dulu pakai kode 6 digit.");
            return false;
        }
        var secret = _store.GetSecret(peer);
        if (secret is null)
        {
            if (!quiet) Log?.Invoke("Rahasia perangkat terpercaya tidak bisa dibaca. Pairing ulang.");
            return false;
        }

        var target = new IPEndPoint(address, Port);
        var clientNonce = GadCrypto.RandomBytes(GadCrypto.NonceSize);
        var proof = GadCrypto.SecretProof(secret, Settings.DeviceId, clientNonce);
        var payload = Payloads.Identity(Settings.DeviceId, Settings.DeviceName, clientNonce, proof);

        var reply = await HandshakeAsync(target, PacketType.Hello, payload,
            PacketType.HelloAck, PacketType.PairReject);
        if (reply is null)
        {
            if (!quiet) Log?.Invoke($"Tidak ada jawaban dari {ip}.");
            return false;
        }
        if (reply.Value.Packet.Type == PacketType.PairReject)
        {
            if (!quiet) Log?.Invoke("Sambungan ditolak: " + Encoding.UTF8.GetString(reply.Value.Packet.Payload));
            return false;
        }

        if (!Payloads.TryParseIdentity(reply.Value.Packet.Payload,
                out var peerId, out var peerName, out var serverNonce, out var tail)
            || tail.Length < 4 + 32)
        {
            if (!quiet) Log?.Invoke("Jawaban sambungan tidak dikenal.");
            return false;
        }
        // Authenticate the server: it must prove the same shared secret.
        if (!GadCrypto.VerifySecretProof(secret, peerId, clientNonce, tail.AsSpan(4, 32)))
        {
            Log?.Invoke("Peringatan: PC tujuan tidak bisa membuktikan identitasnya. Sambungan dibatalkan.");
            return false;
        }
        Payloads.TryParseScreenInfo(tail, out var remoteW, out var remoteH);
        peer.LastIp = ip;
        peer.Name = peerName;
        Settings.LastPeerIp = ip;
        _store.Save();

        BeginSession(LinkRole.Main, target, peerId, peerName, remoteW, remoteH,
            GadCrypto.SessionKey(secret, clientNonce, serverNonce));
        Log?.Invoke($"Tersambung otomatis ke {peerName} ({ip}).");
        return true;
    }

    private async Task<(Packet Packet, IPEndPoint From)?> HandshakeAsync(
        IPEndPoint target, PacketType requestType, byte[] payload,
        PacketType acceptType, PacketType rejectType)
    {
        if (_udp is null) Start();
        if (_handshakeInProgress) return null;
        _handshakeInProgress = true;
        try
        {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            _handshakeWaiter = new TaskCompletionSource<(Packet, IPEndPoint)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var wire = PacketCodec.Encode(new Packet(requestType, NextSeq(), payload), null);
            await _udp!.SendAsync(wire, target);
            var completed = await Task.WhenAny(_handshakeWaiter.Task, Task.Delay(1500));
            if (completed == _handshakeWaiter.Task)
            {
                var result = await _handshakeWaiter.Task;
                if (result.Packet.Type == acceptType || result.Packet.Type == rejectType)
                    return result;
            }
        }
        return null;
        }
        finally
        {
            _handshakeWaiter = null;
            _handshakeInProgress = false;
        }
    }

    public void Disconnect(string reason = "diputus manual")
    {
        if (!IsConnected) return;
        SendSession(PacketType.Bye, Array.Empty<byte>());
        EndSession(reason);
    }

    private void BeginSession(LinkRole role, IPEndPoint peer, Guid peerId, string peerName,
        int remoteW, int remoteH, byte[] sessionKey)
    {
        Role = role;
        _peerEndPoint = peer;
        PeerDeviceId = peerId;
        PeerName = peerName;
        RemoteScreenWidth = remoteW;
        RemoteScreenHeight = remoteH;
        _sessionKey = sessionKey;
        _lastSeenUtc = DateTime.UtcNow;
        _lastMouseSeq = 0;
        var (w, h) = LocalScreenSize();
        SendSession(PacketType.ScreenInfo, Payloads.ScreenInfo(w, h));
        SendSession(PacketType.Heartbeat, new[] { (byte)(LocalRemote ? 1 : 0), (byte)(Settings.MutualControl ? 1 : 0) });
        StateChanged?.Invoke();
    }

    private void EndSession(string reason)
    {
        var wasConnected = IsConnected;
        Role = LinkRole.None;
        LocalRemote = false;
        _peerRemote = false;
        _sessionKey = null;
        _peerEndPoint = null;
        PeerName = "";
        if (wasConnected) Log?.Invoke($"Sambungan berakhir ({reason}).");
        StateChanged?.Invoke();
    }

    // ------------------------------------------------------------------ sending

    private uint NextSeq() => Interlocked.Increment(ref _seq);

    public void SendSession(PacketType type, byte[] plainPayload)
    {
        if (_udp is null || _sessionKey is null || _peerEndPoint is null) return;
        try
        {
            var encrypted = GadCrypto.Encrypt(_sessionKey, plainPayload);
            var wire = PacketCodec.Encode(new Packet(type, NextSeq(), encrypted), _sessionKey);
            _udp.Send(wire, wire.Length, _peerEndPoint);
        }
        catch
        {
            // UDP send failures surface via heartbeat timeout.
        }
    }

    public void SendClipboardText(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length > MaxClipboardBytes)
        {
            Log?.Invoke($"Clipboard terlalu besar ({bytes.Length / 1024} KB), batas {MaxClipboardBytes / 1024} KB. Tidak dikirim.");
            return;
        }
        var chunkId = (uint)Random.Shared.Next();
        var count = Math.Max(1, (bytes.Length + ClipboardChunkBytes - 1) / ClipboardChunkBytes);
        for (var i = 0; i < count; i++)
        {
            var slice = bytes.AsSpan(i * ClipboardChunkBytes,
                Math.Min(ClipboardChunkBytes, bytes.Length - i * ClipboardChunkBytes));
            var payload = new byte[8 + slice.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(payload, chunkId);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4), (ushort)i);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(6), (ushort)count);
            slice.CopyTo(payload.AsSpan(8));
            SendSession(PacketType.ClipboardText, payload);
        }
    }

    public void SendDiscover()
    {
        if (_udp is null) Start();
        var payload = Payloads.Identity(Settings.DeviceId, Settings.DeviceName,
            GadCrypto.RandomBytes(GadCrypto.NonceSize));
        var wire = PacketCodec.Encode(new Packet(PacketType.Discover, NextSeq(), payload), null);
        try
        {
            _udp!.Send(wire, wire.Length, new IPEndPoint(IPAddress.Broadcast, Port));
        }
        catch (Exception ex)
        {
            Log?.Invoke("Discovery gagal: " + ex.Message);
        }
    }

    private void HeartbeatTick()
    {
        if (!IsConnected) return;
        SendSession(PacketType.Heartbeat, new[] { (byte)(LocalRemote ? 1 : 0), (byte)(Settings.MutualControl ? 1 : 0) });
        // Generous timeout: Tailscale/WiFi hiccups should not drop the session
        // (and the remote cursor) every few seconds.
        if (DateTime.UtcNow - _lastSeenUtc > TimeSpan.FromSeconds(8))
            EndSession("heartbeat hilang, PC pasangan tidak menjawab");
    }

    // ------------------------------------------------------------------ receiving

    private async Task ReceiveLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _udp is not null)
        {
            UdpReceiveResult result;
            try
            {
                result = await _udp.ReceiveAsync(token);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }

            try
            {
                HandleDatagram(result.Buffer, result.RemoteEndPoint);
            }
            catch (Exception ex)
            {
                Log?.Invoke("Paket bermasalah diabaikan: " + ex.Message);
            }
        }
    }

    private void HandleDatagram(byte[] data, IPEndPoint from)
    {
        // Session traffic first: authenticated + encrypted.
        if (IsConnected && _peerEndPoint is not null
            && from.Address.Equals(_peerEndPoint.Address)
            && PacketCodec.TryDecode(data, _sessionKey, out var sessionPacket))
        {
            _lastSeenUtc = DateTime.UtcNow;
            if (!GadCrypto.TryDecrypt(_sessionKey!, sessionPacket.Payload, out var plain))
                return;
            HandleSessionPacket(new Packet(sessionPacket.Type, sessionPacket.Seq, plain));
            return;
        }

        // Handshake / discovery traffic: no session key yet.
        if (!PacketCodec.TryDecode(data, null, out var packet)) return;

        switch (packet.Type)
        {
            case PacketType.Discover:
                if (Payloads.TryParseIdentity(packet.Payload, out var discovererId, out _, out _, out _)
                    && discovererId != Settings.DeviceId)
                {
                    var reply = Payloads.Identity(Settings.DeviceId, Settings.DeviceName,
                        GadCrypto.RandomBytes(GadCrypto.NonceSize));
                    var wire = PacketCodec.Encode(new Packet(PacketType.DiscoverReply, NextSeq(), reply), null);
                    _udp?.Send(wire, wire.Length, from);
                }
                break;

            case PacketType.DiscoverReply:
                if (Payloads.TryParseIdentity(packet.Payload, out var foundId, out var foundName, out _, out _)
                    && foundId != Settings.DeviceId)
                    Discovered?.Invoke(foundName, from.Address.ToString());
                break;

            case PacketType.PairRequest:
                HandlePairRequest(packet, from);
                break;

            case PacketType.Hello:
                HandleHello(packet, from);
                break;

            case PacketType.PairAccept:
            case PacketType.HelloAck:
            case PacketType.PairReject:
                _handshakeWaiter?.TrySetResult((packet, from));
                break;
        }
    }

    private void HandleSessionPacket(Packet packet)
    {
        switch (packet.Type)
        {
            case PacketType.Heartbeat:
                if (packet.Payload.Length > 0)
                {
                    var peerRemote = packet.Payload[0] != 0;
                    if (peerRemote != _peerRemote)
                    {
                        _peerRemote = peerRemote;
                        PeerRemoteChanged?.Invoke(peerRemote);
                    }
                    if (packet.Payload.Length > 1)
                    {
                        var peerMutual = packet.Payload[1] != 0;
                        if (peerMutual != PeerMutualControl)
                        {
                            PeerMutualControl = peerMutual;
                            PeerMutualChanged?.Invoke(peerMutual);
                        }
                    }
                }
                break;
            case PacketType.Bye:
                EndSession("PC pasangan memutus sambungan");
                break;
            case PacketType.ScreenInfo:
                if (Payloads.TryParseScreenInfo(packet.Payload, out var w, out var h))
                {
                    RemoteScreenWidth = w;
                    RemoteScreenHeight = h;
                    StateChanged?.Invoke();
                }
                break;
            case PacketType.MouseMoveAbs:
                if (packet.Seq < _lastMouseSeq) return; // stale, out of order
                _lastMouseSeq = packet.Seq;
                if (Settings.AllowControl) RemoteInput?.Invoke(packet);
                break;
            case PacketType.MouseButton:
            case PacketType.MouseWheel:
            case PacketType.Key:
                if (Settings.AllowControl) RemoteInput?.Invoke(packet);
                break;
            case PacketType.RemoteEnter:
                if (!_peerRemote)
                {
                    _peerRemote = true;
                    PeerRemoteChanged?.Invoke(true);
                }
                break;
            case PacketType.RemoteExit:
                if (_peerRemote)
                {
                    _peerRemote = false;
                    PeerRemoteChanged?.Invoke(false);
                }
                break;
            case PacketType.TakeoverRequest:
                TakeoverRequested?.Invoke();
                break;
            case PacketType.ClipboardText:
                HandleClipboardChunk(packet.Payload);
                break;
        }
    }

    private sealed class ClipboardAssembly
    {
        public required byte[][] Chunks;
        public int Received;
        public DateTime StartedUtc = DateTime.UtcNow;
    }

    private void HandleClipboardChunk(byte[] payload)
    {
        if (payload.Length < 8) return;
        var chunkId = BinaryPrimitives.ReadUInt32LittleEndian(payload);
        var index = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(4));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(6));
        if (count == 0 || count > 16 || index >= count) return;

        // Drop stale assemblies.
        foreach (var stale in _clipboardAssemblies
                     .Where(kv => DateTime.UtcNow - kv.Value.StartedUtc > TimeSpan.FromSeconds(10))
                     .Select(kv => kv.Key).ToList())
            _clipboardAssemblies.Remove(stale);

        if (!_clipboardAssemblies.TryGetValue(chunkId, out var assembly))
        {
            assembly = new ClipboardAssembly { Chunks = new byte[count][] };
            _clipboardAssemblies[chunkId] = assembly;
        }
        if (assembly.Chunks[index] is null)
        {
            assembly.Chunks[index] = payload[8..];
            assembly.Received++;
        }
        if (assembly.Received == count)
        {
            _clipboardAssemblies.Remove(chunkId);
            var bytes = assembly.Chunks.SelectMany(c => c).ToArray();
            if (bytes.Length <= MaxClipboardBytes)
                ClipboardReceived?.Invoke(Encoding.UTF8.GetString(bytes));
        }
    }

    // ------------------------------------------------------------- server side

    private void HandlePairRequest(Packet packet, IPEndPoint from)
    {
        if (!Payloads.TryParseIdentity(packet.Payload, out var peerId, out var peerName,
                out var clientNonce, out var proof))
            return;

        if (!Settings.AllowControl)
        {
            SendReject(from, "PC ini belum mengizinkan dikendalikan. Centang 'Izinkan PC lain mengendalikan PC ini' di GadLink.");
            Log?.Invoke($"Permintaan pairing dari {peerName} ({from.Address}) ditolak: izin kendali mati.");
            return;
        }
        if (!GadCrypto.VerifyPairingProof(CurrentPairingCode, peerId, clientNonce, proof))
        {
            SendReject(from, "Kode pairing salah atau sudah berganti.");
            _failedPairAttempts++;
            Log?.Invoke($"Permintaan pairing dari {peerName} ({from.Address}) ditolak: kode salah ({_failedPairAttempts}/5).");
            if (_failedPairAttempts >= 5)
            {
                _failedPairAttempts = 0;
                RegeneratePairingCode();
                Log?.Invoke("Kode pairing diganti otomatis setelah 5 kali percobaan gagal.");
            }
            return;
        }
        _failedPairAttempts = 0;

        var secret = GadCrypto.RandomBytes(GadCrypto.SecretSize);
        var serverNonce = GadCrypto.RandomBytes(GadCrypto.NonceSize);
        _store.UpsertPeer(peerId, peerName, from.Address.ToString(), secret);

        var (w, h) = LocalScreenSize();
        var transportKey = GadCrypto.PairingTransportKey(CurrentPairingCode, clientNonce, serverNonce);
        var encryptedSecret = GadCrypto.Encrypt(transportKey, secret);
        var tail = Payloads.ScreenInfo(w, h).Concat(encryptedSecret).ToArray();
        var replyPayload = Payloads.Identity(Settings.DeviceId, Settings.DeviceName, serverNonce, tail);
        var wire = PacketCodec.Encode(new Packet(PacketType.PairAccept, NextSeq(), replyPayload), null);
        _udp?.Send(wire, wire.Length, from);

        BeginSession(LinkRole.Linked, from, peerId, peerName, 1920, 1080,
            GadCrypto.SessionKey(secret, clientNonce, serverNonce));
        Log?.Invoke($"{peerName} ({from.Address}) sekarang bisa mengendalikan PC ini. Geser kursornya ke tepi layar untuk menyeberang.");
        PairingCodeConsumed?.Invoke();
    }

    private void HandleHello(Packet packet, IPEndPoint from)
    {
        if (!Payloads.TryParseIdentity(packet.Payload, out var peerId, out var peerName,
                out var clientNonce, out var proof))
            return;

        if (!Settings.AllowControl)
        {
            SendReject(from, "PC ini belum mengizinkan dikendalikan.");
            return;
        }
        var peer = _store.FindPeer(peerId);
        var secret = peer is null ? null : _store.GetSecret(peer);
        if (secret is null || !GadCrypto.VerifySecretProof(secret, peerId, clientNonce, proof))
        {
            SendReject(from, "Perangkat belum dipercaya. Pairing dulu pakai kode 6 digit.");
            Log?.Invoke($"Sambungan dari {peerName} ({from.Address}) ditolak: belum dipercaya.");
            return;
        }

        var serverNonce = GadCrypto.RandomBytes(GadCrypto.NonceSize);
        var (w, h) = LocalScreenSize();
        var serverProof = GadCrypto.SecretProof(secret, Settings.DeviceId, clientNonce);
        var tail = Payloads.ScreenInfo(w, h).Concat(serverProof).ToArray();
        var replyPayload = Payloads.Identity(Settings.DeviceId, Settings.DeviceName, serverNonce, tail);
        var wire = PacketCodec.Encode(new Packet(PacketType.HelloAck, NextSeq(), replyPayload), null);
        _udp?.Send(wire, wire.Length, from);

        peer!.LastIp = from.Address.ToString();
        peer.Name = peerName;
        _store.Save();
        BeginSession(LinkRole.Linked, from, peerId, peerName, 1920, 1080,
            GadCrypto.SessionKey(secret, clientNonce, serverNonce));
        Log?.Invoke($"{peerName} ({from.Address}) tersambung. Sekarang bisa saling mengendalikan.");
    }

    private void SendReject(IPEndPoint to, string message)
    {
        var wire = PacketCodec.Encode(
            new Packet(PacketType.PairReject, NextSeq(), Encoding.UTF8.GetBytes(message)), null);
        try { _udp?.Send(wire, wire.Length, to); } catch { }
    }

    public void Dispose()
    {
        _heartbeatTimer?.Dispose();
        _cts?.Cancel();
        _udp?.Dispose();
    }
}

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace GadLink.Core;

public enum PacketType : byte
{
    Discover = 1,
    DiscoverReply = 2,
    PairRequest = 3,
    PairAccept = 4,
    PairReject = 5,
    Hello = 6,
    HelloAck = 7,
    MouseMoveAbs = 10,
    MouseButton = 11,
    MouseWheel = 12,
    Key = 13,
    ClipboardText = 14,
    ScreenInfo = 15,
    Heartbeat = 16,
    Bye = 17,
    RemoteEnter = 18,
    RemoteExit = 19,
    TakeoverRequest = 20,
    TypeText = 21,
}

public sealed record Packet(PacketType Type, uint Seq, byte[] Payload);

/// <summary>
/// Wire format: 'G' 'L' | version(1) | type(1) | seq(u32 LE) | payloadLen(u16 LE)
///              | payload | hmac16
/// hmac16 = first 16 bytes of HMAC-SHA256(key, everything before it).
/// When key is null (discovery / first pairing messages) the hmac field is zeros
/// and authenticity comes from proofs inside the payload instead.
/// </summary>
public static class PacketCodec
{
    public const byte Version = 1;
    public const int HeaderSize = 10;
    public const int MacSize = 16;
    public const int MaxPayload = 60_000;

    public static byte[] Encode(Packet packet, byte[]? key)
    {
        if (packet.Payload.Length > MaxPayload)
            throw new ArgumentException($"Payload too large: {packet.Payload.Length}", nameof(packet));

        var buffer = new byte[HeaderSize + packet.Payload.Length + MacSize];
        buffer[0] = (byte)'G';
        buffer[1] = (byte)'L';
        buffer[2] = Version;
        buffer[3] = (byte)packet.Type;
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4), packet.Seq);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(8), (ushort)packet.Payload.Length);
        packet.Payload.CopyTo(buffer.AsSpan(HeaderSize));

        if (key is { Length: > 0 })
        {
            using var hmac = new HMACSHA256(key);
            var mac = hmac.ComputeHash(buffer, 0, HeaderSize + packet.Payload.Length);
            mac.AsSpan(0, MacSize).CopyTo(buffer.AsSpan(HeaderSize + packet.Payload.Length));
        }
        return buffer;
    }

    public static bool TryDecode(ReadOnlySpan<byte> data, byte[]? key, out Packet packet)
    {
        packet = null!;
        if (data.Length < HeaderSize + MacSize) return false;
        if (data[0] != (byte)'G' || data[1] != (byte)'L' || data[2] != Version) return false;

        var type = (PacketType)data[3];
        var seq = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        var payloadLen = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
        if (data.Length != HeaderSize + payloadLen + MacSize) return false;

        if (key is { Length: > 0 })
        {
            using var hmac = new HMACSHA256(key);
            var mac = hmac.ComputeHash(data[..(HeaderSize + payloadLen)].ToArray());
            if (!CryptographicOperations.FixedTimeEquals(
                    mac.AsSpan(0, MacSize), data[(HeaderSize + payloadLen)..]))
                return false;
        }

        packet = new Packet(type, seq, data.Slice(HeaderSize, payloadLen).ToArray());
        return true;
    }
}

/// <summary>Payload builders/parsers. All integers little-endian.</summary>
public static class Payloads
{
    // ---- identity messages (discover / pair / hello share a shape) ----
    // deviceId(16) | nameLen(1) | name utf8 | nonce(16) | proof(32, optional tail)
    public static byte[] Identity(Guid deviceId, string name, byte[] nonce, byte[]? proof = null)
    {
        var nameBytes = Encoding.UTF8.GetBytes(Truncate(name, 48));
        var buffer = new byte[16 + 1 + nameBytes.Length + 16 + (proof?.Length ?? 0)];
        deviceId.TryWriteBytes(buffer.AsSpan(0, 16));
        buffer[16] = (byte)nameBytes.Length;
        nameBytes.CopyTo(buffer.AsSpan(17));
        nonce.AsSpan(0, 16).CopyTo(buffer.AsSpan(17 + nameBytes.Length));
        proof?.CopyTo(buffer.AsSpan(17 + nameBytes.Length + 16));
        return buffer;
    }

    public static bool TryParseIdentity(ReadOnlySpan<byte> payload,
        out Guid deviceId, out string name, out byte[] nonce, out byte[] tail)
    {
        deviceId = Guid.Empty; name = ""; nonce = Array.Empty<byte>(); tail = Array.Empty<byte>();
        if (payload.Length < 16 + 1 + 16) return false;
        deviceId = new Guid(payload[..16]);
        var nameLen = payload[16];
        if (payload.Length < 17 + nameLen + 16) return false;
        name = Encoding.UTF8.GetString(payload.Slice(17, nameLen));
        nonce = payload.Slice(17 + nameLen, 16).ToArray();
        tail = payload[(17 + nameLen + 16)..].ToArray();
        return true;
    }

    // ---- screen info: width(u16) height(u16) ----
    public static byte[] ScreenInfo(int width, int height)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0), (ushort)Math.Clamp(width, 1, 65535));
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), (ushort)Math.Clamp(height, 1, 65535));
        return b;
    }

    public static bool TryParseScreenInfo(ReadOnlySpan<byte> payload, out int width, out int height)
    {
        width = height = 0;
        if (payload.Length < 4) return false;
        width = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        height = BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]);
        return width > 0 && height > 0;
    }

    // ---- mouse move absolute, normalized 0..65535 ----
    public static byte[] MouseMoveAbs(double x, double y, int remoteWidth, int remoteHeight)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0), Normalize(x, remoteWidth));
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), Normalize(y, remoteHeight));
        return b;
    }

    private static ushort Normalize(double value, int size)
    {
        if (size <= 1) return 0;
        var ratio = Math.Clamp(value / (size - 1), 0, 1);
        return (ushort)Math.Round(ratio * 65535);
    }

    public static bool TryParseMouseMoveAbs(ReadOnlySpan<byte> payload, out ushort xNorm, out ushort yNorm)
    {
        xNorm = yNorm = 0;
        if (payload.Length < 4) return false;
        xNorm = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        yNorm = BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]);
        return true;
    }

    // ---- mouse button: button(1) down(1) ; 0=left 1=right 2=middle 3=x1 4=x2 ----
    public static byte[] MouseButton(int button, bool down) =>
        new[] { (byte)button, down ? (byte)1 : (byte)0 };

    public static bool TryParseMouseButton(ReadOnlySpan<byte> payload, out int button, out bool down)
    {
        button = 0; down = false;
        if (payload.Length < 2) return false;
        button = payload[0];
        down = payload[1] != 0;
        return button <= 4;
    }

    // ---- wheel: delta(i16) horizontal(1) ----
    public static byte[] MouseWheel(int delta, bool horizontal)
    {
        var b = new byte[3];
        BinaryPrimitives.WriteInt16LittleEndian(b, (short)Math.Clamp(delta, short.MinValue, short.MaxValue));
        b[2] = horizontal ? (byte)1 : (byte)0;
        return b;
    }

    public static bool TryParseMouseWheel(ReadOnlySpan<byte> payload, out int delta, out bool horizontal)
    {
        delta = 0; horizontal = false;
        if (payload.Length < 3) return false;
        delta = BinaryPrimitives.ReadInt16LittleEndian(payload);
        horizontal = payload[2] != 0;
        return true;
    }

    // ---- key: vk(u16) scan(u16) flags(1: bit0 down, bit1 extended) ----
    public static byte[] Key(int virtualKey, int scanCode, bool down, bool extended)
    {
        var b = new byte[5];
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0), (ushort)virtualKey);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), (ushort)scanCode);
        b[4] = (byte)((down ? 1 : 0) | (extended ? 2 : 0));
        return b;
    }

    public static bool TryParseKey(ReadOnlySpan<byte> payload,
        out int virtualKey, out int scanCode, out bool down, out bool extended)
    {
        virtualKey = scanCode = 0; down = extended = false;
        if (payload.Length < 5) return false;
        virtualKey = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        scanCode = BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]);
        down = (payload[4] & 1) != 0;
        extended = (payload[4] & 2) != 0;
        return true;
    }

    // ---- clipboard text: utf8 ----
    public static byte[] ClipboardText(string text) => Encoding.UTF8.GetBytes(text);
    public static string ParseClipboardText(ReadOnlySpan<byte> payload) => Encoding.UTF8.GetString(payload);

    private static string Truncate(string value, int maxChars) =>
        value.Length <= maxChars ? value : value[..maxChars];
}

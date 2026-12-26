using System.Security.Cryptography;
using System.Text;

namespace GadLink.Core;

/// <summary>
/// Pairing and session cryptography.
/// - The 6-digit code is never sent; the connecting PC proves it with an HMAC.
/// - The shared secret travels AES-GCM-encrypted under a key derived from the
///   code plus both nonces, so a passive listener without the code learns nothing.
/// - Session payloads are AES-GCM-encrypted; packet headers are HMAC-authenticated.
/// </summary>
public static class GadCrypto
{
    public const int NonceSize = 16;
    public const int SecretSize = 32;

    public static byte[] RandomBytes(int count) => RandomNumberGenerator.GetBytes(count);

    public static string GeneratePairingCode()
    {
        var value = RandomNumberGenerator.GetInt32(0, 1_000_000);
        return value.ToString("D6");
    }

    private static byte[] Sha256(params byte[][] parts)
    {
        using var sha = SHA256.Create();
        foreach (var part in parts) sha.TransformBlock(part, 0, part.Length, null, 0);
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return sha.Hash!;
    }

    private static byte[] Hmac(byte[] key, params byte[][] parts)
    {
        using var hmac = new HMACSHA256(key);
        foreach (var part in parts) hmac.TransformBlock(part, 0, part.Length, null, 0);
        hmac.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return hmac.Hash!;
    }

    private static byte[] CodeKey(string code) =>
        Sha256(Encoding.UTF8.GetBytes("GadLinkPairCode:" + code));

    /// <summary>Proof that the sender knows the pairing code.</summary>
    public static byte[] PairingProof(string code, Guid deviceId, byte[] nonce) =>
        Hmac(CodeKey(code), deviceId.ToByteArray(), nonce);

    public static bool VerifyPairingProof(string code, Guid deviceId, byte[] nonce, ReadOnlySpan<byte> proof)
    {
        if (proof.Length != 32) return false;
        var expected = PairingProof(code, deviceId, nonce);
        return CryptographicOperations.FixedTimeEquals(expected, proof);
    }

    /// <summary>Key that encrypts the shared secret during first pairing.</summary>
    public static byte[] PairingTransportKey(string code, byte[] clientNonce, byte[] serverNonce) =>
        Sha256(CodeKey(code), clientNonce, serverNonce);

    /// <summary>Proof of the stored shared secret, for trusted reconnect.</summary>
    public static byte[] SecretProof(byte[] secret, Guid deviceId, byte[] nonce) =>
        Hmac(secret, Encoding.UTF8.GetBytes("GadLinkHello"), deviceId.ToByteArray(), nonce);

    public static bool VerifySecretProof(byte[] secret, Guid deviceId, byte[] nonce, ReadOnlySpan<byte> proof)
    {
        if (proof.Length != 32) return false;
        var expected = SecretProof(secret, deviceId, nonce);
        return CryptographicOperations.FixedTimeEquals(expected, proof);
    }

    /// <summary>Per-session key: fresh every connection because nonces are fresh.</summary>
    public static byte[] SessionKey(byte[] secret, byte[] clientNonce, byte[] serverNonce) =>
        Sha256(Encoding.UTF8.GetBytes("GadLinkSession"), secret, clientNonce, serverNonce);

    // AES-GCM blob: nonce(12) | tag(16) | ciphertext
    public static byte[] Encrypt(byte[] key, ReadOnlySpan<byte> plaintext)
    {
        var nonce = RandomBytes(12);
        var cipher = new byte[plaintext.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plaintext, cipher, tag);
        var blob = new byte[12 + 16 + cipher.Length];
        nonce.CopyTo(blob.AsSpan(0));
        tag.CopyTo(blob.AsSpan(12));
        cipher.CopyTo(blob.AsSpan(28));
        return blob;
    }

    public static bool TryDecrypt(byte[] key, ReadOnlySpan<byte> blob, out byte[] plaintext)
    {
        plaintext = Array.Empty<byte>();
        if (blob.Length < 28) return false;
        try
        {
            var plain = new byte[blob.Length - 28];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(blob[..12], blob[28..], blob.Slice(12, 16), plain);
            plaintext = plain;
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}

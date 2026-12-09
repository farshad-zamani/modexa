using System.Security.Cryptography;
using System.Text;

namespace Modexa.Core.Engine;

/// <summary>
/// The wrapper a downloaded module travels in: nonce (12) | ciphertext | tag (16), AES-256-GCM. The version and
/// tier are bound in as associated data. The key comes with the license (see <see cref="EngineModule"/>).
/// </summary>
public static class EngineBlob
{
    public const int KeySize = 32;
    private const int NonceSize = 12, TagSize = 16;

    private static byte[] Aad(string version, string tier)
        => Encoding.UTF8.GetBytes(version.Trim() + "|" + tier.Trim().ToLowerInvariant());

    /// <summary>Wraps a module. Used by the packer at release time; the key comes from the server's derivation.</summary>
    public static byte[] Seal(byte[] plain, byte[] key, string version, string tier)
    {
        if (key.Length != KeySize) throw new ArgumentException("The engine key must be 32 bytes.", nameof(key));
        var blob = new byte[NonceSize + plain.Length + TagSize];
        var nonce = blob.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plain, blob.AsSpan(NonceSize, plain.Length), blob.AsSpan(NonceSize + plain.Length, TagSize), Aad(version, tier));
        return blob;
    }

    /// <summary>The module inside a downloaded blob, or null when the key, version or tier don't fit or the bytes were altered.</summary>
    public static byte[]? Open(byte[] blob, byte[] key, string version, string tier)
    {
        if (key.Length != KeySize || blob.Length < NonceSize + TagSize + 1) return null;
        int len = blob.Length - NonceSize - TagSize;
        var plain = new byte[len];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(blob.AsSpan(0, NonceSize), blob.AsSpan(NonceSize, len), blob.AsSpan(NonceSize + len, TagSize), plain, Aad(version, tier));
            return plain;
        }
        catch (CryptographicException) { return null; }
    }
}

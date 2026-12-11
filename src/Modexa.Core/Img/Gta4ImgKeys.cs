using System.IO;
using System.Security.Cryptography;
using Modexa.Core.Games;

namespace Modexa.Core.Img;

/// <summary>
/// Finds the key that opens an encrypted GTA IV archive, in the user's own game: the key is a 32-byte value inside the game's
/// program (GTAIV.exe), and an archive says which value is right by turning into a valid header when decrypted with it.
/// Nothing is shipped with Modexa: the key is found once, on the machine that has the game, and kept in the cache folder.
/// </summary>
public static class Gta4ImgKeys
{
    private static string CacheFile => Path.Combine(AppPaths.CacheDir, "gta4-img.key");

    /// <summary>The key that opens <paramref name="imgPath"/>, or null when the game's program doesn't hold it.</summary>
    public static byte[]? Find(string gameFolder, string imgPath, CancellationToken ct = default)
    {
        var head = ImgArchive.ReadHead(imgPath);
        if (head == null) return null;

        try
        {
            if (File.Exists(CacheFile) && File.ReadAllBytes(CacheFile) is { Length: 32 } cached && ImgArchive.RoundsFor(head, cached) != 0)
                return cached;
        }
        catch { }

        string exe = Path.Combine(gameFolder, Gta4.Exe);
        if (!File.Exists(exe)) return null;
        byte[] program;
        try { program = File.ReadAllBytes(exe); }
        catch { return null; }

        var key = Scan(program, head, ct);
        if (key != null)
        {
            try { AppPaths.EnsureDir(AppPaths.CacheDir); File.WriteAllBytes(CacheFile, key); } catch { }
        }
        return key;
    }

    /// <summary>
    /// Tries every 32 bytes of <paramref name="program"/> that look like key material: first those at a multiple of four (how such
    /// tables are stored), then the rest. <paramref name="head"/> is the first 32 bytes of an encrypted archive.
    /// </summary>
    public static byte[]? Scan(byte[] program, byte[] head, CancellationToken ct = default)
    {
        foreach (int phase in new[] { 0, 1 })
        {
            byte[]? found = null;
            int last = program.Length - 32;
            const int chunk = 1 << 20;
            int chunks = last <= 0 ? 0 : (last + chunk - 1) / chunk;
            Parallel.For(0, chunks, new ParallelOptions { CancellationToken = ct }, (c, state) =>
            {
                using var aes = Aes.Create();
                var one = new byte[16];
                var key = new byte[32];
                int from = c * chunk, to = Math.Min(last + 1, from + chunk);
                for (int i = from; i < to; i++)
                {
                    if (found != null) { state.Stop(); return; }
                    if ((phase == 0) != (i % 4 == 0)) continue;
                    if (!LooksLikeKey(program, i)) continue;
                    Buffer.BlockCopy(program, i, key, 0, 32);
                    if (Matches(aes, key, head, one))
                    {
                        found = (byte[])key.Clone();
                        state.Stop();
                        return;
                    }
                }
            });
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>Random-looking bytes: not a run of zeros, not text, not code padding.</summary>
    private static bool LooksLikeKey(byte[] d, int at)
    {
        Span<bool> seen = stackalloc bool[256];
        int distinct = 0;
        for (int i = 0; i < 32; i++)
        {
            byte b = d[at + i];
            if (!seen[b]) { seen[b] = true; distinct++; }
        }
        return distinct >= 22;
    }

    private static bool Matches(Aes aes, byte[] key, byte[] head, byte[] scratch)
    {
        aes.Key = key;
        // The first block holds the identifier and the version: 8 known bytes, so a wrong key is never mistaken for the right one.
        Buffer.BlockCopy(head, 0, scratch, 0, 16);
        var block = scratch;
        for (int r = 0; r < 16; r++) block = aes.DecryptEcb(block, PaddingMode.None);
        if (BitConverter.ToUInt32(block) == ImgArchive.Magic && BitConverter.ToUInt32(block, 4) == 3) return true;
        // Some archives are encrypted with one round only.
        Buffer.BlockCopy(head, 0, scratch, 0, 16);
        block = aes.DecryptEcb(scratch, PaddingMode.None);
        return BitConverter.ToUInt32(block) == ImgArchive.Magic && BitConverter.ToUInt32(block, 4) == 3;
    }
}

using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Modexa.Core.Img;

/// <summary>The archive can't be read (not an IMG v3 file, damaged, or its table is encrypted and the key isn't known).</summary>
public class ImgException : IOException
{
    public ImgException(string message) : base(message) { }
}

/// <summary>The table of this archive is encrypted and no working key was given.</summary>
public sealed class ImgKeyException : ImgException
{
    public ImgKeyException() : base("The archive's table is encrypted and the key isn't known.") { }
}

/// <summary>The fields of an entry that aren't its name or its bytes (see <see cref="ImgArchive"/>).</summary>
public readonly record struct ImgMeta(uint Dword0, uint ResourceType, ushort FlagsHigh);

/// <summary>One file inside an IMG archive.</summary>
public sealed class ImgEntry
{
    public string Name { get; internal set; } = "";
    internal uint Dword0;
    internal uint ResourceType;
    internal ushort UsedBlocks;
    internal ushort Flags;
    /// <summary>Where the stored bytes are in the archive file this was read from (unchanged entries).</summary>
    internal long SourceOffset;
    internal byte[]? NewData;
    internal string? NewPath;
    internal long NewLength;

    internal bool IsNew => NewData != null || NewPath != null;
    public bool IsResource => (Flags & 0x2000) != 0;

    /// <summary>Bytes the file occupies (without the padding to a whole block).</summary>
    public long Length => IsNew ? NewLength : ((long)UsedBlocks << 11) - (Flags & 0x7FF);

    internal ImgMeta Meta => new(Dword0, ResourceType, (ushort)(Flags & 0xF800));
}

/// <summary>
/// A GTA IV archive (IMG version 3): a 20-byte header, a table of 16-byte items followed by the items' names, then the files, each
/// starting on a 2048-byte block. The header and table may be encrypted (AES, ECB, 16 rounds) with the key of the game's program.
///
///  * header: identifier 0xA94E2A52, version 3, item count, table size (items + names), item size 16, one unknown word;
///  * item: size/resource flags, resource type, offset in blocks, used blocks, flags (0x2000 = resource; the low 11 bits are the unused
///    bytes of the last block).
///
/// Files are added, replaced and removed in memory and <see cref="Save"/> writes a complete new archive (what was not changed is copied
/// byte for byte; an encrypted table stays encrypted with the same key).
/// </summary>
public sealed class ImgArchive
{
    public const uint Magic = 0xA94E2A52;
    public const int Block = 2048;
    private const int HeaderSize = 0x14;
    private const int ItemSize = 16;

    /// <summary>The 12-byte header every resource file (texture dictionary, model…) starts with: "RSC" and version 5.</summary>
    private const uint ResourceMagic = 0x05435352;

    private readonly string _source;
    private readonly List<ImgEntry> _entries = new();
    private ushort _unknown;
    private byte[]? _key;
    private int _rounds;

    private ImgArchive(string source) => _source = source;

    public string SourcePath => _source;
    public IReadOnlyList<ImgEntry> Entries => _entries;
    public bool IsEncrypted => _key != null;

    public ImgEntry? Find(string name) => _entries.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    // ---- reading -------------------------------------------------------------------------------------

    /// <summary>The file starts with the plain identifier (so its table can be read without a key).</summary>
    public static bool IsPlain(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> b = stackalloc byte[8];
            return fs.Read(b) == 8 && BitConverter.ToUInt32(b) == Magic && BitConverter.ToUInt32(b[4..]) == 3;
        }
        catch { return false; }
    }

    /// <summary>Reads the first 32 bytes of the archive (what the key finder needs).</summary>
    public static byte[]? ReadHead(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[32];
            return fs.Read(head) == 32 ? head : null;
        }
        catch { return null; }
    }

    /// <summary>Does <paramref name="key"/> open this archive's encrypted header (<paramref name="head"/> = its first 32 bytes)?</summary>
    public static int RoundsFor(byte[] head, byte[] key)
    {
        foreach (int rounds in new[] { 16, 1 })
        {
            var h = Crypt(head, key, rounds, decrypt: true);
            if (BitConverter.ToUInt32(h) == Magic && BitConverter.ToUInt32(h.AsSpan(4)) == 3) return rounds;
        }
        return 0;
    }

    /// <summary>Opens an archive. <paramref name="key"/> is needed only when the table is encrypted.</summary>
    public static ImgArchive Open(string path, byte[]? key = null)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length < 32) throw new ImgException("Not an IMG archive: too short.");
        var head = new byte[32];
        fs.ReadExactly(head);

        var img = new ImgArchive(path);
        if (BitConverter.ToUInt32(head) != Magic)
        {
            if (key == null) throw new ImgKeyException();
            int rounds = RoundsFor(head, key);
            if (rounds == 0) throw new ImgKeyException();
            img._key = key;
            img._rounds = rounds;
            head = Crypt(head, key, rounds, decrypt: true);
        }
        else if (BitConverter.ToUInt32(head.AsSpan(4)) != 3) throw new ImgException("Not an IMG version 3 archive.");

        uint count = BitConverter.ToUInt32(head.AsSpan(8));
        uint tableSize = BitConverter.ToUInt32(head.AsSpan(12));
        ushort itemSize = BitConverter.ToUInt16(head.AsSpan(16));
        img._unknown = BitConverter.ToUInt16(head.AsSpan(18));
        if (itemSize != ItemSize || count > 2_000_000 || tableSize < count * ItemSize || tableSize > 256 * 1024 * 1024)
            throw new ImgException("The archive's table is not valid.");

        int extent = Align((int)tableSize + HeaderSize, 16);
        if (extent > fs.Length) throw new ImgException("The archive's table is cut short.");
        var toc = new byte[extent];
        fs.Position = 0;
        fs.ReadExactly(toc);
        if (img._key != null) toc = Crypt(toc, img._key, img._rounds, decrypt: true);

        int names = HeaderSize + (int)count * ItemSize;
        int namesEnd = HeaderSize + (int)tableSize;
        for (int i = 0; i < count; i++)
        {
            int o = HeaderSize + i * ItemSize;
            var e = new ImgEntry
            {
                Dword0 = BitConverter.ToUInt32(toc, o),
                ResourceType = BitConverter.ToUInt32(toc, o + 4),
                SourceOffset = (long)BitConverter.ToUInt32(toc, o + 8) * Block,
                UsedBlocks = BitConverter.ToUInt16(toc, o + 12),
                Flags = BitConverter.ToUInt16(toc, o + 14)
            };
            int end = Array.IndexOf(toc, (byte)0, names, namesEnd - names);
            if (end < 0) throw new ImgException("The archive's names are not valid.");
            e.Name = Encoding.Latin1.GetString(toc, names, end - names);
            names = end + 1;
            if (e.SourceOffset + ((long)e.UsedBlocks << 11) > fs.Length) throw new ImgException($"{e.Name} lies outside the archive.");
            img._entries.Add(e);
        }
        return img;
    }

    /// <summary>The bytes of an entry as stored (without the padding).</summary>
    public byte[] Read(ImgEntry e)
    {
        if (e.NewData != null) return e.NewData;
        if (e.NewPath != null) return File.ReadAllBytes(e.NewPath);
        using var fs = new FileStream(_source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        fs.Position = e.SourceOffset;
        var data = new byte[e.Length];
        fs.ReadExactly(data);
        return data;
    }

    /// <summary>SHA-256 of an entry's stored bytes (hex).</summary>
    public string HashOf(ImgEntry e)
    {
        using var sha = SHA256.Create();
        if (e.NewData != null) return Convert.ToHexString(sha.ComputeHash(e.NewData));
        using Stream s = e.NewPath != null
            ? new FileStream(e.NewPath, FileMode.Open, FileAccess.Read, FileShare.Read)
            : OpenRange(e.SourceOffset, e.Length);
        return Convert.ToHexString(sha.ComputeHash(s));
    }

    private Stream OpenRange(long offset, long length)
    {
        var fs = new FileStream(_source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        fs.Position = offset;
        return new LimitedStream(fs, length);
    }

    // ---- changing ------------------------------------------------------------------------------------

    /// <summary>True when <paramref name="data"/> is a resource file (starts with the resource header).</summary>
    public static bool IsResourceFile(ReadOnlySpan<byte> head) => head.Length >= 12 && BitConverter.ToUInt32(head) == ResourceMagic;

    /// <summary>Adds a file, or replaces the one of the same name, from a file on disk. Its table fields come from the file itself and from the entries already there.</summary>
    public ImgEntry SetFile(string name, string path)
    {
        var info = new FileInfo(path);
        var head = new byte[12];
        int n;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) n = fs.Read(head);
        return Put(name, null, path, info.Length, head.AsSpan(0, n), null);
    }

    /// <summary>Adds a file, or replaces the one of the same name, from bytes.</summary>
    public ImgEntry SetBytes(string name, byte[] data) => Put(name, data, null, data.Length, data, null);

    /// <summary>Puts an entry back as it was (its bytes and table fields saved earlier).</summary>
    public ImgEntry SetRaw(string name, byte[] data, ImgMeta meta) => Put(name, data, null, data.Length, data, meta);

    private ImgEntry Put(string name, byte[]? data, string? path, long length, ReadOnlySpan<byte> head, ImgMeta? meta)
    {
        if (length > (long)ushort.MaxValue * Block) throw new ImgException($"{name} is too large to store in an archive.");
        if (name.Length == 0 || name.Any(c => c == '\0' || c == '\\' || c == '/')) throw new ImgException($"\"{name}\" is not a name an archive can hold.");

        var existing = Find(name);
        bool resource = IsResourceFile(head);
        if (existing != null && existing.IsResource && meta == null && !resource)
            throw new ImgException($"{name} is not a resource file like the one it would replace.");

        ImgMeta m;
        if (meta != null) m = meta.Value;
        else if (resource) m = new ImgMeta(BitConverter.ToUInt32(head[8..]), BitConverter.ToUInt32(head[4..]), 0x2000);
        else
        {
            // A plain file: shaped like the files of the same kind already in the archive.
            string ext = Path.GetExtension(name);
            var like = existing != null && !existing.IsResource ? existing
                : _entries.FirstOrDefault(x => !x.IsResource && Path.GetExtension(x.Name).Equals(ext, StringComparison.OrdinalIgnoreCase));
            bool sizeField = like == null || like.Dword0 == (uint)like.Length;
            m = new ImgMeta(sizeField ? (uint)length : like!.Dword0, like?.ResourceType ?? 0, 0);
        }

        var e = existing ?? new ImgEntry { Name = name };
        e.Dword0 = m.Dword0;
        e.ResourceType = m.ResourceType;
        e.Flags = (ushort)(m.FlagsHigh & 0xF800);
        e.NewData = data;
        e.NewPath = path;
        e.NewLength = length;
        if (existing == null) _entries.Add(e);
        return e;
    }

    public bool Remove(string name)
    {
        var e = Find(name);
        return e != null && _entries.Remove(e);
    }

    // ---- writing -------------------------------------------------------------------------------------

    /// <summary>Writes the archive to <paramref name="path"/> (replacing it; it may be the file this was read from).</summary>
    public void Save(string path, IProgress<long>? written = null, CancellationToken ct = default)
    {
        var names = new MemoryStream();
        foreach (var e in _entries)
        {
            var b = Encoding.Latin1.GetBytes(e.Name);
            names.Write(b);
            names.WriteByte(0);
        }
        int tableSize = _entries.Count * ItemSize + (int)names.Length;
        int dataStart = Align(HeaderSize + tableSize, Block);

        // Layout: every file on its own blocks, one after the other.
        var table = new byte[Align(HeaderSize + tableSize, 16)];
        BitConverter.GetBytes(Magic).CopyTo(table, 0);
        BitConverter.GetBytes(3u).CopyTo(table, 4);
        BitConverter.GetBytes((uint)_entries.Count).CopyTo(table, 8);
        BitConverter.GetBytes((uint)tableSize).CopyTo(table, 12);
        BitConverter.GetBytes((ushort)ItemSize).CopyTo(table, 16);
        BitConverter.GetBytes(_unknown).CopyTo(table, 18);
        long cursor = dataStart;
        var offsets = new long[_entries.Count];
        for (int i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            long len = e.Length;
            long blocks = (len + Block - 1) / Block;
            if (blocks > ushort.MaxValue || cursor / Block > uint.MaxValue) throw new ImgException("The archive would be too large.");
            int o = HeaderSize + i * ItemSize;
            BitConverter.GetBytes(e.Dword0).CopyTo(table, o);
            BitConverter.GetBytes(e.ResourceType).CopyTo(table, o + 4);
            BitConverter.GetBytes((uint)(cursor / Block)).CopyTo(table, o + 8);
            BitConverter.GetBytes((ushort)blocks).CopyTo(table, o + 12);
            BitConverter.GetBytes((ushort)((e.Flags & 0xF800) | (int)(blocks * Block - len))).CopyTo(table, o + 14);
            offsets[i] = cursor;
            cursor += blocks * Block;
        }
        names.ToArray().CopyTo(table, HeaderSize + _entries.Count * ItemSize);
        if (_key != null) table = Crypt(table, _key, _rounds, decrypt: false);

        string tmp = path + ".mx-tmp";
        try
        {
            using (var src = new FileStream(_source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            {
                dst.Write(table);
                Pad(dst, dataStart - table.Length);
                var buffer = new byte[1 << 20];
                long total = 0;
                for (int i = 0; i < _entries.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var e = _entries[i];
                    long len = e.Length;
                    if (e.NewData != null) dst.Write(e.NewData);
                    else if (e.NewPath != null)
                    {
                        using var f = new FileStream(e.NewPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                        f.CopyTo(dst, 1 << 20);
                    }
                    else
                    {
                        src.Position = e.SourceOffset;
                        for (long left = len; left > 0;)
                        {
                            int n = src.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                            if (n <= 0) throw new EndOfStreamException();
                            dst.Write(buffer, 0, n);
                            left -= n;
                        }
                    }
                    Pad(dst, (int)(((len + Block - 1) / Block) * Block - len));
                    total += len;
                    written?.Report(total);
                }
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    private static void Pad(Stream s, long count)
    {
        var zeros = new byte[4096];
        while (count > 0)
        {
            int n = (int)Math.Min(zeros.Length, count);
            s.Write(zeros, 0, n);
            count -= n;
        }
    }

    // ---- helpers -------------------------------------------------------------------------------------

    private static int Align(int value, int to) => (value + to - 1) / to * to;

    /// <summary>The game's way of encrypting an archive's header and table: AES (ECB) applied <paramref name="rounds"/> times to every 16-byte block.</summary>
    public static byte[] Crypt(byte[] data, byte[] key, int rounds, bool decrypt)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        int whole = data.Length / 16 * 16;
        var buf = new byte[whole];
        Array.Copy(data, buf, whole);
        for (int r = 0; r < rounds; r++)
            buf = decrypt ? aes.DecryptEcb(buf, PaddingMode.None) : aes.EncryptEcb(buf, PaddingMode.None);
        if (whole == data.Length) return buf;
        var all = (byte[])data.Clone();
        Array.Copy(buf, all, whole);
        return all;
    }

    private sealed class LimitedStream : Stream
    {
        private readonly Stream _inner;
        private long _left;

        public LimitedStream(Stream inner, long length) { _inner = inner; _left = length; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_left <= 0) return 0;
            int n = _inner.Read(buffer, offset, (int)Math.Min(count, _left));
            _left -= n;
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}

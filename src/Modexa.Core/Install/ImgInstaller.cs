using System.IO;
using Modexa.Core.Diagnostics;
using Modexa.Core.Engine;
using Modexa.Core.I18n;
using Modexa.Core.Img;

namespace Modexa.Core.Install;

/// <summary>
/// GTA IV: puts a mod's files INSIDE a game archive (an .img), the way OpenIV does by hand, without ever touching the game's own
/// archive. FusionFix makes the game read an archive found under <c>update\</c> in place of the one at the same path in the game
/// folder, so the work is done on a copy there: <c>pc\data\cdimages\gtxd.img</c> is looked for in <c>update\</c> first; when it
/// isn't there it is copied from the game and changed there. An archive that already is under <c>update\</c>
/// (<c>update\GTAIV.EFLC.FusionFix\IV\GTAIV.FusionFix.img</c>) is changed where it is.
///
/// Every file the mod adds or replaces is recorded (<see cref="ImgEntryEdit"/>) so removing the mod puts back exactly those files and
/// leaves what other mods put in the same archive; a copy made for the mod is deleted when nothing else uses it.
/// </summary>
public static class ImgInstaller
{
    /// <summary>The place names an archive: anything that ends in .img.</summary>
    public static bool IsArchivePlace(string place)
        => (place ?? "").Trim().Trim('"', '\'').EndsWith(".img", StringComparison.OrdinalIgnoreCase);

    public static bool IsUpdate(string rel) => rel.StartsWith(@"update\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Every .img archive of the game (game-relative), the ones under <c>update\</c> too.</summary>
    public static List<string> FindArchives(string gameFolder)
    {
        var list = new List<string>();
        try
        {
            string root = Path.GetFullPath(gameFolder).TrimEnd('\\') + "\\";
            foreach (var f in Directory.EnumerateFiles(root, "*.img", SearchOption.AllDirectories))
                if (!GameState.IsInside(gameFolder, f)) list.Add(Path.GetRelativePath(root, f));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    // ---- installing ----------------------------------------------------------------------------------

    /// <summary>
    /// Puts <paramref name="files"/> (a file on disk and its name inside the archive) into the archive at <paramref name="archive"/>
    /// (game-relative). Nothing is changed unless every check passes.
    /// </summary>
    public static void Apply(ModInstallRecord record, string archive, IReadOnlyList<(string Source, string Entry)> files,
        IProgress<OivProgress>? progress = null, CancellationToken ct = default)
    {
        string gameFolder = record.GameFolder;
        string rel = archive.Replace('/', '\\').Trim('\\');
        bool inUpdate = IsUpdate(rel);
        string destRel = inUpdate ? rel : @"update\" + rel;
        string dest = Path.Combine(gameFolder, destRel);
        string game = Path.Combine(gameFolder, rel);

        if (files.Count == 0) throw new ModInstallException(ModInstallException.Unsupported, "Nothing to install.");
        if (files.GroupBy(f => f.Entry, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } same)
            throw new ModInstallException(ModInstallException.Unsupported, Loc.Instance.Format("Img_SameNames", same.Key));
        if (!File.Exists(dest) && (inUpdate || !File.Exists(game)))
            throw new ModInstallException(ModInstallException.Unsupported, Loc.Instance.Format("Img_NotFound", rel));

        long total = files.Sum(f => new FileInfo(f.Source).Length), done = 0;
        progress?.Report(new OivProgress(0, total, rel));

        var tracked = record.Files.FirstOrDefault(f => string.Equals(f.Dest, destRel, StringComparison.OrdinalIgnoreCase));
        if (tracked == null)
        {
            // Recorded before anything is written: a failure half-way is still cleaned up.
            tracked = new InstalledFile { Dest = destRel, WasCreated = !File.Exists(dest) };
            record.Files.Add(tracked);
            if (tracked.WasCreated)
            {
                InstallDirs.EnsureFor(record, gameFolder, dest);
                File.Copy(game, dest, overwrite: false);
            }
        }

        var img = OpenArchive(gameFolder, dest, rel, ct);
        tracked.ImgEdits ??= new();
        string backups = ModBackups.DirFor(record);
        foreach (var (source, entry) in files)
        {
            ct.ThrowIfCancellationRequested();
            var old = img.Find(entry);
            var edit = tracked.ImgEdits.FirstOrDefault(e => !e.Reverted && e.Name.Equals(entry, StringComparison.OrdinalIgnoreCase));
            if (edit == null)
            {
                edit = new ImgEntryEdit { Name = entry, WasAdded = old == null };
                if (old != null) edit.OriginalBackup = SaveEntry(backups, img, old);
                tracked.ImgEdits.Add(edit);
            }
            try { img.SetFile(entry, source); }
            catch (ImgException ex) { throw new ModInstallException(ModInstallException.Unsupported, $"{entry}: {ex.Message}", ex); }
            edit.WrittenSha256 = img.HashOf(img.Find(entry)!);
            done += new FileInfo(source).Length;
            progress?.Report(new OivProgress(done, total, entry));
        }

        try { img.Save(dest, ct: ct); }
        catch (ImgException ex) { throw new ModInstallException(ModInstallException.Unsupported, ex.Message, ex); }
        tracked.WrittenStamp = FileStamp.Of(dest);
        progress?.Report(new OivProgress(total, total, null));
    }

    private static ImgArchive OpenArchive(string gameFolder, string path, string shownName, CancellationToken ct)
    {
        try
        {
            if (ImgArchive.IsPlain(path)) return ImgArchive.Open(path);
            var key = Gta4ImgKeys.Find(gameFolder, path, ct);
            if (key == null) throw new ModInstallException(ModInstallException.Unsupported, Loc.Instance.Format("Img_NoKey", shownName));
            return ImgArchive.Open(path, key);
        }
        catch (ImgException ex)
        {
            Log.Error("Open IMG " + path, ex);
            throw new ModInstallException(ModInstallException.Unsupported, Loc.Instance.Format("Img_Unreadable", shownName), ex);
        }
    }

    /// <summary>Saves an archive entry (its table fields and its bytes) so it can be put back.</summary>
    private static string SaveEntry(string dir, ImgArchive img, ImgEntry e)
    {
        AppPaths.EnsureDir(dir);
        string file = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".img-entry");
        var meta = e.Meta;
        using var w = new BinaryWriter(File.Create(file));
        w.Write(meta.Dword0);
        w.Write(meta.ResourceType);
        w.Write(meta.FlagsHigh);
        w.Write((ushort)0);
        w.Write(img.Read(e));
        return file;
    }

    private static (ImgMeta Meta, byte[] Data)? ReadEntry(string? file)
    {
        if (string.IsNullOrEmpty(file) || !File.Exists(file)) return null;
        var all = File.ReadAllBytes(file);
        if (all.Length < 12) return null;
        return (new ImgMeta(BitConverter.ToUInt32(all, 0), BitConverter.ToUInt32(all, 4), BitConverter.ToUInt16(all, 8)), all[12..]);
    }

    // ---- removing ------------------------------------------------------------------------------------

    /// <summary>
    /// Undoes what a mod put into an archive: the files it added are taken out, the ones it replaced are put back — unless the same
    /// file was changed again since, in which case a later mod that replaced it inherits the original (so removing mods in any
    /// order ends at the true original). A copy of the game's archive made for the mod goes when nothing else uses it.
    /// </summary>
    internal static void Revert(ModInstallRecord record, InstalledFile f, string full, IReadOnlyList<ModInstallRecord> later, List<string>? kept)
    {
        var edits = (f.ImgEdits ?? new()).Where(e => !e.Reverted).ToList();
        if (!File.Exists(full)) { foreach (var e in edits) e.Reverted = true; return; } // the archive is gone: nothing left to undo

        var heirs = later.SelectMany(r => r.Files.Select(x => (r, x)))
            .Where(p => !p.x.Reverted && p.x.ImgEdits is { Count: > 0 } && string.Equals(p.x.Dest, f.Dest, StringComparison.OrdinalIgnoreCase))
            .ToList();
        bool untouched = f.WrittenStamp == null || FileStamp.Matches(f.WrittenStamp, full);
        if (f.WasCreated && untouched && heirs.Count == 0)
        {
            File.Delete(full); // a copy only this mod used, as it left it: the game reads its own archive again
            foreach (var e in edits) e.Reverted = true;
            return;
        }

        byte[]? key = null;
        if (!ImgArchive.IsPlain(full))
        {
            key = Gta4ImgKeys.Find(record.GameFolder, full);
            if (key == null) throw new IOException(Loc.Instance.Format("Img_NoKey", f.Dest));
        }
        ImgArchive img;
        try { img = ImgArchive.Open(full, key); }
        catch (ImgException ex) { throw new IOException(Loc.Instance.Format("Img_Unreadable", f.Dest), ex); }

        bool changed = false, left = false;
        foreach (var edit in Enumerable.Reverse(edits))
        {
            var e = img.Find(edit.Name);
            string? now = e == null ? null : img.HashOf(e);
            if (now != null && now == edit.WrittenSha256)
            {
                if (edit.WasAdded) img.Remove(edit.Name);
                else if (ReadEntry(edit.OriginalBackup) is { } saved) img.SetRaw(edit.Name, saved.Data, saved.Meta);
                else { Log.Info($"Uninstall: no original of {edit.Name} in {f.Dest}; left as is."); left = true; continue; }
                changed = true;
                edit.Reverted = true;
                continue;
            }

            // Another mod put its own version there: it now owns the original (put back when it is removed).
            var heir = heirs.SelectMany(p => p.x.ImgEdits!.Select(x => (p.r, x)))
                .FirstOrDefault(p => !p.x.Reverted && p.x.Name.Equals(edit.Name, StringComparison.OrdinalIgnoreCase));
            if (heir.x != null)
            {
                heir.x.WasAdded = edit.WasAdded;
                heir.x.OriginalBackup = ModBackups.HandOver(edit.OriginalBackup, heir.r);
                edit.OriginalBackup = null;
            }
            else if (now != null)
            {
                kept?.Add($"{f.Dest} > {edit.Name}");
                left = true;
            }
            edit.Reverted = true;
        }
        if (changed) img.Save(full);

        if (f.WasCreated)
        {
            // The copy made for this mod: the last mod to leave takes it away.
            if (heirs.Count > 0) heirs[0].x.WasCreated = true;
            else if (!left && File.Exists(full)) File.Delete(full);
        }
    }
}

using System.IO;

namespace Modexa.Core.Install;

/// <summary>Record of one file Modexa created or overwrote, so it can be reverted.</summary>
public sealed class BackupEntry
{
    public string RelativePath { get; set; } = "";
    /// <summary>Path of the saved original under the backups dir, or null if the file was newly created.</summary>
    public string? OriginalBackup { get; set; }
    public bool WasCreated { get; set; }

    /// <summary>
    /// For an archive copy Modexa created in mods\: its <see cref="FileStamp"/> after Modexa's last
    /// write. A different stamp means another tool changed it since (then it is never deleted silently).
    /// </summary>
    public string? WrittenStamp { get; set; }

    /// <summary>For a file replaced INSIDE an archive: its path there (original content in <see cref="OriginalBackup"/>).</summary>
    public string? ArchiveEntryPath { get; set; }

    public bool IsArchiveEntry => ArchiveEntryPath != null;
}

/// <summary>
/// Tracks file changes against a game folder and can revert them. Before overwriting a file it
/// copies the original aside; files Modexa newly creates are recorded so revert can delete them.
/// The log and the originals live in the game folder (see <see cref="GameState"/>).
/// </summary>
public sealed class BackupSession
{
    public const string LogName = "session.json";

    private readonly string _gameFolder;
    private readonly string _logPath;
    private readonly string _originals;
    private readonly List<BackupEntry> _entries;

    public BackupSession(string gameFolder)
    {
        _gameFolder = gameFolder;
        _logPath = Path.Combine(GameState.Dir(gameFolder), LogName);
        _originals = Path.Combine(GameState.Dir(gameFolder), "originals", "game");
        lock (GameState.Gate)
        {
            EarlierData.MoveInto(gameFolder);
            _entries = LoadLog();
        }
    }

    /// <summary>Call before writing to <paramref name="relativePath"/> inside the game folder.</summary>
    public void TrackBeforeWrite(string relativePath)
    {
        string full = Path.Combine(_gameFolder, relativePath);
        if (_entries.Any(e => !e.IsArchiveEntry
                              && string.Equals(e.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase)))
            return; // already have an original/record for this path

        if (File.Exists(full))
        {
            string backupPath = NewBackupPath(relativePath);
            try { File.Copy(full, backupPath, true); }
            catch { backupPath = ""; }
            _entries.Add(new BackupEntry
            {
                RelativePath = relativePath,
                OriginalBackup = string.IsNullOrEmpty(backupPath) ? null : backupPath,
                WasCreated = false
            });
        }
        else
        {
            _entries.Add(new BackupEntry { RelativePath = relativePath, WasCreated = true });
        }
        Save();
    }

    /// <summary>
    /// Call before replacing a file inside an archive (e.g. gameconfig.xml in update.rpf), passing
    /// its current content. Only the first change per entry is recorded, so a revert always returns
    /// to the true original. Content (not TOC positions) is kept: later edits may reorder the TOC.
    /// </summary>
    public void TrackArchiveFile(string archiveRelativePath, string entryPath, byte[] originalContent)
    {
        string entry = entryPath.Replace('\\', '/').Trim('/');
        if (_entries.Any(e => string.Equals(e.ArchiveEntryPath, entry, StringComparison.OrdinalIgnoreCase)
                              && string.Equals(e.RelativePath, archiveRelativePath, StringComparison.OrdinalIgnoreCase)))
            return;
        string backupPath = NewBackupPath(archiveRelativePath + "_" + entry);
        File.WriteAllBytes(backupPath, originalContent);
        _entries.Add(new BackupEntry
        {
            RelativePath = archiveRelativePath,
            ArchiveEntryPath = entry,
            OriginalBackup = backupPath
        });
        Save();
    }

    /// <summary>Restores every tracked file to its original state (deletes created files).</summary>
    public void RevertAll()
    {
        // Archive entries first: their archive may itself be a file we created and delete below.
        var deletedLater = new HashSet<string>(_entries.Where(x => !x.IsArchiveEntry && x.WasCreated).Select(x => x.RelativePath),
            StringComparer.OrdinalIgnoreCase);
        foreach (var e in _entries.Where(x => x.IsArchiveEntry))
        {
            if (deletedLater.Contains(e.RelativePath)) continue; // the whole archive goes anyway
            string archive = Path.Combine(_gameFolder, e.RelativePath);
            try
            {
                if (!File.Exists(archive)) continue;
                if (e.OriginalBackup == null || !File.Exists(e.OriginalBackup)) continue;
                var ed = Rpf.RpfEditor.Open(archive);
                ed.SetFile(e.ArchiveEntryPath!, File.ReadAllBytes(e.OriginalBackup));
                ed.Commit();
            }
            catch (Exception ex) { Diagnostics.Log.Error("Revert archive entry", ex); /* continue with the rest */ }
        }

        var touchedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in _entries.Where(x => !x.IsArchiveEntry))
        {
            string full = Path.Combine(_gameFolder, e.RelativePath);
            try
            {
                if (e.WasCreated)
                {
                    if (File.Exists(full)) File.Delete(full);
                    var dir = Path.GetDirectoryName(full);
                    if (dir != null) touchedDirs.Add(dir);
                }
                else if (!string.IsNullOrEmpty(e.OriginalBackup) && File.Exists(e.OriginalBackup))
                {
                    AppPaths.EnsureDir(Path.GetDirectoryName(full)!);
                    File.Copy(e.OriginalBackup, full, true);
                }
            }
            catch { /* continue reverting the rest */ }
        }

        PruneEmptyDirs(touchedDirs);
        foreach (var e in _entries)
            try { if (!string.IsNullOrEmpty(e.OriginalBackup)) File.Delete(e.OriginalBackup); } catch { }
        _entries.Clear();
        Save();
        GameState.Tidy(_gameFolder);
    }

    private string NewBackupPath(string name)
    {
        GameState.Prepare(_gameFolder);
        AppPaths.EnsureDir(_originals);
        string safe = SafeKey(name);
        // Kept short: the game folder's own path already counts towards Windows' length limit.
        if (safe.Length > 40) safe = safe[^40..];
        return Path.Combine(_originals, $"{safe}.{Guid.NewGuid():N}.bak");
    }

    /// <summary>Removes folders Modexa created that are now empty (deepest first, never the game root).</summary>
    private void PruneEmptyDirs(IEnumerable<string> dirs)
    {
        string root = Path.GetFullPath(_gameFolder).TrimEnd(Path.DirectorySeparatorChar);
        foreach (var start in dirs.OrderByDescending(d => d.Length))
        {
            var dir = start;
            while (!string.IsNullOrEmpty(dir))
            {
                string full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar);
                if (full.Length <= root.Length || !full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) break;
                try
                {
                    if (!Directory.Exists(full) || Directory.EnumerateFileSystemEntries(full).Any()) break;
                    Directory.Delete(full);
                }
                catch { break; }
                dir = Path.GetDirectoryName(full);
            }
        }
    }

    public bool HasBackups => _entries.Count > 0;

    private BackupEntry? CreatedEntry(string relativePath)
        => _entries.FirstOrDefault(e => !e.IsArchiveEntry && e.WasCreated
                                        && string.Equals(e.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when Modexa created this file (game-relative path, e.g. mods\update\update.rpf).</summary>
    public bool Created(string relativePath) => CreatedEntry(relativePath) != null;

    /// <summary>The stamp recorded after Modexa's last write to a file it created (null = unknown).</summary>
    public string? StampOf(string relativePath) => CreatedEntry(relativePath)?.WrittenStamp;

    /// <summary>Records the current stamp of a file Modexa created (call after every write to it).</summary>
    public void Restamp(string relativePath)
    {
        var e = CreatedEntry(relativePath);
        if (e == null) return;
        e.WrittenStamp = FileStamp.Of(Path.Combine(_gameFolder, relativePath));
        Save();
    }

    /// <summary>Stops tracking a created file (it was deleted again).</summary>
    public void Forget(string relativePath)
    {
        if (_entries.RemoveAll(e => !e.IsArchiveEntry && e.WasCreated
                                    && string.Equals(e.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase)) > 0)
            Save();
    }

    /// <summary>Game-relative paths of the files Modexa created (oldest first).</summary>
    public IReadOnlyList<string> CreatedFiles()
        => _entries.Where(e => !e.IsArchiveEntry && e.WasCreated).Select(e => e.RelativePath).ToList();

    /// <summary>True when files inside this archive were changed through the backup log (older prepare data).</summary>
    public bool HasEntriesInside(string archiveRelativePath)
        => _entries.Any(e => e.IsArchiveEntry && string.Equals(
            e.RelativePath.Replace('/', '\\'), archiveRelativePath.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase));

    private void Save()
    {
        try
        {
            lock (GameState.Gate)
            {
                if (_entries.Count > 0) GameState.WriteJson(_gameFolder, _logPath, _entries);
                else if (File.Exists(_logPath)) File.Delete(_logPath);
            }
        }
        catch (Exception ex) { Diagnostics.Log.Error("Save the backup log", ex); }
    }

    private List<BackupEntry> LoadLog()
    {
        try { return GameState.ReadJson<List<BackupEntry>>(_gameFolder, _logPath) ?? new(); }
        catch (Exception ex) { Diagnostics.Log.Error("Read the backup log", ex); return new(); }
    }

    private static string SafeKey(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            s = s.Replace(c, '_');
        return s.Replace(Path.DirectorySeparatorChar, '_').Replace(':', '_');
    }
}

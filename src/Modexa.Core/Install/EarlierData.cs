using System.IO;
using System.Text;
using System.Text.Json;
using Modexa.Core.Diagnostics;

namespace Modexa.Core.Install;

/// <summary>
/// Modexa 1.10 and older kept the mod lists and saved originals in the user's data folder. Each game folder takes its
/// own over the first time it is read, so mods installed before the update stay manageable.
/// </summary>
internal static class EarlierData
{
    private static readonly HashSet<string> Done = new(StringComparer.OrdinalIgnoreCase);

    private static string InstalledFile => AppPaths.InstalledModsFile;
    private static string DisabledFile => Path.Combine(AppPaths.DataDir, "disabled-mods.json");

    /// <summary>The game folders that still have something to take over.</summary>
    public static IEnumerable<string> Folders()
    {
        try
        {
            return ReadList<ModInstallRecord>(InstalledFile).Select(r => r.GameFolder)
                .Concat(ReadList<DisabledMod>(DisabledFile).Select(d => d.GameFolder)).ToList();
        }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>Called under <see cref="GameState.Gate"/>. A failure changes nothing and is tried again next time.</summary>
    public static void MoveInto(string gameFolder)
    {
        try
        {
            string key = AppPaths.DataDir + "|" + GameState.Root(gameFolder);
            if (Done.Contains(key) || !Directory.Exists(gameFolder)) return;
            Move(gameFolder);
            Done.Add(key);
        }
        catch (Exception ex) { Log.Error($"Move the mod list into {gameFolder}", ex); }
    }

    private static void Move(string gameFolder)
    {
        string? session = SessionFileOf(gameFolder);
        if (!File.Exists(InstalledFile) && !File.Exists(DisabledFile) && session == null) return;

        var installed = ReadList<ModInstallRecord>(InstalledFile);
        var disabled = ReadList<DisabledMod>(DisabledFile);
        var mine = installed.Where(r => InstalledModsStore.SameFolder(r.GameFolder, gameFolder)).ToList();
        var off = disabled.Where(d => InstalledModsStore.SameFolder(d.GameFolder, gameFolder)).ToList();
        if (mine.Count == 0 && off.Count == 0 && session == null) return;

        // 1) Copy what they need into the game folder, and note where each old path now lives.
        GameState.Prepare(gameFolder);
        var map = new List<(string From, string To)>();
        var copied = new List<string>();
        void Take(string from, string to)
        {
            if (!Directory.Exists(from)) return;
            CopyTree(from, to);
            map.Add((from, to));
            copied.Add(from);
        }
        foreach (var r in mine)
            Take(Path.Combine(AppPaths.BackupsDir, "mods", r.Id), Path.Combine(GameState.Dir(gameFolder), "originals", r.Id));
        foreach (var d in off)
            Take(Path.Combine(AppPaths.DataDir, "disabled", d.Id), DisabledModsStore.DirFor(gameFolder, d.Id));

        // 2) The list, with its paths pointing at the copies.
        var doc = GameState.Load(gameFolder) ?? new GameStateDoc();
        var node = JsonSerializer.SerializeToNode(new GameStateDoc { Installed = mine, Disabled = off })!;
        GameState.Replace(node, map);
        var moved = node.Deserialize<GameStateDoc>()!;
        foreach (var r in moved.Installed.Where(r => doc.Installed.All(x => x.Id != r.Id)))
        {
            r.GameFolder = GameState.Root(gameFolder);
            doc.Installed.Add(r);
        }
        foreach (var d in moved.Disabled.Where(d => doc.Disabled.All(x => x.Id != d.Id)))
        {
            d.GameFolder = GameState.Root(gameFolder);
            doc.Disabled.Add(d);
        }
        if (doc.Installed.Count > 0 || doc.Disabled.Count > 0)
            GameState.WriteJson(gameFolder, GameState.FilePath(gameFolder), doc);

        // 3) The log of game archive copies.
        if (session != null)
        {
            var entries = JsonSerializer.Deserialize<List<BackupEntry>>(File.ReadAllText(session)) ?? new();
            foreach (var e in entries.Where(e => !string.IsNullOrEmpty(e.OriginalBackup) && File.Exists(e.OriginalBackup)))
            {
                string to = Path.Combine(GameState.Dir(gameFolder), "originals", "game", Path.GetFileName(e.OriginalBackup!));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(e.OriginalBackup!, to, overwrite: true);
                copied.Add(e.OriginalBackup!);
                e.OriginalBackup = to;
            }
            string target = Path.Combine(GameState.Dir(gameFolder), BackupSession.LogName);
            var there = GameState.ReadJson<List<BackupEntry>>(gameFolder, target) ?? new();
            there.AddRange(entries.Where(e => !there.Any(x => x.RelativePath == e.RelativePath && x.ArchiveEntryPath == e.ArchiveEntryPath)));
            if (there.Count > 0) GameState.WriteJson(gameFolder, target, there);
            copied.Add(session);
        }

        // 4) Only now let go of the old copies.
        Keep(InstalledFile, installed.Where(r => !mine.Contains(r)).ToList());
        Keep(DisabledFile, disabled.Where(d => !off.Contains(d)).ToList());
        foreach (var path in copied)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
                else if (File.Exists(path)) File.Delete(path);
            }
            catch { /* left over, never read again */ }
        }
        GameState.Remember(gameFolder);
        Log.Info($"Moved {mine.Count} installed and {off.Count} disabled mod(s) into {gameFolder}");
    }

    /// <summary>The old log of one game folder (it was named after the folder's path).</summary>
    private static string? SessionFileOf(string gameFolder)
    {
        foreach (var written in new[] { gameFolder, GameState.Root(gameFolder), GameState.Root(gameFolder) + "\\" })
        {
            string name = written;
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            string file = Path.Combine(AppPaths.BackupsDir, name.Replace(Path.DirectorySeparatorChar, '_').Replace(':', '_') + ".json");
            if (File.Exists(file)) return file;
        }
        return null;
    }

    private static List<T> ReadList<T>(string file)
        => File.Exists(file) ? JsonSerializer.Deserialize<List<T>>(File.ReadAllText(file)) ?? new() : new();

    /// <summary>Rewrites an old list with what other game folders still need; an emptied one is only renamed.</summary>
    private static void Keep<T>(string file, List<T> rest)
    {
        if (!File.Exists(file)) return;
        if (rest.Count == 0) File.Move(file, Path.ChangeExtension(file, ".old.json"), overwrite: true);
        else AppPaths.WriteAllTextAtomic(file, JsonSerializer.Serialize(rest), Encoding.UTF8);
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
    }
}

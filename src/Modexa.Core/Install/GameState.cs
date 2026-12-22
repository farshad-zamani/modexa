using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Modexa.Core.Diagnostics;
using Modexa.Core.Settings;

namespace Modexa.Core.Install;

/// <summary>The list kept in one game folder (see <see cref="GameState"/>).</summary>
public sealed class GameStateDoc
{
    public int Format { get; set; } = 1;
    public List<ModInstallRecord> Installed { get; set; } = new();
    public List<DisabledMod> Disabled { get; set; } = new();
}

/// <summary>
/// Everything Modexa knows about the mods of one game folder — the list of installed and disabled mods, the saved
/// originals and the kept files of disabled mods — lives inside that folder, in <c>ModState\</c>:
///
///   mods.json      what is installed or turned off
///   session.json   game archive copies Modexa made
///   originals\     the files as they were before each mod
///   kept\          disabled mods, so they can be turned on again
///
/// A copy or a restored backup of the game therefore brings its own list, on this computer or at another path.
/// Nothing is cached: it is read from disk every time it is needed, and <see cref="Signature"/> tells when
/// something outside Modexa replaced it. Paths inside the files are stored relative to the game folder.
/// </summary>
public static class GameState
{
    public const string FolderName = "ModState";
    public const string FileName = "mods.json";
    private const string NoteName = "read-me.txt";

    private const string GameToken = "%Game%";
    private const string StateToken = "%State%";

    internal static readonly object Gate = new();

    private static readonly Dictionary<string, int> OwnWrites = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    // ---- places --------------------------------------------------------------------------------------

    /// <summary>The game folder in one written form.</summary>
    public static string Root(string gameFolder)
    {
        try
        {
            string full = Path.GetFullPath(gameFolder).TrimEnd('\\', '/');
            return full.EndsWith(':') ? full + "\\" : full; // a drive's root keeps its separator
        }
        catch { return gameFolder; }
    }

    public static string Dir(string gameFolder) => Path.Combine(Root(gameFolder), FolderName);

    public static string FilePath(string gameFolder) => Path.Combine(Dir(gameFolder), FileName);

    /// <summary>Is this path (game-relative or full) Modexa's own folder, or inside it? A mod may never write there.</summary>
    public static bool IsInside(string gameFolder, string path)
    {
        try
        {
            string dir = Dir(gameFolder);
            string full = Path.GetFullPath(Path.Combine(Root(gameFolder), path)).TrimEnd('\\', '/');
            return full.Equals(dir, StringComparison.OrdinalIgnoreCase)
                   || full.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    // ---- the list ------------------------------------------------------------------------------------

    /// <summary>The folder's list: empty when it has none, or when it can't be read right now.</summary>
    public static GameStateDoc Read(string gameFolder)
    {
        if (string.IsNullOrWhiteSpace(gameFolder)) return new GameStateDoc();
        lock (Gate)
        {
            EarlierData.MoveInto(gameFolder);
            try
            {
                var doc = Load(gameFolder);
                if (doc == null) return new GameStateDoc();
                Remember(gameFolder);
                return doc;
            }
            catch (Exception ex)
            {
                Log.Error($"Read the mod list of {gameFolder}", ex);
                return new GameStateDoc();
            }
        }
    }

    /// <summary>True when the folder has a list and it can be read (so what is not in it is really not there).</summary>
    public static bool HasReadableList(string gameFolder)
    {
        lock (Gate)
        {
            try { return Load(gameFolder) != null; }
            catch { return false; }
        }
    }

    /// <summary>Changes the folder's list and saves it. A damaged list is put aside first, never silently overwritten.</summary>
    public static void Edit(string gameFolder, Action<GameStateDoc> change)
    {
        lock (Gate)
        {
            if (!Directory.Exists(gameFolder)) throw new DirectoryNotFoundException(gameFolder);
            EarlierData.MoveInto(gameFolder);
            GameStateDoc doc;
            try { doc = Load(gameFolder) ?? new GameStateDoc(); }
            catch (JsonException ex)
            {
                Log.Error($"The mod list of {gameFolder} is damaged; kept aside", ex);
                File.Move(FilePath(gameFolder), FilePath(gameFolder) + $".damaged-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true);
                doc = new GameStateDoc();
            }
            change(doc);
            WriteJson(gameFolder, FilePath(gameFolder), doc);
            Remember(gameFolder);
        }
    }

    /// <summary>The list as it is on disk (null = none). Throws when it can't be read.</summary>
    internal static GameStateDoc? Load(string gameFolder) => ReadJson<GameStateDoc>(gameFolder, FilePath(gameFolder));

    internal static T? ReadJson<T>(string gameFolder, string file) where T : class
    {
        if (!File.Exists(file)) return null;
        string json;
        // Shared, so a backup tool that is putting the folder back is never held up.
        using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            json = reader.ReadToEnd();
        var node = JsonNode.Parse(json) ?? throw new JsonException("Empty list file.");
        Replace(node, new[] { (StateToken, Dir(gameFolder)), (GameToken, Root(gameFolder)) });
        return node.Deserialize<T>() ?? throw new JsonException("Empty list file.");
    }

    internal static void WriteJson<T>(string gameFolder, string file, T value)
    {
        var node = JsonSerializer.SerializeToNode(value, Indented)!;
        Replace(node, new[] { (Dir(gameFolder), StateToken), (Root(gameFolder), GameToken) });
        Prepare(gameFolder);
        string temp = file + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(Encoding.UTF8.GetBytes(node.ToJsonString(Indented)));
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, file, overwrite: true);
        Wrote(gameFolder);
    }

    private static void Wrote(string gameFolder) => OwnWrites[Root(gameFolder)] = OwnWrites.GetValueOrDefault(Root(gameFolder)) + 1;

    /// <summary>How often Modexa itself wrote this folder's lists since it started: its own work is no outside change.</summary>
    public static int Writes(string gameFolder)
    {
        lock (Gate) return OwnWrites.GetValueOrDefault(Root(gameFolder));
    }

    /// <summary>Makes Modexa's folder in the game folder, with a note for whoever opens it.</summary>
    internal static void Prepare(string gameFolder)
    {
        string dir = Dir(gameFolder);
        Directory.CreateDirectory(dir);
        string note = Path.Combine(dir, NoteName);
        try
        {
            if (!File.Exists(note))
                File.WriteAllText(note,
                    "Your mod manager keeps the list of installed mods, and the files they replaced, in this folder.\r\n" +
                    "Keep it with the game: a backup that includes it can be managed again after it is restored.\r\n\r\n" +
                    "فهرست مادهای نصب‌شده و فایل‌های اصلیِ جایگزین‌شده در این پوشه نگهداری می‌شود.\r\n" +
                    "آن را پاک نکنید؛ با بک‌آپ و ریستور بازی همراه آن می‌ماند و مادها همچنان قابل مدیریت‌اند.\r\n",
                    new UTF8Encoding(true));
        }
        catch { /* the note is only a courtesy */ }
    }

    /// <summary>
    /// Removes folders inside <c>ModState\</c> that hold nothing any more; with nothing installed, turned off or
    /// saved, the whole of it goes, so the game folder is left as it was found.
    /// </summary>
    public static void Tidy(string gameFolder)
    {
        lock (Gate)
        {
            try
            {
                string dir = Dir(gameFolder);
                if (!Directory.Exists(dir)) return;
                foreach (var sub in new[] { "originals", "kept" })
                {
                    string top = Path.Combine(dir, sub);
                    if (!Directory.Exists(top)) continue;
                    foreach (var d in Directory.GetDirectories(top, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).Append(top))
                        if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
                }
                // Anything else in there (originals, a log, a list put aside as damaged) keeps the folder.
                if (Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).Any(n =>
                        !FileName.Equals(n, StringComparison.OrdinalIgnoreCase) && !NoteName.Equals(n, StringComparison.OrdinalIgnoreCase)))
                    return;
                var doc = Load(gameFolder);
                if (doc != null && (doc.Installed.Count > 0 || doc.Disabled.Count > 0)) return;
                Directory.Delete(dir, true);
                Wrote(gameFolder);
            }
            catch { /* something left behind is harmless */ }
        }
    }

    /// <summary>Replaces the start of every path in the tree (the longer, more specific prefix is listed first).</summary>
    internal static void Replace(JsonNode? node, IReadOnlyList<(string From, string To)> map)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                    if (obj[key] is JsonValue value && value.TryGetValue(out string? text) && text != null)
                    {
                        string changed = Swap(text, map);
                        if (changed != text) obj[key] = changed;
                    }
                    else Replace(obj[key], map);
                break;
            case JsonArray array:
                for (int i = 0; i < array.Count; i++)
                    if (array[i] is JsonValue value && value.TryGetValue(out string? text) && text != null)
                    {
                        string changed = Swap(text, map);
                        if (changed != text) array[i] = changed;
                    }
                    else Replace(array[i], map);
                break;
        }
    }

    private static string Swap(string value, IReadOnlyList<(string From, string To)> map)
    {
        foreach (var (from, to) in map)
        {
            if (!value.StartsWith(from, StringComparison.OrdinalIgnoreCase)) continue;
            if (value.Length == from.Length) return to;
            if (value[from.Length] is '\\' or '/') return to.TrimEnd('\\') + value[from.Length..];
            if (from.EndsWith('\\')) return to.TrimEnd('\\') + "\\" + value[from.Length..];
        }
        return value;
    }

    // ---- which folders there are -----------------------------------------------------------------------

    private static string RegistryFile => Path.Combine(AppPaths.DataDir, "game-folders.json");

    private static List<string> Registry()
    {
        try
        {
            if (File.Exists(RegistryFile)) return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(RegistryFile)) ?? new();
        }
        catch { }
        return new();
    }

    /// <summary>Notes that this folder holds a list, so it is found even when it is not the chosen game folder.</summary>
    public static void Remember(string gameFolder)
    {
        lock (Gate)
        {
            var list = Registry();
            if (list.Any(f => InstalledModsStore.SameFolder(f, gameFolder))) return;
            list.Add(Root(gameFolder));
            try { AppPaths.WriteAllTextAtomic(RegistryFile, JsonSerializer.Serialize(list, Indented), Encoding.UTF8); }
            catch (Exception ex) { Log.Error("Remember game folder", ex); }
        }
    }

    /// <summary>Every game folder Modexa knows: the chosen ones and any that held mods before.</summary>
    public static List<string> KnownFolders()
    {
        lock (Gate)
        {
            var settings = AppSettings.Load();
            return Registry()
                .Concat(new[] { settings.GtaVFolder, settings.GtaVEnhancedFolder, settings.GtaSaFolder }.OfType<string>())
                .Concat(settings.GameFolders.Values)
                .Concat(EarlierData.Folders())
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Select(Root)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    // ---- changes made outside Modexa --------------------------------------------------------------------

    /// <summary>
    /// A fingerprint of what a restored backup (or a game update) would change: the mod list and the programs and
    /// loaders in the game folder. Another value means the pages should read the folder again.
    /// </summary>
    public static string Signature(string gameFolder)
    {
        try
        {
            if (!Directory.Exists(gameFolder)) return "gone";
            var text = new StringBuilder();
            text.Append(HashOf(FilePath(gameFolder))).Append('|').Append(HashOf(Path.Combine(Dir(gameFolder), BackupSession.LogName)));
            foreach (var file in new DirectoryInfo(Root(gameFolder)).EnumerateFiles()
                         .Where(f => f.Extension.ToLowerInvariant() is ".exe" or ".dll" or ".asi")
                         .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                text.Append('|').Append(file.Name).Append(':').Append(file.Length).Append(':').Append(file.LastWriteTimeUtc.Ticks);
            return text.ToString();
        }
        catch { return "busy"; } // being written right now
    }

    private static string HashOf(string file)
    {
        if (!File.Exists(file)) return "-";
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}

using System.IO;
using System.Text.RegularExpressions;
using Modexa.Core.Engine;
using Modexa.Core.Format;
using Modexa.Core.Prepare;

namespace Modexa.Core.Install;

/// <summary>What was found in something a user gave for a game that installs mods by their structure.</summary>
public enum GameModPlanKind
{
    /// <summary>Mods to install (<see cref="GameModPlan.Items"/>).</summary>
    Ready,
    /// <summary>Nothing in it looks like a mod for this game.</summary>
    NoMods,
    /// <summary>The mod is made for other patches than the game's (Cyberpunk 2077).</summary>
    WrongVersion,
    /// <summary>The mod has a version per patch and the game's patch isn't known: ask the user (Cyberpunk 2077).</summary>
    NeedsPatch
}

/// <summary>
/// One mod found: files that go into the game folder, each with its place. An item whose place Modexa can't
/// tell for sure (<see cref="NeedsPlace"/>) holds the files by their path inside the mod; the user says where they go.
/// An item that can't be installed as things are (<see cref="Refused"/>) is only shown, with the reason in <see cref="Detail"/>.
/// </summary>
public sealed class GameModItem
{
    public string Title { get; init; } = "";
    /// <summary>Where it sits in what the user gave (for the list), or null when it is the top.</summary>
    public string? Location { get; init; }
    /// <summary>The patch it is made for, or null when it doesn't name one.</summary>
    public string? Version { get; init; }
    /// <summary>The file or folder it came from (shown in the installed list).</summary>
    public string SourceName { get; set; } = "";
    public string SourcePath { get; set; } = "";
    /// <summary>The folder the files' paths inside the mod are counted from.</summary>
    public string BaseDir { get; init; } = "";
    /// <summary>Each file and where it goes (game-relative). For <see cref="NeedsPlace"/>: its path inside the mod.</summary>
    public List<(string Source, string Dest)> Files { get; init; } = new();
    /// <summary>A short label next to the title ("LML", "ASI", "Update"…).</summary>
    public string? Badge { get; init; }
    /// <summary>One line about it: why it is refused, or why its place is asked.</summary>
    public string? Detail { get; init; }
    /// <summary>The place is given by the user.</summary>
    public bool NeedsPlace { get; init; }
    /// <summary>Shown only: it can't be installed (the reason is in <see cref="Detail"/>).</summary>
    public bool Refused { get; init; }
    /// <summary>The user may give another place for an item whose place Modexa did choose (the small "install somewhere else" button).</summary>
    public bool CanPlace { get; init; }
    /// <summary>
    /// GTA IV: the files go INSIDE a game archive (an .img): the archive's path from the game folder. <see cref="Files"/> then
    /// holds each file and its name inside the archive.
    /// </summary>
    public string? Archive { get; init; }
    /// <summary>The files are of kinds that only live inside game archives (textures, models…): the place asked is an archive.</summary>
    public bool ImgBound { get; init; }

    /// <summary>The game folders it adds to ("archive", "r6", "red4ext"…).</summary>
    public IReadOnlyList<string> Folders => Files.Select(f => f.Dest.Split('\\')[0]).Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// What goes where, one line per file or folder at the top of the mod: "Menyoo.asi → game folder",
    /// "menyooStuff\ → game folder\plugins\". <paramref name="gameLabel"/> names the game folder.
    /// </summary>
    public IReadOnlyList<(string Name, string Destination)> Targets(string gameLabel)
    {
        var lines = new List<(string, string)>();
        if (Archive != null)
        {
            // The archive is changed on a copy under update\ (the game's own file stays as it is).
            string shown = ImgInstaller.IsUpdate(Archive) ? Archive : @"update\" + Archive;
            lines.Add((Files.Count == 1 ? Files[0].Dest : Files.Count + " ×", gameLabel + "\\" + shown));
            return lines;
        }
        if (NeedsPlace || BaseDir.Length == 0) return lines;
        foreach (var g in Files.GroupBy(f => Top(Path.GetRelativePath(BaseDir, f.Source)), StringComparer.OrdinalIgnoreCase))
        {
            var first = g.First();
            string inner = Path.GetRelativePath(BaseDir, first.Source);
            string parent = first.Dest.EndsWith(inner, StringComparison.OrdinalIgnoreCase)
                ? first.Dest[..^inner.Length]
                : (Path.GetDirectoryName(first.Dest) ?? "") + "\\";
            string where = parent.Trim('\\');
            lines.Add((g.Key, where.Length == 0 ? gameLabel : gameLabel + "\\" + where + "\\"));
        }
        return lines;
    }

    private static string Top(string rel)
    {
        int slash = rel.IndexOf('\\');
        return slash > 0 ? rel[..(slash + 1)] : rel;
    }
}

public sealed class GameModPlan
{
    public GameModPlanKind Kind { get; set; }
    public List<GameModItem> Items { get; } = new();
    /// <summary>The patches the mod names (to tell the user which ones it is for).</summary>
    public List<string> Versions { get; } = new();
}

/// <summary>
/// What every game that installs mods by their structure (Cyberpunk 2077, Red Dead Redemption 2, GTA IV) shares:
/// reading what a user gave (a folder, or an archive unpacked into a work folder, passwords included), ignoring what is
/// never a mod's content, and copying files into the game folder so that each is recorded and the mod can be removed exactly.
/// </summary>
public static class GameMods
{
    /// <summary>The password of the WTMod.com downloads (tried quietly; anything else is asked for).</summary>
    private static readonly string[] KnownPasswords = { "WTMod.com" };

    public static readonly string[] ArchiveExtensions = { ".zip", ".rar", ".7z" };

    public static bool IsArchive(string path)
        => File.Exists(path) && ArchiveExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    // ---- reading -------------------------------------------------------------------------------------

    /// <summary>
    /// The folder to read: the folder itself, or the archive unpacked into <paramref name="workDir"/>. An archive inside it
    /// (one level deep) is unpacked too when <paramref name="hasMods"/> finds no mod in what came out. A protected archive is
    /// opened with the password the mod site uses, else <paramref name="askPassword"/> asks for it (null = cancelled).
    /// </summary>
    public static string Unpack(string path, string workDir, Func<string, bool> hasMods, IProgress<int>? progress = null,
        Func<string, string?>? askPassword = null, CancellationToken ct = default)
    {
        if (Directory.Exists(path)) return path;
        string dir = Path.Combine(workDir, "mod-" + Guid.NewGuid().ToString("N")[..8]);
        UnpackWithPassword(path, dir, progress, askPassword, ct);

        if (!hasMods(dir))
            foreach (var inner in Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Where(IsArchive).ToList())
            {
                string target = Path.Combine(Path.GetDirectoryName(inner)!, Path.GetFileNameWithoutExtension(inner));
                try { UnpackWithPassword(inner, target, null, askPassword, ct); File.Delete(inner); }
                catch (OperationCanceledException) { throw; }
                catch { TryDelete(target); }
            }
        return dir;
    }

    private static void UnpackWithPassword(string archive, string dir, IProgress<int>? progress, Func<string, string?>? askPassword, CancellationToken ct)
    {
        if (!BundleArchive.IsEncrypted(archive)) { Extract(archive, dir, null, progress, ct); return; }
        foreach (var pw in KnownPasswords)
            if (TryExtract(archive, dir, pw, progress, ct)) return;
        string name = Path.GetFileName(archive);
        while (askPassword?.Invoke(name) is { Length: > 0 } entered)
        {
            if (TryExtract(archive, dir, entered, progress, ct)) return;
            name = Path.GetFileName(archive) + "\n" + I18n.Loc.Instance["Raw_WrongPassword"];
        }
        throw new ModInstallException(ModInstallException.BadPackage, I18n.Loc.Instance.Format("Raw_NeedsPassword", Path.GetFileName(archive)));
    }

    private static bool TryExtract(string archive, string dir, string password, IProgress<int>? progress, CancellationToken ct)
    {
        try { Extract(archive, dir, password, progress, ct); return true; }
        catch (OperationCanceledException) { throw; }
        catch { TryDelete(dir); return false; } // a wrong password leaves garbage behind
    }

    /// <summary>Unpacks an archive into <paramref name="dir"/> (nothing is ever written outside it).</summary>
    public static void Extract(string archive, string dir, string? password, IProgress<int>? progress, CancellationToken ct)
    {
        string root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        BundleArchive.Extract(archive, password, key =>
        {
            string full = Path.GetFullPath(Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar)));
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null; // never outside the work folder
        }, progress, ct);
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }

    // ---- what is never a mod's content --------------------------------------------------------------

    private static readonly string[] Junk = { "thumbs.db", "desktop.ini", ".ds_store" };

    /// <summary>Documents and pictures: not part of a mod when they sit at its top.</summary>
    private static readonly string[] Documents =
    {
        ".txt", ".md", ".pdf", ".htm", ".html", ".rtf", ".doc", ".docx", ".nfo", ".odt",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".mp4", ".webm"
    };

    /// <summary>Programs and shortcuts: never copied into a game by Modexa.</summary>
    private static readonly string[] Programs = { ".exe", ".bat", ".cmd", ".msi", ".lnk", ".url", ".ps1", ".vbs" };

    private static readonly Regex UninstallName = new(@"un-?install|uninstaller|remover\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// A file that is never installed: junk, a program, a shortcut, or a mod's own uninstaller (in Modexa a mod is
    /// removed with "Remove mod").
    /// </summary>
    public static bool IsNeverInstalled(string path)
    {
        string name = Path.GetFileName(path).ToLowerInvariant();
        if (Junk.Contains(name) || path.Contains(@"\__MACOSX\", StringComparison.OrdinalIgnoreCase)) return true;
        string ext = Path.GetExtension(name);
        return Programs.Contains(ext) || UninstallName.IsMatch(name);
    }

    /// <summary>A readme, licence or picture (at the top of a mod such files are not part of it).</summary>
    public static bool IsDocument(string path)
    {
        string name = Path.GetFileName(path).ToLowerInvariant();
        string ext = Path.GetExtension(name);
        if (Documents.Contains(ext)) return true;
        return ext.Length == 0 && (name.StartsWith("readme") || name.StartsWith("license") || name.StartsWith("licence") || name.StartsWith("changelog"));
    }

    /// <summary>Every file under <paramref name="dir"/> that could belong to a mod.</summary>
    public static List<string> FilesUnder(string dir)
        => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Where(f => !IsNeverInstalled(f)).ToList();

    /// <summary>Operating-system leftovers that are never a mod's content (Thumbs.db, desktop.ini, __MACOSX…).</summary>
    public static bool IsJunk(string path)
        => Junk.Contains(Path.GetFileName(path).ToLowerInvariant()) || path.Contains(@"\__MACOSX\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Every file under a folder whose place is already decided — by the mod's own folder structure, or by the user. Whatever its
    /// format, a file in such a folder belongs to the mod and is copied (a helper program, a readme the author put there, data);
    /// only operating-system leftovers stay out. Nothing is learned by file name.
    /// </summary>
    public static List<string> AllFilesUnder(string dir)
        => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Where(f => !IsJunk(f)).ToList();

    /// <summary>
    /// A program that sits straight in the game folder is the game's own (or its launcher): a mod may never write it.
    /// A program inside a folder of the mod (plugins\Tool\helper.exe) is the mod's and is copied like everything else there.
    /// </summary>
    public static bool IsGameProgram(string dest)
    {
        string d = dest.Replace('/', '\\').TrimStart('\\');
        return !d.Contains('\\') && Path.GetExtension(d).Equals(".exe", StringComparison.OrdinalIgnoreCase);
    }

    // ---- too many parts at once ------------------------------------------------------------------------

    private static readonly Regex OptionalWords = new(
        @"(^|[\\/ _\-.])(optionals?|options?|recommended|alternat(?:e|ives?)|extras?|variants?|add-?ons?|choose|choices?|main[ _\-]?(?:files?|mod)|patch(?:es)?)($|[\\/ _\-.])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>How many separate mods in one list make it hard to choose safely.</summary>
    public const int CrowdedCount = 6;

    /// <summary>
    /// True when what was found is too crowded to install as one go: many separate parts, or a few with folders such as
    /// "Main Files" / "Optionals" / "Recommended Mods" whose parts may do the same job and clash. The user is then told to
    /// give the mod's main folder on its own, then the optional ones one by one.
    /// </summary>
    public static bool IsCrowded(IReadOnlyCollection<(string Title, string? Location)> parts)
    {
        if (parts.Count >= CrowdedCount) return true;
        return parts.Count >= 3 && parts.Count(p => p.Location != null && OptionalWords.IsMatch(p.Location)) >= 1;
    }

    /// <summary>
    /// Looks through wrapper folders: a folder that holds nothing but one folder ("Mod v1.2\Mod\…") is the same as that folder.
    /// </summary>
    public static string Unwrap(string dir)
    {
        dir = dir.TrimEnd('\\');
        while (true)
        {
            var files = Directory.GetFiles(dir).Where(f => !IsNeverInstalled(f) && !IsDocument(f)).ToList();
            var dirs = Directory.GetDirectories(dir).Where(d => !Path.GetFileName(d).Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)).ToList();
            if (files.Count > 0 || dirs.Count != 1) return dir;
            dir = dirs[0];
        }
    }

    /// <summary>A name safe to use as a folder name (spaces and dots at the ends removed, no path characters).</summary>
    public static string SafeName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        string s = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        return s.Length == 0 ? "mod" : s;
    }

    // ---- installing ----------------------------------------------------------------------------------

    /// <summary>
    /// Copies the mod's files into the game folder, recording each so the mod can be removed exactly: a file that
    /// was there is saved first, a file the mod adds is deleted again, the folders it created go when empty.
    /// </summary>
    /// <param name="gameKey">The game key written on the record ("Cp2077", "Rdr2", "GtaIV").</param>
    /// <param name="isProtected">The game's own programs and archives, which a mod may never write.</param>
    public static ModInstallRecord Install(GameModItem item, string gameFolder, string gameKey, Func<string, bool> isProtected,
        IProgress<OivProgress>? progress = null)
    {
        if (item.NeedsPlace || item.Refused)
            throw new ModInstallException(ModInstallException.Unsupported, item.Detail ?? "Nothing to install.");
        return Copy(item, item.Files, gameFolder, gameKey, isProtected, progress);
    }

    /// <summary>
    /// Installs an item whose place the user gave: a folder of the game ("" = the game folder itself), as it is.
    /// Nothing outside the game folder is ever written.
    /// </summary>
    public static ModInstallRecord InstallAt(GameModItem item, string place, string gameFolder, string gameKey, Func<string, bool> isProtected,
        IProgress<OivProgress>? progress = null)
    {
        string folder = NormalizePlace(place, gameFolder);
        // An item that waited for a place holds each file by its path inside the mod; one Modexa placed (and the user moves) is read
        // from where the files sit in the mod: its own structure is kept under the place given.
        var files = item.Files.Select(f =>
        {
            string rel = item.NeedsPlace || item.BaseDir.Length == 0 ? f.Dest : Path.GetRelativePath(item.BaseDir, f.Source);
            return (f.Source, Dest: folder.Length == 0 ? rel : folder + "\\" + rel);
        }).ToList();
        if (files.Count == 0) throw new ModInstallException(ModInstallException.Unsupported, "Nothing to install.");
        return Copy(item, files, gameFolder, gameKey, isProtected, progress);
    }

    /// <summary>A place the user typed ("plugins", "\update\pc", a full path inside the game folder) as a clean game-relative folder.</summary>
    public static string NormalizePlace(string place, string gameFolder)
    {
        string s = (place ?? "").Trim().Trim('"', '\'').Replace('/', '\\').Trim();
        string game = Path.GetFullPath(gameFolder).TrimEnd('\\');
        if (s.Equals(game, StringComparison.OrdinalIgnoreCase)) return "";
        if (s.StartsWith(game + "\\", StringComparison.OrdinalIgnoreCase)) s = s[(game.Length + 1)..];
        s = s.Trim('\\');
        if (s is "." or "") return "";
        var segs = s.Split('\\', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (Path.IsPathRooted(s) || s.Contains(':') || segs.Any(x => x is "." or ".." || x.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new ModInstallException(ModInstallException.Unsupported, I18n.Loc.Instance.Format("Mods_BadPlace", place ?? ""));
        return string.Join('\\', segs);
    }

    private static ModInstallRecord Copy(GameModItem item, IReadOnlyList<(string Source, string Dest)> files, string gameFolder, string gameKey,
        Func<string, bool> isProtected, IProgress<OivProgress>? progress)
    {
        if (!Directory.Exists(gameFolder)) throw new DirectoryNotFoundException(gameFolder);
        var record = new ModInstallRecord
        {
            Name = item.Title,
            ModType = MxaModType.Loose,
            Game = gameKey,
            GameFolder = gameFolder,
            Source = item.SourceName,
            SourcePath = item.SourcePath,
            Version = item.Version
        };

        string root = Path.GetFullPath(gameFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        // Everything is checked before the first file is written: a mod is installed whole or not at all.
        foreach (var (_, dest) in files)
            if (isProtected(dest) || !Path.GetFullPath(Path.Combine(gameFolder, dest)).StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new ModInstallException(ModInstallException.Unsupported, $"Refused destination: {dest}");

        long total = files.Sum(f => new FileInfo(f.Source).Length), done = 0;
        try
        {
            foreach (var (source, dest) in files)
            {
                progress?.Report(new OivProgress(done, total, dest));
                LooseFileInstaller.CopyTracked(record, source, dest);
                done += new FileInfo(source).Length;
            }
            progress?.Report(new OivProgress(total, total, null));
        }
        catch
        {
            LooseFileInstaller.Uninstall(record); // never leave a half-installed mod behind
            throw;
        }
        return record;
    }
}

using System.IO;
using System.Text.Json;
using Modexa.Core.Format;

namespace Modexa.Core.Install;

/// <summary>One file a mod placed, changed or deleted on disk, with enough info to revert it precisely.</summary>
public sealed class InstalledFile
{
    public string Dest { get; set; } = "";                 // relative to game folder
    public string? OriginalBackup { get; set; }            // saved original, or null if newly created
    public bool WasCreated { get; set; }
    /// <summary>The mod deleted this file (the original is in <see cref="OriginalBackup"/>).</summary>
    public bool WasDeleted { get; set; }
    /// <summary><see cref="FileStamp"/> right after the mod wrote it.</summary>
    public string? WrittenStamp { get; set; }
    /// <summary>For text/XML files the mod edited in place: the individual edits (see <see cref="EditJournal"/>).</summary>
    public EditJournal? Journal { get; set; }
    /// <summary>For a game archive (IMG) the mod put files into: each file it added or replaced, so only those are undone.</summary>
    public List<ImgEntryEdit>? ImgEdits { get; set; }
    /// <summary>Set once undone (so a retried uninstall skips it).</summary>
    public bool Reverted { get; set; }
}

/// <summary>One file a mod added to, or replaced in, a game archive (IMG), with what is needed to put it back.</summary>
public sealed class ImgEntryEdit
{
    public string Name { get; set; } = "";
    /// <summary>The mod added it (nothing was there before).</summary>
    public bool WasAdded { get; set; }
    /// <summary>The file that was there before (its table fields and its bytes), saved under the mod's backups.</summary>
    public string? OriginalBackup { get; set; }
    /// <summary>SHA-256 of the file as the mod wrote it.</summary>
    public string? WrittenSha256 { get; set; }
    public bool Reverted { get; set; }
}

/// <summary>Record of one installed mod, used for the installed-mods lists and for uninstall.</summary>
public sealed class ModInstallRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public MxaModType ModType { get; set; }
    public string Game { get; set; } = "GtaV";
    /// <summary>Display name of the game it was installed into (e.g. "Grand Theft Auto V Legacy").</summary>
    public string? GameTitle { get; set; }
    public string GameFolder { get; set; } = "";
    public string? DlcName { get; set; }                   // addon: dlcpacks folder registered
    /// <summary>Add-on pack of several DLCs: every dlcpacks folder it registered.</summary>
    public List<string> DlcNames { get; set; } = new();

    /// <summary>Every DLC the mod registered in dlclist.xml.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<string> AllDlcs => DlcNames.Prepend(DlcName ?? "").Where(n => !string.IsNullOrWhiteSpace(n))
        .Distinct(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// dlcpacks folders this mod put in the game — read from what it wrote (a dlc.rpf under "dlcpacks\<name>\"),
    /// so a pack is taken out of dlclist.xml on removal even when the mod registered it in a way that wasn't recorded.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<string> PlacedDlcs => ArchiveEdits.Where(e => e.WasCreated && e.Nested.Count == 0).Select(e => e.Entry)
        .Concat(Files.Where(f => f.WasCreated).Select(f => f.Dest))
        .Select(p => PlacedDlc.Match(p.Replace('\\','/')))
        .Where(m => m.Success).Select(m => m.Groups[1].Value)
        .Distinct(StringComparer.OrdinalIgnoreCase);

    private static readonly System.Text.RegularExpressions.Regex PlacedDlc = new(@"(?:^|/)dlcpacks/([^/]+)/dlc\d*\.rpf$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public string? ProductId { get; set; }                 // FSLM product of a paid package (null otherwise)
    /// <summary>File name the mod was installed from (.oiv / .mxa / .rpf / .zip).</summary>
    public string? Source { get; set; }
    /// <summary>Full path of the file / folder it was installed from (to keep it when the mod is disabled).</summary>
    public string? SourcePath { get; set; }
    public string? Version { get; set; }
    public string? Author { get; set; }
    /// <summary>OIV: the package's own id (assembly.xml &lt;package id&gt;), when it has one.</summary>
    public string? PackageId { get; set; }
    /// <summary>OIV: SHA-256 of the package definition (assembly.xml / super.xml) — the same package file.</summary>
    public string? PackageHash { get; set; }
    /// <summary>The package's icon, saved with the mod's backups (shown in the installed lists).</summary>
    public string? IconFile { get; set; }
    /// <summary>A small note the user put on the mod (shown under its name).</summary>
    public string? Note { get; set; }
    /// <summary>A "Prepare for mods" step installed from the game page (Mod Runner, GameConfig, Menu…).</summary>
    public Prepare.PrepareStep? Setup { get; set; }
    public DateTime InstalledUtc { get; set; } = DateTime.UtcNow;
    public List<InstalledFile> Files { get; set; } = new();
    /// <summary>Files changed inside game archives (OIV &lt;archive&gt; operations), for uninstall.</summary>
    public List<ArchiveEdit> ArchiveEdits { get; set; } = new();
    /// <summary>
    /// Archives this install copied from the game into mods\ (normalized, e.g. "update/update.rpf").
    /// Files in them that the mod changed were the game's own, so no backup copies are kept: the
    /// original is read back from the game when needed, or the whole copy is deleted on uninstall.
    /// </summary>
    public List<string> CreatedArchives { get; set; } = new();
    /// <summary>Folders the mod created (game-relative); removed again on uninstall when empty.</summary>
    public List<string> CreatedDirs { get; set; } = new();
    /// <summary>Operations the installer skipped (shown to the user once after installing).</summary>
    public List<string> Warnings { get; set; } = new();

    // ---- prepare steps: what they were installed for (to tell when an update is due) ----

    /// <summary>Prepare step: the game build it was installed for.</summary>
    public int PreparedForBuild { get; set; }
    /// <summary>Prepare step: SHA-256 of the pack it was installed from.</summary>
    public string? PackHash { get; set; }
    /// <summary>GameConfig step: the config of the pack that was chosen ("Gta Config v34 for v 1.0.3407").</summary>
    public string? ConfigName { get; set; }
    /// <summary>Prepare step: when its pack was last checked for a newer version.</summary>
    public DateTime? LastUpdateCheckUtc { get; set; }
    /// <summary>Prepare step: what the server said about the pack it was installed from (size, ETag, date) — a different answer later means the pack changed.</summary>
    public string? PackStamp { get; set; }
    /// <summary>Prepare step: the game version (e.g. the Cyberpunk 2077 patch) it was installed for, when the pack has a folder per version.</summary>
    public string? PreparedForVersion { get; set; }

    /// <summary>Main type label (see <see cref="ModKinds"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string KindLabel => Kinds[0];

    /// <summary>
    /// Every kind the mod is filed under, main one first. An OpenIV package that brings an add-on (a dlcpacks
    /// folder, registered in dlclist.xml) is also an "Add-on".
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> Kinds
    {
        get
        {
            if (Setup is { } step) return new[] { ModKinds.OfStep(step) };
            var kinds = new List<string> { MainKind };
            if (kinds[0] != ModKinds.AddOn && (AllDlcs.Any() || PlacedDlcs.Any())) kinds.Add(ModKinds.AddOn);
            return kinds;
        }
    }

    private string MainKind => ProductId != null || Source?.EndsWith(".mxa", StringComparison.OrdinalIgnoreCase) == true ? ModKinds.Modexa
        : ModType switch
        {
            MxaModType.Oiv => ModKinds.OivSetup,
            MxaModType.Addon => ModKinds.AddOn,
            // Loose files: named after what they are.
            _ when ArchiveEdits.Count > 0 || Files.Any(f => f.ImgEdits is { Count: > 0 }) => ModKinds.Manual,
            _ when Game == "Cp2077" && LooseKind() is { } cp => cp,
            _ when Game == "Rdr2" && Files.Any(f => f.Dest.StartsWith("lml\\", StringComparison.OrdinalIgnoreCase)) => ModKinds.Lml,
            _ when Files.Any(f => f.Dest.StartsWith("scripts\\", StringComparison.OrdinalIgnoreCase)) => ModKinds.Script,
            _ when Files.Any(f => f.Dest.EndsWith(".asi", StringComparison.OrdinalIgnoreCase)) => ModKinds.Asi,
            _ when Files.Any(f => f.Dest.StartsWith("plugins\\", StringComparison.OrdinalIgnoreCase)) => ModKinds.Plugin,
            _ => ModKinds.Files
        };

    /// <summary>Cyberpunk 2077 mods are told apart by where their files go.</summary>
    private string? LooseKind()
    {
        bool Under(string prefix) => Files.Any(f => f.Dest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        if (Under("bin\\x64\\plugins\\cyber_engine_tweaks")) return ModKinds.Cet;
        if (Under("red4ext\\plugins")) return ModKinds.Red4ext;
        if (Under("r6\\scripts")) return ModKinds.Script;
        if (Under("r6\\tweaks")) return ModKinds.TweakXl;
        if (Under("archive\\pc\\mod")) return ModKinds.Archive;
        if (Under("mods\\")) return ModKinds.RedMod;
        return null;
    }

    /// <summary>A purchased (licensed) mod.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsPremium => ProductId != null;
    /// <summary>All archives the mod touched (edited or copied).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<string> Archives => ArchiveEdits.Select(e => e.Archive).Concat(CreatedArchives)
        .Select(Rpf.ModsArchives.Normalize).Distinct(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Persistent list of installed mods (JSON in the user data folder).</summary>
public static class InstalledModsStore
{
    private static readonly object Gate = new();
    private static string StorePath => AppPaths.InstalledModsFile;

    public static List<ModInstallRecord> All()
    {
        lock (Gate) return Load();
    }

    /// <summary>Mods installed into one game folder, oldest first.</summary>
    public static List<ModInstallRecord> ForFolder(string gameFolder)
        => All().Where(r => SameFolder(r.GameFolder, gameFolder)).OrderBy(r => r.InstalledUtc).ToList();

    public static ModInstallRecord? Get(string id) => All().FirstOrDefault(r => r.Id == id);

    public static void Add(ModInstallRecord record)
    {
        lock (Gate)
        {
            var list = Load();
            list.RemoveAll(r => r.Id == record.Id);
            list.Add(record);
            Save(list);
        }
    }

    /// <summary>Replaces stored records with these versions (same Id).</summary>
    public static void Update(IEnumerable<ModInstallRecord> records)
    {
        lock (Gate)
        {
            var list = Load();
            foreach (var r in records)
            {
                int i = list.FindIndex(x => x.Id == r.Id);
                if (i >= 0) list[i] = r;
            }
            Save(list);
        }
    }

    public static void Remove(string id)
    {
        lock (Gate)
        {
            var list = Load();
            list.RemoveAll(r => r.Id == id);
            Save(list);
        }
    }

    public static bool SameFolder(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try
        {
            return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);
        }
        catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }

    private static List<ModInstallRecord> Load()
    {
        try
        {
            if (File.Exists(StorePath))
                return JsonSerializer.Deserialize<List<ModInstallRecord>>(File.ReadAllText(StorePath)) ?? new();
        }
        catch { }
        return new();
    }

    private static void Save(List<ModInstallRecord> list)
    {
        try
        {
            AppPaths.WriteAllTextAtomic(StorePath,
                JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }),
                System.Text.Encoding.UTF8);
        }
        catch { }
    }
}

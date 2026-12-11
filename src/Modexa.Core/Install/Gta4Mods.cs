using System.IO;
using Modexa.Core.Engine;
using Modexa.Core.Format;
using Modexa.Core.Games;
using Modexa.Core.I18n;

namespace Modexa.Core.Install;

/// <summary>
/// GTA IV mods (Complete Edition 1.2.0.59 only), read by their structure and by how their files belong together —
/// never by the mod's name and never by a file's extension alone.
///
/// The game reads extra files only through FusionFix: its <c>plugins</c> folder loads ASI plugins and its <c>update</c> folder
/// loads loose game files and extra IMG archives. So where a mod goes depends on whether FusionFix is installed:
///
///  * <b>A mod that is already a picture of the game folder</b> — it has a <c>plugins</c>, <c>update</c>, <c>scripts</c> or
///    <c>modloader</c> folder, or a loader of its own (d3d9.dll, dinput8.dll, ScriptHook.dll…): everything goes to the same
///    place in the game folder, ASI files included. This is what FusionFix and Script Hook .NET are.
///  * <b>A mod with an ASI plugin</b>: the plugin, its .ini / .cfg / .dat files and its side folders stay together —
///    in <c>plugins</c> when FusionFix is installed, else in the game folder.
///  * <b>Game data</b> (<c>pc</c>, <c>common</c>, <c>TLAD</c>, <c>TBoGT</c> folders): into <c>update</c> when FusionFix is
///    installed (the game's own files stay untouched), else over the game's files (the originals are kept).
///  * <b>An .img archive</b> and the <c>IV</c> folder: into <c>update\&lt;mod&gt;</c>; they need FusionFix.
///  * <b>Files for a game archive</b>: a folder named like the archive (<c>pc\models\cdimages\vehicles.img\adder.wft</c>) says which
///    archive its files go into; they are put INTO that archive, on a copy under <c>update\</c> (see <see cref="ImgInstaller"/>).
///    Textures, models and the like with no such folder wait for the user to name the archive.
///  * Wrapper folders are looked through; a pack of several mods (one folder each) is read mod by mod.
///  * In a folder whose place is decided, every file goes — whatever its format. Readmes, pictures, programs and a mod's own
///    uninstaller are only left out when they lie loose at the top of a mod, where nothing says they belong to it.
///
/// Anything whose place isn't certain is shown on its own row: the user ticks it and says where it goes, or leaves it unticked —
/// the rest of the mod installs without it. Nothing is installed by guessing.
/// </summary>
public static class Gta4Mods
{
    public const string GameKey = "GtaIV";

    /// <summary>Folders a mod may bring that the game folder has too: the mod is a picture of the game folder.</summary>
    private static readonly string[] LoaderFolders = { "plugins", "update", "scripts", "modloader" };

    /// <summary>Folders that mirror the game's own: loose game files in the same places.</summary>
    private static readonly string[] DataFolders = { "pc", "common", "tlad", "tbogt", "iv" };

    /// <summary>DLLs that only ever live next to the game exe (ASI loaders, hooks, graphics wrappers).</summary>
    private static readonly string[] LoaderDlls =
    {
        "d3d9.dll", "d3d8.dll", "d3d11.dll", "dxgi.dll", "dinput8.dll", "dinput.dll", "xlive.dll", "vulkan.dll", "dsound.dll",
        "winmm.dll", "version.dll", "scripthook.dll", "vorbisfile.dll", "xinput1_3.dll", "xinput9_1_0.dll"
    };

    /// <summary>Kinds of files that only live inside the game's archives (drawables, textures, fragments, bounds, animations…).</summary>
    private static readonly string[] ArchiveFileExtensions =
    {
        ".wtd", ".wdr", ".wdd", ".wft", ".wbn", ".wbd", ".wad", ".wpl", ".wnv", ".sco"
    };

    /// <summary>Where a user may put files Modexa can't place: (label key, game-relative folder).</summary>
    public static readonly (string Key, string Folder)[] PlaceChoices =
    {
        ("Raw_Place_Game", ""), ("Raw_Place_Plugins", "plugins"), ("Raw_Place_Update", "update"), ("Raw_Place_Scripts", "scripts")
    };

    /// <summary>The folder to read (an archive is unpacked into <paramref name="workDir"/>).</summary>
    public static string Unpack(string path, string workDir, IProgress<int>? progress = null,
        Func<string, string?>? askPassword = null, CancellationToken ct = default)
        => GameMods.Unpack(path, workDir, d => Plan(d, "x", true).Items.Any(i => !i.NeedsPlace), progress, askPassword, ct);

    /// <summary>A path a mod may never write: the game's own programs (the ones straight in the game folder).</summary>
    public static bool IsProtected(string dest) => GameMods.IsGameProgram(dest);

    private static string NameOf(string dir) => Path.GetFileName(dir.TrimEnd('\\'));

    private static bool In(string name, string[] set) => set.Contains(name.ToLowerInvariant());

    private static bool IsArchiveFolder(string dir) => NameOf(dir).EndsWith(".img", StringComparison.OrdinalIgnoreCase);

    private static bool IsArchiveFile(string file) => ArchiveFileExtensions.Contains(Path.GetExtension(file).ToLowerInvariant());

    /// <summary>A folder with something in it that belongs to a mod (not only readmes and pictures).</summary>
    private static bool HasContent(string dir, bool placed)
        => (placed ? GameMods.AllFilesUnder(dir) : GameMods.FilesUnder(dir)).Any(f => !GameMods.IsDocument(f));

    // ---- reading -------------------------------------------------------------------------------------

    /// <summary>What a user gave, as a plan (see the type's summary).</summary>
    /// <param name="dir">The folder to read (see <see cref="Unpack"/>).</param>
    /// <param name="title">Name for a mod that sits at the very top (the file's or folder's name).</param>
    /// <param name="fusionFix">FusionFix is installed: ASI plugins and game files go where it reads them.</param>
    public static GameModPlan Plan(string dir, string title, bool fusionFix)
    {
        string root = Path.GetFullPath(dir).TrimEnd('\\');
        var anchors = new List<string>();
        FindRoots(root, anchors);

        var plan = new GameModPlan();
        foreach (var a in anchors)
        {
            // One mod in what was given: it is named after what was given.
            string name = anchors.Count == 1 ? title : NameOf(a);
            plan.Items.AddRange(Build(root, a, name, fusionFix));
        }

        // Nothing here is a mod Modexa recognises, but there are files: each part waits for the user to say where it goes.
        if (plan.Items.Count == 0)
        {
            string baseDir = GameMods.Unwrap(root);
            var groups = new List<(string Label, List<string> Files)>();
            var loose = Directory.GetFiles(baseDir).Where(f => !GameMods.IsNeverInstalled(f) && !GameMods.IsDocument(f)).ToList();
            if (loose.Count > 0) groups.Add((Loc.Instance["Mods_OtherFiles"], loose));
            foreach (var d in Directory.GetDirectories(baseDir).Where(d => !NameOf(d).Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)))
            {
                var inside = GameMods.AllFilesUnder(d).Where(f => !GameMods.IsDocument(f)).ToList();
                if (inside.Count > 0) groups.Add((NameOf(d), inside));
            }
            foreach (var g in groups)
                plan.Items.Add(WaitingItem(title, groups.Count == 1 ? null : g.Label, baseDir, null, g.Files, g.Label));
        }
        plan.Kind = plan.Items.Count > 0 ? GameModPlanKind.Ready : GameModPlanKind.NoMods;
        return plan;
    }

    /// <summary>A part of a mod whose place the user gives (a folder of the game, or an archive for files that live inside one).</summary>
    private static GameModItem WaitingItem(string name, string? part, string baseDir, string? location, List<string> files, string label)
    {
        bool img = files.Count > 0 && files.All(IsArchiveFile);
        return new GameModItem
        {
            Title = part == null ? name : name + " — " + part,
            Location = location,
            BaseDir = baseDir,
            NeedsPlace = true,
            ImgBound = img,
            Files = files.Select(f => (f, Path.GetRelativePath(baseDir, f))).ToList(),
            Detail = img ? Loc.Instance["Mods_ImgDetail"] : Loc.Instance.Format("Mods_ManualDetailWhich", Short(files))
        };
    }

    private static bool Qualifies(List<string> files, List<string> dirs)
        => dirs.Any(d => In(NameOf(d), LoaderFolders) || In(NameOf(d), DataFolders) || IsArchiveFolder(d))
           || files.Any(f => f.EndsWith(".asi", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".img", StringComparison.OrdinalIgnoreCase)
                             || LoaderDlls.Contains(Path.GetFileName(f).ToLowerInvariant()));

    private static (List<string> Files, List<string> Dirs) Children(string dir) => (
        Directory.GetFiles(dir).Where(f => !GameMods.IsNeverInstalled(f) && !GameMods.IsDocument(f)).ToList(),
        Directory.GetDirectories(dir).Where(d => !NameOf(d).Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)).ToList());

    /// <summary>The folders that are a mod: the outermost ones whose own files and folders say so.</summary>
    private static void FindRoots(string root, List<string> into)
    {
        var (files, dirs) = Children(root);
        if (Qualifies(files, dirs)) { into.Add(root); return; }
        foreach (var d in dirs) FindRoots(d, into);
    }

    private static List<GameModItem> Build(string root, string dir, string name, bool fusion)
    {
        var (files, dirs) = Children(dir);
        bool hasAsi = files.Any(f => f.EndsWith(".asi", StringComparison.OrdinalIgnoreCase));
        bool hasLoader = files.Any(f => LoaderDlls.Contains(Path.GetFileName(f).ToLowerInvariant()));
        bool picture = hasLoader || dirs.Any(d => In(NameOf(d), LoaderFolders));
        // ASI plugins and their files: in plugins when FusionFix reads it, else next to the game exe.
        string asiBase = fusion ? "plugins\\" : "";
        // The mod's own loader (it is FusionFix, or Script Hook .NET…) keeps its plugins folder; otherwise a "plugins" folder
        // only helps when FusionFix is there to read it.
        bool keepPlugins = fusion || hasLoader;
        string modFolder = GameMods.SafeName(name);

        var placed = new List<(string Source, string Dest)>();
        // Files that go INTO a game archive: archive (game-relative, as the game names it) → each file and its name inside it.
        var archives = new Dictionary<string, List<(string Source, string Entry)>>(StringComparer.OrdinalIgnoreCase);
        // Parts whose place isn't certain: what they are called and their files.
        var waiting = new List<(string Label, List<string> Files)>();
        var unclearLoose = new List<string>();
        bool needsFusion = false;

        // A folder whose place its structure decides: every file in it goes, whatever its format. A folder named like an archive
        // inside it ("...\vehicles.img\adder.wft") holds the files of that archive.
        void Folder(string d, string destPrefix, string archivePrefix)
        {
            foreach (var f in GameMods.AllFilesUnder(d))
            {
                string inner = Path.GetRelativePath(d, f);
                var segs = inner.Split('\\');
                int k = Array.FindIndex(segs, 0, segs.Length - 1, s => s.EndsWith(".img", StringComparison.OrdinalIgnoreCase));
                if (k >= 0 && !GameMods.IsDocument(f))
                {
                    string archive = archivePrefix + string.Join('\\', segs[..(k + 1)]);
                    if (!archives.TryGetValue(archive, out var list)) archives[archive] = list = new();
                    list.Add((f, segs[^1]));
                }
                else placed.Add((f, destPrefix + inner));
            }
        }

        foreach (var f in files)
        {
            string file = Path.GetFileName(f);
            string ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext == ".img")
            {
                if (!fusion) needsFusion = true;
                placed.Add((f, $"update\\{modFolder}\\{file}"));
            }
            else if (picture || LoaderDlls.Contains(file.ToLowerInvariant()))
                placed.Add((f, file)); // a loader, or a file of a mod that is a picture of the game folder: where it is
            else if (hasAsi)
                placed.Add((f, asiBase + file)); // the plugin and its settings stay together
            else
                unclearLoose.Add(f);
        }

        foreach (var d in dirs)
        {
            string dn = NameOf(d);
            if (In(dn, LoaderFolders))
            {
                if (!HasContent(d, placed: true)) continue;
                if (dn.Equals("plugins", StringComparison.OrdinalIgnoreCase) && !keepPlugins) Folder(d, "", ""); // nothing reads plugins: its files go next to the exe
                else Folder(d, dn.ToLowerInvariant() + "\\", dn.ToLowerInvariant() + "\\");
            }
            else if (In(dn, DataFolders))
            {
                if (!HasContent(d, placed: true)) continue;
                if (dn.Equals("iv", StringComparison.OrdinalIgnoreCase) && !fusion) needsFusion = true;
                Folder(d, (fusion ? "update\\" : "") + dn + "\\", dn + "\\");
            }
            else if (IsArchiveFolder(d))
            {
                // A folder named like an archive, with no path in front of it: which archive is meant (which one of the game's
                // folders it is in) is not known — the user says.
                var inside = GameMods.AllFilesUnder(d).Where(f => !GameMods.IsDocument(f)).ToList();
                if (inside.Count > 0) waiting.Add((dn, inside));
            }
            else if (picture || hasAsi)
            {
                if (HasContent(d, placed: true)) Folder(d, (picture ? "" : asiBase) + dn + "\\", ""); // a side folder goes with the mod
            }
            else if (HasContent(d, placed: false))
            {
                var inside = GameMods.AllFilesUnder(d).Where(f => !GameMods.IsDocument(f)).ToList();
                if (inside.Count > 0) waiting.Add((dn, inside));
            }
        }
        if (unclearLoose.Count > 0) waiting.Insert(0, (Loc.Instance["Mods_OtherFiles"], unclearLoose));

        string? where = dir.Equals(root, StringComparison.OrdinalIgnoreCase) ? null : Path.GetRelativePath(root, dir);
        var items = new List<GameModItem>();
        bool alone = placed.Count == 0 && archives.Count == 0 && waiting.Count == 1;

        if (placed.Count > 0)
        {
            bool prot = placed.Any(p => IsProtected(p.Dest));
            bool refused = needsFusion || prot;
            items.Add(new GameModItem
            {
                Title = name,
                Location = where,
                BaseDir = dir,
                Files = placed,
                Badge = placed.Any(p => p.Dest.EndsWith(".asi", StringComparison.OrdinalIgnoreCase)) ? "ASI"
                    : placed.Any(p => p.Dest.StartsWith("update\\", StringComparison.OrdinalIgnoreCase)) ? "Update" : null,
                Refused = refused,
                CanPlace = !refused,
                Detail = prot ? Loc.Instance["Mods_Refused_Protected"] : needsFusion ? Loc.Instance["Mods_NeedsFusionFix"] : null
            });
        }

        foreach (var (archive, entries) in archives.OrderBy(a => a.Key, StringComparer.OrdinalIgnoreCase))
        {
            items.Add(new GameModItem
            {
                Title = (placed.Count == 0 && archives.Count == 1 && waiting.Count == 0 ? name : name + " — " + Path.GetFileName(archive)),
                Location = where,
                BaseDir = dir,
                Archive = archive,
                Files = entries.Select(e => (e.Source, e.Entry)).ToList(),
                Badge = "IMG",
                Refused = !fusion,
                CanPlace = fusion,
                Detail = fusion ? Loc.Instance.Format("Mods_ImgInto", archive) : Loc.Instance["Mods_NeedsFusionFix"]
            });
        }

        foreach (var (label, list) in waiting)
            items.Add(WaitingItem(name, alone ? null : label, dir, where, list, label));
        return items;
    }

    private static string Short(IReadOnlyList<string> items)
        => string.Join(", ", items.Take(5).Select(Path.GetFileName)) + (items.Count > 5 ? $" (+{items.Count - 5})" : "");

    // ---- installing ----------------------------------------------------------------------------------

    /// <summary>Installs an item as planned: its files copied to their places, or put into the archive it names.</summary>
    public static ModInstallRecord Install(GameModItem item, string gameFolder, IProgress<OivProgress>? progress = null)
    {
        if (item.Archive == null) return GameMods.Install(item, gameFolder, GameKey, IsProtected, progress);
        if (item.Refused || item.NeedsPlace)
            throw new ModInstallException(ModInstallException.Unsupported, item.Detail ?? "Nothing to install.");
        return IntoArchive(item, item.Archive, gameFolder, progress);
    }

    /// <summary>
    /// Installs an item at the place the user gave: a folder of the game (the mod's own structure kept below it), or an archive
    /// (a place that ends in .img) whose copy under <c>update\</c> gets the files.
    /// </summary>
    public static ModInstallRecord InstallAt(GameModItem item, string place, string gameFolder, IProgress<OivProgress>? progress = null)
    {
        if (ImgInstaller.IsArchivePlace(place))
            return IntoArchive(item, GameMods.NormalizePlace(place, gameFolder), gameFolder, progress);
        return GameMods.InstallAt(item, place, gameFolder, GameKey, IsProtected, progress);
    }

    private static ModInstallRecord IntoArchive(GameModItem item, string archive, string gameFolder, IProgress<OivProgress>? progress)
    {
        // The game reads an archive of the update folder only through FusionFix.
        if (!Gta4.HasFusionFix(gameFolder))
            throw new ModInstallException(ModInstallException.Unsupported, Loc.Instance["Mods_NeedsFusionFix"]);
        var record = new ModInstallRecord
        {
            Name = item.Title,
            ModType = MxaModType.Loose,
            Game = GameKey,
            GameFolder = gameFolder,
            Source = item.SourceName,
            SourcePath = item.SourcePath,
            Version = item.Version
        };
        // An archive is flat: each file is stored by its own name (an item that already names its files keeps those names).
        var files = item.Files.Where(f => !GameMods.IsDocument(f.Source) && !GameMods.IsJunk(f.Source))
            .Select(f => (f.Source, Entry: item.Archive != null ? f.Dest : Path.GetFileName(f.Source))).ToList();
        try { ImgInstaller.Apply(record, archive, files, progress); }
        catch
        {
            LooseFileInstaller.Uninstall(record); // never leave a half-installed mod behind
            throw;
        }
        return record;
    }
}

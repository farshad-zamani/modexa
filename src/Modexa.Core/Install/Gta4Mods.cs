using System.IO;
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
///  * Wrapper folders are looked through; a pack of several mods (one folder each) is read mod by mod.
///  * Readmes, pictures, programs and a mod's own uninstaller are never installed.
///
/// Anything whose place isn't certain is shown and the user says where it goes — nothing is installed by guessing.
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

    /// <summary>Where a user may put files Modexa can't place: (label key, game-relative folder).</summary>
    public static readonly (string Key, string Folder)[] PlaceChoices =
    {
        ("Raw_Place_Game", ""), ("Raw_Place_Plugins", "plugins"), ("Raw_Place_Update", "update"), ("Raw_Place_Scripts", "scripts")
    };

    /// <summary>The folder to read (an archive is unpacked into <paramref name="workDir"/>).</summary>
    public static string Unpack(string path, string workDir, IProgress<int>? progress = null,
        Func<string, string?>? askPassword = null, CancellationToken ct = default)
        => GameMods.Unpack(path, workDir, d => Plan(d, "x", true).Items.Any(i => !i.NeedsPlace), progress, askPassword, ct);

    /// <summary>A path a mod may never write: the game's own programs.</summary>
    public static bool IsProtected(string dest)
    {
        string d = dest.Replace('/', '\\').TrimStart('\\');
        return Path.GetExtension(d).Equals(".exe", StringComparison.OrdinalIgnoreCase);
    }

    private static string NameOf(string dir) => Path.GetFileName(dir.TrimEnd('\\'));

    private static bool In(string name, string[] set) => set.Contains(name.ToLowerInvariant());

    private static bool HasContent(string dir) => GameMods.FilesUnder(dir).Any(f => !GameMods.IsDocument(f));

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
            plan.Items.Add(Build(root, a, name, fusionFix));
        }

        // Nothing here is a mod Modexa recognises, but there are files: the user may say where they go.
        if (plan.Items.Count == 0)
        {
            string baseDir = GameMods.Unwrap(root);
            var left = GameMods.FilesUnder(baseDir).Where(f => !GameMods.IsDocument(f)).ToList();
            if (left.Count > 0)
                plan.Items.Add(new GameModItem
                {
                    Title = title, BaseDir = baseDir, NeedsPlace = true, Detail = Loc.Instance["Mods_ManualDetail"],
                    Files = left.Select(f => (f, Path.GetRelativePath(baseDir, f))).ToList()
                });
        }
        plan.Kind = plan.Items.Count > 0 ? GameModPlanKind.Ready : GameModPlanKind.NoMods;
        return plan;
    }

    private static bool Qualifies(List<string> files, List<string> dirs)
        => dirs.Any(d => In(NameOf(d), LoaderFolders) || In(NameOf(d), DataFolders))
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

    private static GameModItem Build(string root, string dir, string name, bool fusion)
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
        var unclear = new List<string>();
        bool needsFusion = false;

        void Folder(string d, string destPrefix)
        {
            foreach (var f in GameMods.FilesUnder(d))
                placed.Add((f, destPrefix + Path.GetRelativePath(d, f)));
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
                unclear.Add(Path.GetRelativePath(root, f));
        }

        foreach (var d in dirs.Where(HasContent))
        {
            string dn = NameOf(d);
            if (In(dn, LoaderFolders))
            {
                if (dn.Equals("plugins", StringComparison.OrdinalIgnoreCase) && !keepPlugins) Folder(d, ""); // nothing reads plugins: its files go next to the exe
                else Folder(d, dn.ToLowerInvariant() + "\\");
            }
            else if (In(dn, DataFolders))
            {
                if (dn.Equals("iv", StringComparison.OrdinalIgnoreCase) && !fusion) needsFusion = true;
                Folder(d, (fusion ? "update\\" : "") + dn + "\\");
            }
            else if (picture || hasAsi)
                Folder(d, (picture ? "" : asiBase) + dn + "\\"); // a side folder goes with the mod
            else
                unclear.AddRange(GameMods.FilesUnder(d).Select(x => Path.GetRelativePath(root, x)));
        }

        string? where = dir.Equals(root, StringComparison.OrdinalIgnoreCase) ? null : Path.GetRelativePath(root, dir);
        if (unclear.Count > 0)
        {
            // Part of it is clear, part is not: installing only half of a mod would break it.
            var all = GameMods.FilesUnder(dir).Where(f => !GameMods.IsDocument(f) || Path.GetDirectoryName(f)!.Length > dir.Length)
                .Select(f => (f, Path.GetRelativePath(dir, f))).ToList();
            return new GameModItem
            {
                Title = name, Location = where, BaseDir = dir, NeedsPlace = true, Files = all,
                Detail = Loc.Instance.Format("Mods_ManualDetailWhich", Short(unclear))
            };
        }

        bool prot = placed.Any(p => IsProtected(p.Dest));
        return new GameModItem
        {
            Title = name,
            Location = where,
            BaseDir = dir,
            Files = placed,
            Badge = placed.Any(p => p.Dest.EndsWith(".asi", StringComparison.OrdinalIgnoreCase)) ? "ASI"
                : placed.Any(p => p.Dest.StartsWith("update\\", StringComparison.OrdinalIgnoreCase)) ? "Update" : null,
            Refused = needsFusion || prot,
            Detail = prot ? Loc.Instance["Mods_Refused_Protected"] : needsFusion ? Loc.Instance["Mods_NeedsFusionFix"] : null
        };
    }

    private static string Short(IReadOnlyList<string> items)
        => string.Join(", ", items.Take(5).Select(Path.GetFileName)) + (items.Count > 5 ? $" (+{items.Count - 5})" : "");
}

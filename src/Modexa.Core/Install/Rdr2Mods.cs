using System.IO;
using Modexa.Core.I18n;
using Modexa.Core.Prepare;

namespace Modexa.Core.Install;

/// <summary>
/// Red Dead Redemption 2 mods (free, every edition), read by their structure — never by the mod's name.
///
///  * A <b>mod folder</b> of Lenny's Mod Loader holds an <c>install.xml</c>: the whole folder goes into the game's
///    <c>lml</c> folder ("red_dead_offline\install.xml" → "lml\red_dead_offline\").
///  * A mod's own <c>lml</c> folder goes into the game's <c>lml</c> folder as it is.
///  * What sits next to them — an ASI plugin with its .ini / .dat / .xml files, or a data folder such as
///    "ImmersiveSeasons\" — goes into the game folder, each at the same place relative to the mod.
///  * A mod made only of an ASI plugin and its files goes into the game folder.
///  * Wrapper folders ("Mod v1.2\…") are looked through; a pack of several mods (one folder each) is read mod by mod.
///  * Readmes, pictures, programs and a mod's own uninstaller are never installed.
///
/// Files whose place Modexa can't tell are shown, and the user says where they go.
/// </summary>
public static class Rdr2Mods
{
    public const string GameKey = "Rdr2";

    /// <summary>Lenny's Mod Loader's folder in the game folder.</summary>
    public const string Lml = "lml";

    private static readonly string[] LoaderDlls =
    {
        "dinput8.dll", "version.dll", "dsound.dll", "winmm.dll", "xinput1_3.dll", "xinput1_4.dll", "xinput9_1_0.dll",
        "d3d12.dll", "dxgi.dll", "scripthookrdr2.dll", "scripthookrdr2dotnet.dll"
    };

    /// <summary>Where a user may put files Modexa can't place: (label key, game-relative folder).</summary>
    public static readonly (string Key, string Folder)[] PlaceChoices = { ("Raw_Place_Game", ""), ("Raw_Place_Lml", Lml) };

    /// <summary>The folder to read (an archive is unpacked into <paramref name="workDir"/>).</summary>
    public static string Unpack(string path, string workDir, IProgress<int>? progress = null,
        Func<string, string?>? askPassword = null, CancellationToken ct = default)
        => GameMods.Unpack(path, workDir, d => Plan(d, "x").Items.Any(i => !i.NeedsPlace && !i.Refused), progress, askPassword, ct);

    /// <summary>A path a mod may never write: the game's own programs and archives.</summary>
    public static bool IsProtected(string dest)
    {
        string d = dest.Replace('/', '\\').TrimStart('\\');
        string ext = Path.GetExtension(d).ToLowerInvariant();
        // The game's programs sit in its folder; a program inside a mod's own folder (lml\Mod\tool.exe) is the mod's.
        return ext == ".rpf" || GameMods.IsGameProgram(d) || d.StartsWith(@"x64\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The game has Lenny's Mod Loader: installed by Modexa (the Mod Runner), or its files are in the game folder (put there by hand).
    /// Mods are copied into it only then — before that nothing would load them.
    /// </summary>
    public static bool IsReady(string gameFolder)
    {
        try
        {
            if (InstalledModsStore.ForFolder(gameFolder).Any(r => r.Setup == PrepareStep.ModRunner)) return true;
            return new[] { "lml.ini", "vfs.asi", "ModManager.Core.dll" }.Any(n => File.Exists(Path.Combine(gameFolder, n)));
        }
        catch { return false; }
    }

    // ---- reading -------------------------------------------------------------------------------------

    private sealed record Spec(string Name, string? Location, string BaseDir, List<(string Source, string Dest)> Files);

    /// <summary>What a user gave, as a plan (see the type's summary).</summary>
    /// <param name="dir">The folder to read (see <see cref="Unpack"/>).</param>
    /// <param name="title">Name for a mod that sits at the very top (the file's or folder's name).</param>
    public static GameModPlan Plan(string dir, string title)
    {
        string root = Path.GetFullPath(dir).TrimEnd('\\');
        var specs = new List<Spec>();
        Scan(root, root, title, specs);

        var plan = new GameModPlan();
        foreach (var s in specs.Where(s => s.Files.Count > 0))
        {
            // One mod in what was given: it is named after what was given.
            string name = specs.Count == 1 ? title : s.Name;
            bool prot = s.Files.Any(f => IsProtected(f.Dest));
            plan.Items.Add(new GameModItem
            {
                Title = name,
                Location = s.Location,
                BaseDir = s.BaseDir,
                Files = s.Files,
                Badge = s.Files.Any(f => f.Dest.StartsWith(Lml + "\\", StringComparison.OrdinalIgnoreCase)) ? "LML"
                    : s.Files.Any(f => f.Dest.EndsWith(".asi", StringComparison.OrdinalIgnoreCase)) ? "ASI" : null,
                Refused = prot,
                Detail = prot ? Loc.Instance["Mods_Refused_Protected"] : null
            });
        }

        // Nothing here is a mod Modexa recognises, but there are files: the user may say where they go.
        if (plan.Items.Count == 0)
        {
            string baseDir = GameMods.Unwrap(root);
            var left = GameMods.FilesUnder(baseDir).Where(f => !GameMods.IsDocument(f) || Path.GetDirectoryName(f)!.Length > baseDir.Length).ToList();
            if (left.Any(f => !GameMods.IsDocument(f)))
                plan.Items.Add(new GameModItem
                {
                    Title = title,
                    BaseDir = baseDir,
                    NeedsPlace = true,
                    Files = left.Where(f => !GameMods.IsDocument(f)).Select(f => (f, Path.GetRelativePath(baseDir, f))).ToList(),
                    Detail = Loc.Instance["Mods_ManualDetail"]
                });
        }
        plan.Kind = plan.Items.Count > 0 ? GameModPlanKind.Ready : GameModPlanKind.NoMods;
        return plan;
    }

    private static string NameOf(string dir) => Path.GetFileName(dir.TrimEnd('\\'));

    private static bool Is(string dir, string name) => NameOf(dir).Equals(name, StringComparison.OrdinalIgnoreCase);

    private static bool HasInstallXml(string dir)
        => Directory.EnumerateFiles(dir).Any(f => Path.GetFileName(f).Equals("install.xml", StringComparison.OrdinalIgnoreCase));

    private static bool IsPlugin(string file)
    {
        string name = Path.GetFileName(file).ToLowerInvariant();
        return name.EndsWith(".asi") || LoaderDlls.Contains(name);
    }

    /// <summary>A folder with something in it that belongs to a mod (not only readmes and pictures).</summary>
    private static bool HasContent(string dir)
        => GameMods.FilesUnder(dir).Any(f => !GameMods.IsDocument(f));

    private static void AddAll(List<(string Source, string Dest)> into, string srcDir, string destPrefix)
    {
        // A folder whose place its structure decides goes in whole: every file in it, whatever its format.
        foreach (var f in GameMods.AllFilesUnder(srcDir))
        {
            string rel = Path.GetRelativePath(srcDir, f);
            into.Add((f, destPrefix.Length == 0 ? rel : destPrefix + "\\" + rel));
        }
    }

    private static void Scan(string root, string dir, string title, List<Spec> specs)
    {
        bool top = dir.Equals(root, StringComparison.OrdinalIgnoreCase);
        string name = top ? title : NameOf(dir);
        string? where = top ? null : Path.GetRelativePath(root, dir);
        var files = Directory.GetFiles(dir).Where(f => !GameMods.IsNeverInstalled(f)).ToList();
        var dirs = Directory.GetDirectories(dir).Where(d => !NameOf(d).Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)).ToList();

        // The folder is itself a mod folder of the loader: all of it goes into lml\<its name>.
        if (HasInstallXml(dir))
        {
            var all = new List<(string, string)>();
            AddAll(all, dir, Lml + "\\" + GameMods.SafeName(name));
            specs.Add(new Spec(name, where, dir, all));
            return;
        }

        var lml = dirs.FirstOrDefault(d => Is(d, Lml));
        var modDirs = dirs.Where(d => d != lml && HasInstallXml(d)).ToList();
        var companions = files.Where(f => !GameMods.IsDocument(f)).ToList();
        var others = dirs.Where(d => d != lml && !modDirs.Contains(d) && HasContent(d)).ToList();

        if (lml != null || modDirs.Count > 0 || companions.Any(IsPlugin))
        {
            // What sits next to the mod folders (plugins, their settings, data folders) goes into the game folder.
            List<(string, string)> Next()
            {
                var l = new List<(string, string)>();
                foreach (var f in companions) l.Add((f, Path.GetFileName(f)));
                foreach (var d in others) AddAll(l, d, NameOf(d));
                return l;
            }

            if (lml != null || modDirs.Count <= 1)
            {
                // One mod: its lml folder / mod folder, and everything that goes with it.
                var all = new List<(string, string)>();
                if (lml != null) AddAll(all, lml, Lml);
                foreach (var m in modDirs) AddAll(all, m, Lml + "\\" + NameOf(m));
                all.AddRange(Next());
                specs.Add(new Spec(name, where, dir, all));
                return;
            }

            // Several mod folders: each is its own mod (they may be alternatives); what is next to them is listed on its own.
            foreach (var m in modDirs)
            {
                var one = new List<(string, string)>();
                AddAll(one, m, Lml + "\\" + NameOf(m));
                specs.Add(new Spec(NameOf(m), Path.GetRelativePath(root, m), dir, one));
            }
            var next = Next();
            if (next.Count > 0) specs.Add(new Spec(name, where, dir, next));
            return;
        }

        // A wrapper or a pack: look into each folder.
        foreach (var d in dirs) Scan(root, d, title, specs);
    }
}

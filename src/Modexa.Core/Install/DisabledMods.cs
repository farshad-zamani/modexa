using System.IO;
using System.Runtime.InteropServices;
using Modexa.Core.Format;

namespace Modexa.Core.Install;

/// <summary>
/// A mod the user turned off. Disabling is a normal, exact uninstall (the game is back to how it was
/// without the mod) plus a reference to the mod file, so enabling simply installs it again — the
/// same tested paths as any install and uninstall, nothing half-hidden inside the game folder.
/// </summary>
public sealed class DisabledMod
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public MxaModType ModType { get; set; }
    /// <summary>Short type label of the installed mod (OIV / Modexa / Add-on / Files).</summary>
    public string Kind { get; set; } = "";
    /// <summary>Every kind it is filed under (main one first); empty in entries made before kinds were a list.</summary>
    public List<string> Kinds { get; set; } = new();
    /// <summary>The user's note on the mod (kept while it is off).</summary>
    public string? Note { get; set; }
    public string Game { get; set; } = "GtaV";
    public string? GameTitle { get; set; }
    public string GameFolder { get; set; } = "";
    public string? ProductId { get; set; }
    /// <summary>A prepare step (Mod Runner, GameConfig, Menu…): enabling runs the step again (with <see cref="Version"/> as its choice).</summary>
    public Prepare.PrepareStep? Setup { get; set; }
    /// <summary>File name it was installed from (kept on the reinstall, so split mods stay apart).</summary>
    public string? Source { get; set; }
    public string? Version { get; set; }
    public string? Author { get; set; }
    /// <summary>Where the mod file was when it was disabled.</summary>
    public string? OriginalPath { get; set; }
    /// <summary>Modexa's own link to the mod file (a hard link: no extra space), when one could be made.</summary>
    public string? KeptPath { get; set; }
    public string? IconFile { get; set; }
    public DateTime InstalledUtc { get; set; }
    public DateTime DisabledUtc { get; set; } = DateTime.UtcNow;

    /// <summary>The mod file to install it from again: Modexa's link, else the original (null when both are gone).</summary>
    public string? AvailablePath()
    {
        foreach (var p in new[] { KeptPath, OriginalPath })
            if (!string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p))) return p;
        return null;
    }
}

/// <summary>The disabled mods. Each game folder keeps its own list and the kept mod files (see <see cref="GameState"/>).</summary>
public static class DisabledModsStore
{
    /// <summary>Folder holding a disabled mod's kept file and icon.</summary>
    public static string DirFor(string gameFolder, string id) => Path.Combine(GameState.Dir(gameFolder), "kept", id);

    public static List<DisabledMod> All()
        => GameState.KnownFolders().SelectMany(f => GameState.Read(f).Disabled).ToList();

    public static List<DisabledMod> ForFolder(string gameFolder)
        => GameState.Read(gameFolder).Disabled.OrderBy(d => d.InstalledUtc).ToList();

    public static void Add(DisabledMod mod)
        => GameState.Edit(mod.GameFolder, doc =>
        {
            doc.Disabled.RemoveAll(d => d.Id == mod.Id);
            doc.Disabled.Add(mod);
        });

    /// <summary>Forgets a disabled mod and deletes Modexa's kept copy of it (never the user's own file).</summary>
    public static void Remove(DisabledMod mod) => Discard(mod.GameFolder, mod.Id);

    /// <summary>The same by id; also clears a kept copy whose entry was never saved.</summary>
    public static void Discard(string gameFolder, string id)
    {
        try
        {
            if (GameState.Read(gameFolder).Disabled.Any(d => d.Id == id))
                GameState.Edit(gameFolder, doc => doc.Disabled.RemoveAll(d => d.Id == id));
        }
        catch (Exception ex) { Diagnostics.Log.Error($"Save the mod list of {gameFolder}", ex); }
        try { string dir = DirFor(gameFolder, id); if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        GameState.Tidy(gameFolder);
    }

    /// <summary>A prepare step installed again: its disabled entry is no longer needed.</summary>
    public static void RemoveSetup(string gameFolder, Prepare.PrepareStep step)
    {
        foreach (var d in ForFolder(gameFolder).Where(d => d.Setup == step)) Discard(gameFolder, d.Id);
    }

    /// <summary>A mod installed again from the same file replaces its disabled entry.</summary>
    public static void RemoveSameSource(string gameFolder, string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return;
        foreach (var d in ForFolder(gameFolder).Where(d => string.Equals(d.Source, source, StringComparison.OrdinalIgnoreCase)))
            Discard(gameFolder, d.Id);
    }

    /// <summary>Other disabled parts of the same split mod (same name and author, same game folder).</summary>
    public static List<DisabledMod> PartsOf(DisabledMod mod)
        => ForFolder(mod.GameFolder)
            .Where(d => d.Id == mod.Id
                        || (d.ModType == MxaModType.Oiv && mod.ModType == MxaModType.Oiv && d.ProductId == null && mod.ProductId == null
                            && ModParts.SameMod(mod.Name, mod.Author, mod.Source, d.Name, d.Author, d.Source)))
            .ToList();

    /// <summary>
    /// Keeps the mod (a file or a folder) in the game folder, so it travels with the game: a hard link when it is on the
    /// same drive (no extra space), otherwise a copy. Returns null when neither could be done — the original path is
    /// then used.
    /// </summary>
    public static string? Keep(string gameFolder, string id, string source)
    {
        try
        {
            bool folder = Directory.Exists(source);
            if (!folder && !File.Exists(source)) return null;
            string full = Path.GetFullPath(source).TrimEnd('\\', '/');
            string state = GameState.Dir(gameFolder);
            // Never a folder that holds the destination itself.
            if (folder && (state + "\\").StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase)) return null;

            GameState.Prepare(gameFolder);
            string dir = DirFor(gameFolder, id);
            AppPaths.EnsureDir(dir);
            string dest = Path.Combine(dir, Path.GetFileName(full));
            var earlier = ForFolder(gameFolder).FirstOrDefault(d => string.Equals(d.OriginalPath, source, StringComparison.OrdinalIgnoreCase));
            string? twin = earlier?.KeptPath;
            var files = folder
                ? Directory.GetFiles(full, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(full, f)).ToList()
                : new List<string> { "" };
            foreach (var rel in files)
            {
                string from = rel.Length == 0 ? full : Path.Combine(full, rel);
                string to = rel.Length == 0 ? dest : Path.Combine(dest, rel);
                AppPaths.EnsureDir(Path.GetDirectoryName(to)!);
                if (File.Exists(to)) File.Delete(to);
                if (CreateHardLink(to, from, IntPtr.Zero)) continue;
                // Another part of the same file already copied here: share that copy.
                string? shared = twin == null ? null : rel.Length == 0 ? twin : Path.Combine(twin, rel);
                if (shared != null && File.Exists(shared) && new FileInfo(shared).Length == new FileInfo(from).Length
                    && CreateHardLink(to, shared, IntPtr.Zero)) continue;
                if (!RoomFor(to, new FileInfo(from).Length)) { Directory.Delete(dir, true); return null; }
                File.Copy(from, to, overwrite: true);
            }
            return dest;
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Error("Keep disabled mod", ex);
            try { Directory.Delete(DirFor(gameFolder, id), true); } catch { }
            return null;
        }
    }

    private static bool RoomFor(string dest, long bytes)
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dest))!);
            return !drive.IsReady || drive.AvailableFreeSpace > bytes + 256L * 1024 * 1024;
        }
        catch (ArgumentException) { return true; } // a network path: let the copy report it
    }

    /// <summary>Copies the mod's icon next to the kept file (the mod's backups folder goes away on uninstall).</summary>
    public static string? KeepIcon(string gameFolder, string id, string? iconFile)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(iconFile) || !File.Exists(iconFile)) return null;
            string dir = DirFor(gameFolder, id);
            AppPaths.EnsureDir(dir);
            string dest = Path.Combine(dir, "icon.png");
            File.Copy(iconFile, dest, true);
            return dest;
        }
        catch { return null; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
}

using System.Diagnostics;
using System.IO;
using Modexa.Core.Install;
using Modexa.Core.Prepare;

namespace Modexa.Core.Games;

/// <summary>
/// GTA IV facts Modexa relies on. Mods for GTA IV are only supported on the Complete Edition at exactly
/// <see cref="SupportedText"/> (Steam): the Script Hook .NET and FusionFix packs, and every mod's place in the
/// game folder, are made for that build.
/// </summary>
public static class Gta4
{
    /// <summary>The one GTA IV build Modexa prepares and installs mods for.</summary>
    public static readonly Version Supported = new(1, 2, 0, 59);

    public const string SupportedText = "1.2.0.59";

    public const string Exe = "GTAIV.exe";

    /// <summary>The game's file version (always four numbers), or null when the exe is missing or has none.</summary>
    public static Version? ExeVersion(string gameFolder)
    {
        try
        {
            string exe = Path.Combine(gameFolder, Exe);
            if (!File.Exists(exe)) return null;
            var v = FileVersionInfo.GetVersionInfo(exe);
            // Rockstar writes "1, 2, 0, 59" in some builds: the numeric parts are read, not the text.
            return v.FileMajorPart == 0 && v.FileMinorPart == 0 && v.FileBuildPart == 0 && v.FilePrivatePart == 0
                ? null
                : new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart);
        }
        catch { return null; }
    }

    /// <summary>"1.2.0.59" for the game folder, or null.</summary>
    public static string? VersionText(string gameFolder) => ExeVersion(gameFolder)?.ToString();

    /// <summary>Is this exactly the supported build? (Anything else — older, newer, unknown — is not.)</summary>
    public static bool IsSupported(Version? version) => version != null && version == Supported;

    public static bool IsSupported(string gameFolder) => IsSupported(ExeVersion(gameFolder));

    /// <summary>
    /// FusionFix makes the game read the <c>plugins</c> (ASI plugins) and <c>update</c> (loose files, extra IMG archives) folders.
    /// True when Modexa installed it, or its plugin is in the game folder (installed by hand).
    /// </summary>
    public static bool HasFusionFix(string gameFolder)
    {
        try
        {
            if (InstalledModsStore.ForFolder(gameFolder).Any(r => r.Setup == PrepareStep.FusionFix)) return true;
            return FusionFixPlugin(gameFolder);
        }
        catch { return false; }
    }

    /// <summary>FusionFix's own plugin file is in the game folder (its name is the same in every release).</summary>
    public static bool FusionFixPlugin(string gameFolder)
    {
        foreach (var dir in new[] { Path.Combine(gameFolder, "plugins"), gameFolder })
        {
            try
            {
                if (Directory.Exists(dir) && Directory.EnumerateFiles(dir, "GTAIV.EFLC.FusionFix*.asi").Any()) return true;
            }
            catch { }
        }
        return false;
    }

    /// <summary>Script Hook .NET's files are in the game folder (installed by hand).</summary>
    public static bool ScriptHookPresent(string gameFolder)
    {
        try
        {
            return File.Exists(Path.Combine(gameFolder, "ScriptHookDotNet.asi")) || File.Exists(Path.Combine(gameFolder, "ScriptHook.dll"));
        }
        catch { return false; }
    }
}

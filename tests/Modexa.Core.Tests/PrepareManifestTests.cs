using Modexa.Core.Games;
using Modexa.Core.Prepare;
using Xunit;

namespace Modexa.Core.Tests;

public class PrepareManifestTests
{
    private static PrepareManifest Sample() => new()
    {
        Steps =
        {
            new StepEntry
            {
                Step = PrepareStep.GameConfig,
                Bundles =
                {
                    new BundleEntry { Url = "u-legacy-3889", Edition = "Legacy", Build = 3889 },
                    new BundleEntry { Url = "u-legacy-any", Edition = "Legacy" },
                    new BundleEntry { Url = "u-enhanced-any", Edition = "Enhanced" },
                }
            }
        }
    };

    [Fact]
    public void Resolve_prefers_exact_edition_and_build()
    {
        var b = Sample().Resolve(GameId.GtaV, PrepareStep.GameConfig, GameEdition.Legacy, 3889);
        Assert.Equal("u-legacy-3889", b!.Url);
    }

    [Fact]
    public void Resolve_falls_back_to_edition_any_build()
    {
        var b = Sample().Resolve(GameId.GtaV, PrepareStep.GameConfig, GameEdition.Legacy, 9999);
        Assert.Equal("u-legacy-any", b!.Url);
    }

    [Fact]
    public void Resolve_matches_other_edition()
    {
        var b = Sample().Resolve(GameId.GtaVEnhanced, PrepareStep.GameConfig, GameEdition.Enhanced, 1234);
        Assert.Equal("u-enhanced-any", b!.Url);
    }

    [Fact]
    public void Default_has_runner_for_each_supported_game()
    {
        var m = PrepareManifest.Default();
        foreach (var g in new[] { GameId.GtaSanAndreas, GameId.RedDeadRedemption1, GameId.RedDeadRedemption2, GameId.Cyberpunk2077 })
            Assert.True(m.HasStep(g, PrepareStep.ModRunner), $"missing runner for {g}");
        Assert.NotNull(m.Resolve(GameId.GtaV, PrepareStep.ModRunner, GameEdition.Legacy, 3889));
        Assert.NotNull(m.Resolve(GameId.GtaVEnhanced, PrepareStep.ModRunner, GameEdition.Enhanced, 1158));
    }

    [Fact]
    public void Gta4_is_prepared_in_two_parts_and_has_no_old_runner()
    {
        var m = PrepareManifest.Default();
        Assert.False(m.HasStep(GameId.GtaIV, PrepareStep.ModRunner));
        var hook = m.Resolve(GameId.GtaIV, PrepareStep.ScriptHook, GameEdition.Unknown, 0)!;
        var fusion = m.Resolve(GameId.GtaIV, PrepareStep.FusionFix, GameEdition.Unknown, 0)!;
        Assert.Equal("https://dl.wtmod.com/mods/Gta-IV/Script-Hook-dotnet-For-GTA-IV-v1.2.0.59-WTMod.com.rar", hook.Url);
        Assert.Equal("https://dl.wtmod.com/mods/Gta-IV/FusionFix-v5.1.2-GTA-IV-EFLC-WTMod.com.rar", fusion.Url);
        // The runner packs are one version each: no version matching, everything straight into the game folder.
        Assert.False(hook.RequireVersionMatch);
        Assert.All(hook.Maps, map => Assert.DoesNotContain("plugins", map.To, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("", Assert.Single(fusion.Maps).To);
        // Only GTA IV has these steps.
        Assert.False(m.HasStep(GameId.Cyberpunk2077, PrepareStep.FusionFix));
    }

    // The file names of the real packs (Script Hook .NET, FusionFix, the RDR2 Mod Runner), as their archives list them.
    private static readonly string[] HookFiles =
    {
        "Script Hook dotnet For GTA IV 1.2.0.59/aCompleteEditionHook.asi", "Script Hook dotnet For GTA IV 1.2.0.59/ScriptHook.dll",
        "Script Hook dotnet For GTA IV 1.2.0.59/ScriptHookDotNet.asi", "Script Hook dotnet For GTA IV 1.2.0.59/ScriptHookDotNet.readme.txt",
        "Script Hook dotnet For GTA IV 1.2.0.59/scripts/for Developers/PlainScripts/InvincibilityScript.cs",
        "Script Hook dotnet For GTA IV 1.2.0.59/scripts/_PUT .NET SCRIPTS HERE"
    };

    private static readonly string[] FusionFiles =
    {
        "GTA IV EFLC FusionFix v5.1.2/d3d9.dll", "GTA IV EFLC FusionFix v5.1.2/dinput8.dll", "GTA IV EFLC FusionFix v5.1.2/vulkan.dll",
        "GTA IV EFLC FusionFix v5.1.2/plugins/GTAIV.EFLC.FusionFix.asi", "GTA IV EFLC FusionFix v5.1.2/plugins/GTAIV.EFLC.FusionFix.ini",
        "GTA IV EFLC FusionFix v5.1.2/update/common/data/frontend_menus.xml",
        "GTA IV EFLC FusionFix v5.1.2/update/GTAIV.EFLC.FusionFix/IV/GTAIV.FusionFix.img"
    };

    private static string Dest(IEnumerable<BundleMap> maps, string key)
    {
        foreach (var m in maps)
        {
            if (m.From.EndsWith('/') ? key.StartsWith(m.From, StringComparison.OrdinalIgnoreCase) : string.Equals(key, m.From, StringComparison.OrdinalIgnoreCase))
                return m.From.EndsWith('/') ? (m.To.Length == 0 ? key[m.From.Length..] : m.To.TrimEnd('/') + "/" + key[m.From.Length..]) : m.To;
        }
        return "(not installed)";
    }

    [Fact]
    public void Script_Hook_dotnet_pack_installs_the_three_binaries_and_the_scripts_folder_straight_into_the_game_folder()
    {
        var bundle = PrepareManifest.Default().Resolve(GameId.GtaIV, PrepareStep.ScriptHook, GameEdition.Unknown, 0)!;
        var (maps, warning) = PrepareService.ResolveMaps(bundle, HookFiles, versionToken: null);
        Assert.Null(warning);
        Assert.Equal("aCompleteEditionHook.asi", Dest(maps, HookFiles[0]));
        Assert.Equal("ScriptHook.dll", Dest(maps, HookFiles[1]));
        Assert.Equal("ScriptHookDotNet.asi", Dest(maps, HookFiles[2]));
        Assert.Equal("(not installed)", Dest(maps, HookFiles[3])); // the readme
        Assert.Equal("(not installed)", Dest(maps, HookFiles[4])); // the developer samples
        Assert.Equal("scripts/_PUT .NET SCRIPTS HERE", Dest(maps, HookFiles[5]));
    }

    [Fact]
    public void FusionFix_pack_installs_whole_into_the_game_folder_whatever_its_version_folder_is_called()
    {
        var bundle = PrepareManifest.Default().Resolve(GameId.GtaIV, PrepareStep.FusionFix, GameEdition.Unknown, 0)!;
        var (maps, warning) = PrepareService.ResolveMaps(bundle, FusionFiles, versionToken: null);
        Assert.Null(warning);
        Assert.Equal("d3d9.dll", Dest(maps, FusionFiles[0]));
        Assert.Equal("plugins/GTAIV.EFLC.FusionFix.asi", Dest(maps, FusionFiles[3]));
        Assert.Equal("update/common/data/frontend_menus.xml", Dest(maps, FusionFiles[5]));
        Assert.Equal("update/GTAIV.EFLC.FusionFix/IV/GTAIV.FusionFix.img", Dest(maps, FusionFiles[6]));
        // A newer pack names its folder differently: still found.
        var newer = FusionFiles.Select(f => f.Replace("v5.1.2", "v5.2.0")).ToArray();
        Assert.Equal("d3d9.dll", Dest(PrepareService.ResolveMaps(bundle, newer, null).maps, newer[0]));
    }

    [Fact]
    public void Rdr2_runner_is_per_version_and_goes_into_the_game_folder()
    {
        var b = PrepareManifest.Default().Resolve(GameId.RedDeadRedemption2, PrepareStep.ModRunner, GameEdition.Unknown, 0)!;
        Assert.Equal("https://dl.wtmod.com/mods/RDR2/Mod-Runner-RDR2-WTMod.com.rar", b.Url);
        Assert.True(b.RequireVersionMatch);
        var map = Assert.Single(b.Maps);
        Assert.Equal("", map.To);
        Assert.Contains("*", map.From);
    }

    [Fact]
    public void Resolve_returns_null_for_unknown_step()
    {
        var b = Sample().Resolve(GameId.GtaV, PrepareStep.Menu, GameEdition.Legacy, 3889);
        Assert.Null(b);
    }
}

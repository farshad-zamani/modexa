using System.IO;
using Modexa.Core.Engine;
using Modexa.Core.Games;
using Modexa.Core.Install;
using Modexa.Core.Prepare;
using Xunit;

namespace Modexa.Core.Tests;

public class Gta4ModsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gta4mods_" + Guid.NewGuid().ToString("N"));
    private string Mod => Path.Combine(_root, "mod");
    private string Game => Path.Combine(_root, "game");

    public Gta4ModsTests()
    {
        Directory.CreateDirectory(Mod);
        Directory.CreateDirectory(Game);
    }

    public void Dispose()
    {
        foreach (var r in InstalledModsStore.ForFolder(Game)) InstalledModsStore.Remove(r.Id);
        try { Directory.Delete(_root, true); } catch { }
    }

    private void File_(string rel, string text = "x")
    {
        string p = Path.Combine(Mod, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    private static string[] Dests(GameModItem item) => item.Files.Select(f => f.Dest).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToArray();

    // ---- the supported build ---------------------------------------------------------------------

    [Theory]
    [InlineData("1.2.0.59", true)]
    [InlineData("1.2.0.43", false)]
    [InlineData("1.0.7.0", false)]
    [InlineData("1.2.0.60", false)]
    [InlineData("2.0.0.0", false)]
    public void Only_the_complete_edition_1_2_0_59_is_supported(string version, bool supported)
        => Assert.Equal(supported, Gta4.IsSupported(Version.Parse(version)));

    [Fact]
    public void An_unknown_version_is_not_supported()
    {
        Assert.False(Gta4.IsSupported((Version?)null));
        Assert.False(Gta4.IsSupported(Game)); // no GTAIV.exe at all
        Assert.Null(Gta4.ExeVersion(Game));
    }

    [Fact]
    public void FusionFix_is_found_by_its_plugin_or_by_what_Modexa_installed()
    {
        Assert.False(Gta4.HasFusionFix(Game));
        Directory.CreateDirectory(Path.Combine(Game, "plugins"));
        File.WriteAllText(Path.Combine(Game, "plugins", "GTAIV.EFLC.FusionFix.asi"), "");
        Assert.True(Gta4.HasFusionFix(Game));
        Assert.True(Gta4.FusionFixPlugin(Game));
    }

    [Fact]
    public void Script_Hook_is_found_by_its_files()
    {
        Assert.False(Gta4.ScriptHookPresent(Game));
        File.WriteAllText(Path.Combine(Game, "ScriptHookDotNet.asi"), "");
        Assert.True(Gta4.ScriptHookPresent(Game));
    }

    // ---- the two base tools: a picture of the game folder, plugins stay where they are ---------------

    [Fact]
    public void FusionFix_is_copied_as_it_is_into_the_game_folder()
    {
        const string w = @"GTA IV EFLC FusionFix v5.1.2\";
        File_(w + "d3d9.dll");
        File_(w + "dinput8.dll");
        File_(w + "vulkan.dll");
        File_(w + @"plugins\GTAIV.EFLC.FusionFix.asi");
        File_(w + @"plugins\GTAIV.EFLC.FusionFix.ini");
        File_(w + @"update\common\data\x.dat");
        // Whether or not FusionFix is installed already: it brings its own loader, so its plugins folder stays.
        foreach (bool fusion in new[] { false, true })
        {
            var item = Assert.Single(Gta4Mods.Plan(Mod, "FusionFix", fusion).Items);
            Assert.Equal(new[]
            {
                "d3d9.dll", "dinput8.dll", @"plugins\GTAIV.EFLC.FusionFix.asi", @"plugins\GTAIV.EFLC.FusionFix.ini",
                @"update\common\data\x.dat", "vulkan.dll"
            }, Dests(item));
            Assert.False(item.Refused);
        }
    }

    [Fact]
    public void Script_Hook_dotnet_goes_into_the_game_folder_with_its_asi_files()
    {
        const string w = @"Script Hook dotnet For GTA IV 1.2.0.59\";
        File_(w + "aCompleteEditionHook.asi");
        File_(w + "ScriptHook.dll");
        File_(w + "ScriptHookDotNet.asi");
        File_(w + "ScriptHookDotNet.readme.txt");
        File_(w + @"scripts\_PUT .NET SCRIPTS HERE");
        foreach (bool fusion in new[] { false, true })
        {
            var item = Assert.Single(Gta4Mods.Plan(Mod, "Script Hook", fusion).Items);
            Assert.Equal(new[] { "aCompleteEditionHook.asi", "ScriptHook.dll", "ScriptHookDotNet.asi", @"scripts\_PUT .NET SCRIPTS HERE" }, Dests(item));
        }
    }

    // ---- ASI mods: plugins only when FusionFix reads that folder ---------------------------------

    private void AsiMod()
    {
        File_(@"Liberty Loadout\LibertyLoadout.asi");
        File_(@"Liberty Loadout\LibertyLoadout.ini");
        File_(@"Liberty Loadout\LibertyLoadout\weapons.dat");
        File_(@"Liberty Loadout\readme.txt");
    }

    [Fact]
    public void An_asi_mod_with_FusionFix_goes_into_plugins_with_its_settings_and_side_folder()
    {
        AsiMod();
        var item = Assert.Single(Gta4Mods.Plan(Mod, "Pack", fusionFix: true).Items);
        Assert.Equal(new[] { @"plugins\LibertyLoadout.asi", @"plugins\LibertyLoadout.ini", @"plugins\LibertyLoadout\weapons.dat" }, Dests(item));
        Assert.Equal("ASI", item.Badge);
    }

    [Fact]
    public void An_asi_mod_without_FusionFix_goes_into_the_game_folder_with_its_settings_and_side_folder()
    {
        AsiMod();
        var item = Assert.Single(Gta4Mods.Plan(Mod, "Pack", fusionFix: false).Items);
        Assert.Equal(new[] { "LibertyLoadout.asi", "LibertyLoadout.ini", @"LibertyLoadout\weapons.dat" }, Dests(item));
    }

    [Fact]
    public void A_plugins_folder_without_FusionFix_and_without_a_loader_of_its_own_is_moved_to_the_game_folder()
    {
        File_(@"Mod\plugins\x.asi");
        File_(@"Mod\plugins\x.ini");
        Assert.Equal(new[] { "x.asi", "x.ini" }, Dests(Assert.Single(Gta4Mods.Plan(Mod, "Mod", fusionFix: false).Items)));
        Assert.Equal(new[] { @"plugins\x.asi", @"plugins\x.ini" }, Dests(Assert.Single(Gta4Mods.Plan(Mod, "Mod", fusionFix: true).Items)));
    }

    [Fact]
    public void Several_asi_mods_in_folders_are_listed_mod_by_mod()
    {
        File_(@"Pack\First\First.asi");
        File_(@"Pack\First\First.ini");
        File_(@"Pack\Second\Second.asi");
        var plan = Gta4Mods.Plan(Mod, "Pack", fusionFix: true);
        Assert.Equal(new[] { "First", "Second" }, plan.Items.Select(i => i.Title).OrderBy(t => t));
        Assert.Equal(new[] { @"plugins\First.asi", @"plugins\First.ini" }, Dests(plan.Items.Single(i => i.Title == "First")));
    }

    // ---- folders of the game ---------------------------------------------------------------------

    [Fact]
    public void A_mod_with_update_and_scripts_folders_keeps_their_structure()
    {
        File_(@"update\pc\data\x.dat");
        File_(@"scripts\MyScript.net.dll");
        var item = Assert.Single(Gta4Mods.Plan(Mod, "Mod", fusionFix: true).Items);
        Assert.Equal(new[] { @"scripts\MyScript.net.dll", @"update\pc\data\x.dat" }, Dests(item));
    }

    [Fact]
    public void Game_data_goes_into_update_with_FusionFix_and_over_the_games_files_without()
    {
        File_(@"Realistic Handling\common\data\handling.dat");
        File_(@"Realistic Handling\TLAD\common\data\weapon.dat");
        Assert.Equal(new[] { @"update\common\data\handling.dat", @"update\TLAD\common\data\weapon.dat" },
            Dests(Assert.Single(Gta4Mods.Plan(Mod, "x", fusionFix: true).Items)));
        Assert.Equal(new[] { @"common\data\handling.dat", @"TLAD\common\data\weapon.dat" },
            Dests(Assert.Single(Gta4Mods.Plan(Mod, "x", fusionFix: false).Items)));
    }

    [Fact]
    public void An_img_archive_goes_into_its_own_update_folder_and_needs_FusionFix()
    {
        File_(@"New Cars\newcars.img");
        File_(@"New Cars\readme.txt");
        var ok = Assert.Single(Gta4Mods.Plan(Mod, "x", fusionFix: true).Items);
        Assert.False(ok.Refused);
        Assert.Equal(@"update\x\newcars.img", Assert.Single(ok.Files).Dest);
        Assert.Equal("Update", ok.Badge);

        var refused = Assert.Single(Gta4Mods.Plan(Mod, "x", fusionFix: false).Items);
        Assert.True(refused.Refused);
        Assert.NotNull(refused.Detail);
        Assert.Throws<ModInstallException>(() => GameMods.Install(refused, Game, Gta4Mods.GameKey, Gta4Mods.IsProtected));
    }

    // ---- not certain: the user says where ---------------------------------------------------------

    [Fact]
    public void Files_whose_place_is_not_certain_are_never_split_up_they_wait_for_the_user()
    {
        File_(@"Mod\Stuff\a.bin");
        File_(@"Mod\Mod.asi");
        File_(@"Mod\notes.txt");
        // The side folder goes with the plugin: certain.
        Assert.False(Assert.Single(Gta4Mods.Plan(Mod, "x", true).Items).NeedsPlace);

        Directory.Delete(Mod, true);
        Directory.CreateDirectory(Mod);
        File_(@"Odd\settings.xml");
        File_(@"Odd\Data\b.bin");
        var manual = Assert.Single(Gta4Mods.Plan(Mod, "Odd Mod", true).Items);
        Assert.True(manual.NeedsPlace);
        Assert.Equal(new[] { @"Data\b.bin", "settings.xml" }, Dests(manual));
    }

    [Fact]
    public void Install_at_a_given_place_copies_the_files_there_and_rejects_places_outside_the_game()
    {
        File_(@"Odd\settings.xml");
        var item = Assert.Single(Gta4Mods.Plan(Mod, "Odd", true).Items);
        Assert.True(item.NeedsPlace);
        Assert.Throws<ModInstallException>(() => GameMods.Install(item, Game, Gta4Mods.GameKey, Gta4Mods.IsProtected)); // not without a place
        Assert.Throws<ModInstallException>(() => GameMods.InstallAt(item, @"plugins\..\..", Game, Gta4Mods.GameKey, Gta4Mods.IsProtected));
        var record = GameMods.InstallAt(item, "plugins", Game, Gta4Mods.GameKey, Gta4Mods.IsProtected);
        InstalledModsStore.Add(record);
        Assert.True(File.Exists(Path.Combine(Game, "plugins", "settings.xml")));
        Assert.True(ModUninstaller.Uninstall(record).Success);
        Assert.False(File.Exists(Path.Combine(Game, "plugins", "settings.xml")));
        Assert.False(Directory.Exists(Path.Combine(Game, "plugins"))); // the folder the mod made goes too
    }

    [Fact]
    public void Nothing_that_looks_like_a_mod_is_nothing()
    {
        File_("readme.txt");
        File_(@"Shots\a.jpg");
        Assert.Equal(GameModPlanKind.NoMods, Gta4Mods.Plan(Mod, "Docs", true).Kind);
    }

    [Fact]
    public void A_program_in_a_mod_is_never_copied_into_the_game()
    {
        File_(@"M\M.asi");
        File_(@"M\Setup.exe");
        File_(@"M\Uninstall M.bat");
        var item = Assert.Single(Gta4Mods.Plan(Mod, "M", true).Items);
        Assert.Equal(new[] { @"plugins\M.asi" }, Dests(item));
        Assert.True(Gta4Mods.IsProtected("GTAIV.exe"));
    }

    [Fact]
    public void An_installed_asi_mod_is_filed_as_asi_and_removed_cleanly()
    {
        AsiMod();
        var item = Assert.Single(Gta4Mods.Plan(Mod, "Liberty Loadout", true).Items);
        item.SourceName = "ll.zip";
        File.WriteAllText(Path.Combine(Game, "keep.txt"), "keep");
        var record = GameMods.Install(item, Game, Gta4Mods.GameKey, Gta4Mods.IsProtected);
        InstalledModsStore.Add(record);
        Assert.Equal(ModKinds.Asi, record.KindLabel);
        Assert.True(File.Exists(Path.Combine(Game, "plugins", "LibertyLoadout.asi")));
        Assert.True(ModUninstaller.Uninstall(record).Success);
        Assert.DoesNotContain(Directory.GetFileSystemEntries(Game), e => Path.GetFileName(e) != "keep.txt");
    }
}

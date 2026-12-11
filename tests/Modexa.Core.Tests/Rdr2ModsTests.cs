using System.IO;
using Modexa.Core.Install;
using Modexa.Core.Prepare;
using Xunit;

namespace Modexa.Core.Tests;

public class Rdr2ModsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rdr2mods_" + Guid.NewGuid().ToString("N"));
    private string Mod => Path.Combine(_root, "mod");
    private string Game => Path.Combine(_root, "game");

    public Rdr2ModsTests()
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

    [Fact]
    public void A_folder_with_install_xml_goes_whole_into_lml()
    {
        File_(@"red_dead_offline\install.xml");
        File_(@"red_dead_offline\content\a.dat");
        File_(@"readme.txt");
        var plan = Rdr2Mods.Plan(Mod, "Cool Mod");
        Assert.Equal(GameModPlanKind.Ready, plan.Kind);
        var item = Assert.Single(plan.Items);
        Assert.Equal("Cool Mod", item.Title); // the only mod: named after what was given
        Assert.Equal(new[] { @"lml\red_dead_offline\content\a.dat", @"lml\red_dead_offline\install.xml" }, Dests(item));
        Assert.Equal("LML", item.Badge);
    }

    [Fact]
    public void The_given_folder_can_itself_be_the_mod_folder()
    {
        File_(@"install.xml");
        File_(@"asset_replace\font.gfx");
        var item = Assert.Single(Rdr2Mods.Plan(Mod, "My Font").Items);
        Assert.Equal(new[] { @"lml\My Font\asset_replace\font.gfx", @"lml\My Font\install.xml" }, Dests(item));
    }

    [Fact]
    public void Files_and_folders_next_to_the_lml_folder_go_into_the_game_folder()
    {
        File_(@"lml\ImmersiveSeasons\install.xml");
        File_(@"lml\ImmersiveSeasons\data\x.dat");
        File_(@"ImmersiveSeasons\seasons.bin");
        File_(@"ImmersiveSeasons.asi");
        File_(@"ImmersiveSeasons.ini");
        File_(@"ImmersiveSeasons.dat");
        File_(@"readme.txt");
        File_(@"Screenshots\one.png");
        var item = Assert.Single(Rdr2Mods.Plan(Mod, "Seasons").Items);
        Assert.Equal(new[]
        {
            @"ImmersiveSeasons.asi", @"ImmersiveSeasons.dat", @"ImmersiveSeasons.ini", @"ImmersiveSeasons\seasons.bin",
            @"lml\ImmersiveSeasons\data\x.dat", @"lml\ImmersiveSeasons\install.xml"
        }, Dests(item));
    }

    [Fact]
    public void A_mod_folder_with_a_plugin_and_a_data_folder_beside_it_and_no_lml_folder_is_one_mod()
    {
        File_(@"red_dead_offline\install.xml");
        File_(@"ImmersiveSeasons\seasons.bin");
        File_(@"ImmersiveSeasons.asi");
        File_(@"ImmersiveSeasons.ini");
        var item = Assert.Single(Rdr2Mods.Plan(Mod, "Seasons").Items);
        Assert.Equal(new[] { @"ImmersiveSeasons.asi", @"ImmersiveSeasons.ini", @"ImmersiveSeasons\seasons.bin", @"lml\red_dead_offline\install.xml" }, Dests(item));
    }

    [Fact]
    public void The_Persian_pack_layout_is_read_as_one_mod_and_its_uninstaller_is_left_out_while_its_mod_folder_goes_in_whole()
    {
        const string w = @"FarsiSaz RDR2 Fix v2\";
        File_(w + @"lml\downloader\lml_example_mods\asset_replace\font_lib_editor.gfx");
        File_(w + @"lml\downloader\lml_example_mods\asset_replace\font_lib_editor.gfx.url");
        File_(w + @"lml\downloader\lml_example_mods\install.xml");
        File_(w + @"lml\mods.xml");
        File_(w + @"lml\patterns.dat");
        File_(w + @"rdr2-translator.asi");
        File_(w + @"rdr2-translator.xml");
        File_(w + @"Uninstaller.bat");
        File_(w + @"UninstallPersianPatch.exe");
        File_(w + @"UninstallPersianPatch.ini");
        var item = Assert.Single(Rdr2Mods.Plan(Mod, "FarsiSaz").Items);
        Assert.Equal(new[]
        {
            @"lml\downloader\lml_example_mods\asset_replace\font_lib_editor.gfx", @"lml\downloader\lml_example_mods\asset_replace\font_lib_editor.gfx.url",
            @"lml\downloader\lml_example_mods\install.xml",
            @"lml\mods.xml", @"lml\patterns.dat", @"rdr2-translator.asi", @"rdr2-translator.xml"
        }, Dests(item));
        Assert.False(item.Refused);
    }

    [Fact]
    public void An_asi_plugin_with_its_settings_goes_into_the_game_folder()
    {
        File_(@"Trainer v1.2\Trainer.asi");
        File_(@"Trainer v1.2\Trainer.ini");
        File_(@"Trainer v1.2\Trainer\keys.cfg");
        File_(@"Trainer v1.2\readme.txt");
        var item = Assert.Single(Rdr2Mods.Plan(Mod, "Pack").Items);
        Assert.Equal(new[] { "Trainer.asi", "Trainer.ini", @"Trainer\keys.cfg" }, Dests(item));
        Assert.Equal("ASI", item.Badge);
    }

    [Fact]
    public void A_pack_of_option_folders_is_listed_mod_by_mod()
    {
        File_(@"Pack\Option A\install.xml");
        File_(@"Pack\Option A\a.dat");
        File_(@"Pack\Option B\install.xml");
        File_(@"Pack\Option B\b.dat");
        var plan = Rdr2Mods.Plan(Mod, "Pack");
        Assert.Equal(2, plan.Items.Count);
        Assert.Equal(new[] { "Option A", "Option B" }, plan.Items.Select(i => i.Title).OrderBy(t => t));
        Assert.Contains(@"lml\Option A\a.dat", Dests(plan.Items.Single(i => i.Title == "Option A")));
        Assert.Contains(@"lml\Option B\b.dat", Dests(plan.Items.Single(i => i.Title == "Option B")));
    }

    [Fact]
    public void A_mod_that_would_replace_the_games_archives_is_shown_but_refused()
    {
        File_(@"lml\x\install.xml");
        File_(@"x64\data\pack.rpf");
        File_(@"lml\x\y.dat");
        var plan = Rdr2Mods.Plan(Mod, "Bad");
        var item = Assert.Single(plan.Items);
        Assert.True(item.Refused);
        Assert.NotNull(item.Detail);
        Assert.Throws<Modexa.Core.Engine.ModInstallException>(() => GameMods.Install(item, Game, Rdr2Mods.GameKey, Rdr2Mods.IsProtected));
    }

    [Fact]
    public void Files_without_a_known_place_are_offered_for_hand_placement_and_readmes_alone_are_nothing()
    {
        File_(@"Strange\stuff.bin");
        var manual = Assert.Single(Rdr2Mods.Plan(Mod, "Strange").Items);
        Assert.True(manual.NeedsPlace);
        Assert.Equal("stuff.bin", Assert.Single(manual.Files).Dest); // the wrapper folder is looked through

        Directory.Delete(Mod, true);
        Directory.CreateDirectory(Mod);
        File_("readme.txt");
        File_(@"Shots\a.png");
        Assert.Equal(GameModPlanKind.NoMods, Rdr2Mods.Plan(Mod, "Docs").Kind);
    }

    [Fact]
    public void Installing_copies_each_file_and_removing_puts_the_game_folder_back()
    {
        File_(@"red_dead_offline\install.xml", "new");
        File_(@"Mod.asi", "asi");
        Directory.CreateDirectory(Path.Combine(Game, "lml"));
        File.WriteAllText(Path.Combine(Game, "Mod.asi"), "original"); // a file of the same name is saved first
        var item = Assert.Single(Rdr2Mods.Plan(Mod, "Cool").Items);
        item.SourceName = "cool.zip";
        var record = GameMods.Install(item, Game, Rdr2Mods.GameKey, Rdr2Mods.IsProtected);
        InstalledModsStore.Add(record);

        Assert.Equal("new", File.ReadAllText(Path.Combine(Game, "lml", "red_dead_offline", "install.xml")));
        Assert.Equal("asi", File.ReadAllText(Path.Combine(Game, "Mod.asi")));
        Assert.Equal(ModKinds.Lml, record.KindLabel);

        var result = ModUninstaller.Uninstall(record);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.False(File.Exists(Path.Combine(Game, "lml", "red_dead_offline", "install.xml")));
        Assert.Equal("original", File.ReadAllText(Path.Combine(Game, "Mod.asi")));
    }

    [Fact]
    public void A_place_given_by_the_user_is_checked_and_used()
    {
        File_(@"Strange\stuff.bin");
        var item = Assert.Single(Rdr2Mods.Plan(Mod, "Strange").Items);
        Assert.Throws<Modexa.Core.Engine.ModInstallException>(() => GameMods.InstallAt(item, @"..\outside", Game, Rdr2Mods.GameKey, Rdr2Mods.IsProtected));
        Assert.Throws<Modexa.Core.Engine.ModInstallException>(() => GameMods.InstallAt(item, @"C:\Windows", Game, Rdr2Mods.GameKey, Rdr2Mods.IsProtected));
        var record = GameMods.InstallAt(item, "lml", Game, Rdr2Mods.GameKey, Rdr2Mods.IsProtected);
        InstalledModsStore.Add(record);
        Assert.True(File.Exists(Path.Combine(Game, "lml", "stuff.bin")));
        // The game folder itself is "\" (what the place list sends).
        Assert.Equal("", GameMods.NormalizePlace("\\", Game));
        Assert.Equal(@"update\pc", GameMods.NormalizePlace("/update/pc/", Game));
        Assert.Equal("lml", GameMods.NormalizePlace(Path.Combine(Game, "lml"), Game));
    }

    [Fact]
    public void The_game_is_ready_for_mods_when_the_mod_loader_is_there()
    {
        Assert.False(Rdr2Mods.IsReady(Game));
        File.WriteAllText(Path.Combine(Game, "lml.ini"), "");
        Assert.True(Rdr2Mods.IsReady(Game));
    }

    [Fact]
    public void An_archive_is_unpacked_and_read()
    {
        File_(@"Mods\red_dead_offline\install.xml");
        string zip = Path.Combine(_root, "Nice Mod.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(Mod, zip);
        string dir = Rdr2Mods.Unpack(zip, Path.Combine(_root, "work"));
        var item = Assert.Single(Rdr2Mods.Plan(dir, "Nice Mod").Items);
        Assert.Equal(@"lml\red_dead_offline\install.xml", Assert.Single(item.Files).Dest);
        Assert.True(GameMods.IsArchive(zip));
    }

    [Fact]
    public void Targets_say_what_goes_where()
    {
        File_(@"lml\M\install.xml");
        File_(@"M.asi");
        var item = Assert.Single(Rdr2Mods.Plan(Mod, "M").Items);
        var targets = item.Targets("game folder");
        Assert.Contains(("lml\\", "game folder"), targets.Select(t => (t.Name, t.Destination)));
        Assert.Contains(("M.asi", "game folder"), targets.Select(t => (t.Name, t.Destination)));
    }
}

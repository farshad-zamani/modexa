using System.IO;
using Modexa.Core.Engine;
using Modexa.Core.Install;
using Xunit;

namespace Modexa.Core.Tests;

/// <summary>OpenIV packages on GTA IV: loose files only, game files untouched when FusionFix reads the update folder.</summary>
public class Gta4OivTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gta4oiv_" + Guid.NewGuid().ToString("N"));
    private string Game => Path.Combine(_root, "game");
    private int _n;

    public Gta4OivTests()
    {
        Directory.CreateDirectory(Game);
        Directory.CreateDirectory(Path.Combine(Game, "common", "data"));
        File.WriteAllText(Path.Combine(Game, "common", "data", "handling.dat"), "ADDER 1800\nZENTORNO 1500\n");
        File.WriteAllText(Path.Combine(Game, "common", "data", "x.dat"), "vanilla");
    }

    public void Dispose()
    {
        foreach (var r in InstalledModsStore.ForFolder(Game)) InstalledModsStore.Remove(r.Id);
        try { Directory.Delete(_root, true); } catch { }
    }

    private string Package(string content, Dictionary<string, string> files, string target = "IV")
    {
        string dir = Path.Combine(_root, "pkg" + _n++);
        Directory.CreateDirectory(Path.Combine(dir, "content"));
        foreach (var kv in files)
        {
            string p = Path.Combine(dir, "content", kv.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, kv.Value);
        }
        File.WriteAllText(Path.Combine(dir, "assembly.xml"),
            $"<?xml version=\"1.0\"?>\n<package version=\"2.0\" target=\"{target}\"><metadata><name>IV Pack</name>" +
            "<version><major>1</major><minor>0</minor><tag>Version</tag></version></metadata><content>\n" + content + "\n</content></package>");
        return dir;
    }

    private ModInstallRecord Install(string pkg, bool fusion)
    {
        var rec = new ModInstallRecord { GameFolder = Game, Source = "x.oiv" };
        OivInstaller.Apply(pkg, Game, rec, new OivApplyOptions { Layout = OivLayout.Gta4, FusionFix = fusion });
        InstalledModsStore.Add(rec);
        return rec;
    }

    private string Read(string rel) => File.ReadAllText(Path.Combine(Game, rel));

    [Fact]
    public void With_FusionFix_a_game_file_is_written_to_update_and_the_game_file_stays()
    {
        var pkg = Package("<add source=\"x.dat\">common\\data\\x.dat</add>", new() { ["x.dat"] = "modded" });
        var rec = Install(pkg, fusion: true);
        Assert.Equal("vanilla", Read(@"common\data\x.dat"));
        Assert.Equal("modded", Read(@"update\common\data\x.dat"));

        Assert.True(ModUninstaller.Uninstall(rec).Success);
        Assert.False(Directory.Exists(Path.Combine(Game, "update")));
        Assert.Equal("vanilla", Read(@"common\data\x.dat"));
    }

    [Fact]
    public void Without_FusionFix_the_game_file_is_replaced_and_put_back_on_removal()
    {
        var pkg = Package("<add source=\"x.dat\">common\\data\\x.dat</add>", new() { ["x.dat"] = "modded" });
        var rec = Install(pkg, fusion: false);
        Assert.Equal("modded", Read(@"common\data\x.dat"));
        Assert.False(Directory.Exists(Path.Combine(Game, "update")));

        Assert.True(ModUninstaller.Uninstall(rec).Success);
        Assert.Equal("vanilla", Read(@"common\data\x.dat"));
    }

    [Fact]
    public void With_FusionFix_a_text_edit_is_made_on_a_copy_under_update()
    {
        var pkg = Package("<text path=\"common\\data\\handling.dat\"><add>NEW 999</add><replace line=\"ADDER 1800\">ADDER 2000</replace></text>", new());
        var rec = Install(pkg, fusion: true);
        Assert.Equal("ADDER 1800\nZENTORNO 1500\n", Read(@"common\data\handling.dat")); // the game's file is untouched
        string edited = Read(@"update\common\data\handling.dat");
        Assert.Contains("ADDER 2000", edited);
        Assert.Contains("NEW 999", edited);
        Assert.Contains("ZENTORNO 1500", edited);

        Assert.True(ModUninstaller.Uninstall(rec).Success);
        Assert.False(File.Exists(Path.Combine(Game, "update", "common", "data", "handling.dat")));
        Assert.Equal("ADDER 1800\nZENTORNO 1500\n", Read(@"common\data\handling.dat"));
    }

    [Fact]
    public void Without_FusionFix_a_text_edit_is_made_in_place_and_undone()
    {
        var pkg = Package("<text path=\"common\\data\\handling.dat\"><replace line=\"ADDER 1800\">ADDER 2000</replace></text>", new());
        var rec = Install(pkg, fusion: false);
        Assert.Contains("ADDER 2000", Read(@"common\data\handling.dat"));
        Assert.True(ModUninstaller.Uninstall(rec).Success);
        Assert.Equal("ADDER 1800\nZENTORNO 1500\n", Read(@"common\data\handling.dat"));
    }

    [Fact]
    public void A_package_that_edits_img_archives_is_refused_before_anything_is_changed()
    {
        var pkg = Package("<add source=\"x.dat\">common\\data\\x.dat</add>\n" +
                          "<archive path=\"pc\\models\\cdimages\\vehicles.img\" createIfNotExist=\"False\"><add source=\"a.wft\">a.wft</add></archive>",
            new() { ["x.dat"] = "modded", ["a.wft"] = "car" });
        var info = OivInstaller.Inspect(pkg, OivLayout.Gta4, fusionFix: true);
        Assert.Contains(info.Archives, a => a.EndsWith("vehicles.img", StringComparison.OrdinalIgnoreCase));

        var rec = new ModInstallRecord { GameFolder = Game, Source = "x.oiv" };
        var ex = Assert.Throws<ModInstallException>(() => OivInstaller.Apply(pkg, Game, rec, new OivApplyOptions { Layout = OivLayout.Gta4, FusionFix = true }));
        Assert.Equal(ModInstallException.Unsupported, ex.Code);
        Assert.Equal("vanilla", Read(@"common\data\x.dat"));
        Assert.False(Directory.Exists(Path.Combine(Game, "update")));
        Assert.Empty(rec.Files);
    }

    [Fact]
    public void A_package_is_for_one_game_only()
    {
        var gta5 = Package("<add source=\"x.dat\">x.dat</add>", new() { ["x.dat"] = "1" }, target: "Five");
        var gta4 = Package("<add source=\"x.dat\">x.dat</add>", new() { ["x.dat"] = "1" }, target: "IV");
        var rec = new ModInstallRecord { GameFolder = Game };
        Assert.Throws<ModInstallException>(() => OivInstaller.Apply(gta5, Game, rec, new OivApplyOptions { Layout = OivLayout.Gta4 }));
        Assert.Throws<ModInstallException>(() => OivInstaller.Apply(gta4, Game, new ModInstallRecord { GameFolder = Game }));
        OivInstaller.Apply(gta4, Game, new ModInstallRecord { GameFolder = Game }, new OivApplyOptions { Layout = OivLayout.Gta4 });
    }

    [Fact]
    public void Plugins_go_where_the_game_reads_them()
    {
        var pkg = Package("<add source=\"p.asi\">plugins\\p.asi</add><add source=\"p.ini\">plugins\\p.ini</add>",
            new() { ["p.asi"] = "asi", ["p.ini"] = "ini" });
        var with = Install(pkg, fusion: true);
        Assert.Equal("asi", Read(@"plugins\p.asi"));
        Assert.True(ModUninstaller.Uninstall(with).Success);

        var without = Install(pkg, fusion: false);
        Assert.Equal("asi", Read("p.asi"));
        Assert.Equal("ini", Read("p.ini"));
        Assert.False(Directory.Exists(Path.Combine(Game, "plugins")));
        Assert.True(ModUninstaller.Uninstall(without).Success);
        Assert.False(File.Exists(Path.Combine(Game, "p.asi")));
    }

    [Theory]
    [InlineData(@"common\data\x.dat", true, @"update\common\data\x.dat")]
    [InlineData(@"pc\data\x.dat", true, @"update\pc\data\x.dat")]
    [InlineData(@"TLAD\common\data\x.dat", true, @"update\TLAD\common\data\x.dat")]
    [InlineData(@"common\data\x.dat", false, @"common\data\x.dat")]
    [InlineData(@"plugins\a.asi", false, "a.asi")]
    [InlineData(@"plugins\a.asi", true, @"plugins\a.asi")]
    [InlineData(@"update\a\b.img", true, @"update\a\b.img")]
    [InlineData(@"scripts\s.dll", false, @"scripts\s.dll")]
    [InlineData("ScriptHook.dll", true, "ScriptHook.dll")]
    public void Where_a_package_path_lands(string path, bool fusion, string expected)
        => Assert.Equal(expected, OivInstaller.Gta4Relative(path, fusion));
}

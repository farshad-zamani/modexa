using System.IO;
using System.Security.Cryptography;
using System.Text;
using Modexa.Core.Engine;
using Modexa.Core.Img;
using Modexa.Core.Install;
using Modexa.Core.Prepare;
using Xunit;

namespace Modexa.Core.Tests;

/// <summary>GTA IV game archives (IMG v3): reading, adding/replacing files, the encrypted table, and installing a mod into one under update\.</summary>
public class ImgTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "imgtests_" + Guid.NewGuid().ToString("N"));
    private string Game => Path.Combine(_root, "game");
    private string Mod => Path.Combine(_root, "mod");

    public ImgTests()
    {
        Directory.CreateDirectory(Game);
        Directory.CreateDirectory(Mod);
    }

    public void Dispose()
    {
        foreach (var r in InstalledModsStore.ForFolder(Game)) InstalledModsStore.Remove(r.Id);
        try { Directory.Delete(_root, true); } catch { }
    }

    // ---- a small archive built by the book ------------------------------------------------------------

    /// <summary>A resource file: the 12-byte header (RSC, version 5, type, flags) and a body.</summary>
    private static byte[] Resource(uint type, uint flags, string body)
    {
        var b = Encoding.ASCII.GetBytes(body);
        var d = new byte[12 + b.Length];
        BitConverter.GetBytes(0x05435352u).CopyTo(d, 0);
        BitConverter.GetBytes(type).CopyTo(d, 4);
        BitConverter.GetBytes(flags).CopyTo(d, 8);
        b.CopyTo(d, 12);
        return d;
    }

    private static byte[] Build(IReadOnlyList<(string Name, byte[] Data, bool Resource)> files, byte[]? key = null, int rounds = 16)
    {
        var names = new MemoryStream();
        foreach (var f in files) { names.Write(Encoding.ASCII.GetBytes(f.Name)); names.WriteByte(0); }
        int tableSize = files.Count * 16 + (int)names.Length;
        int dataStart = (0x14 + tableSize + 2047) / 2048 * 2048;
        var table = new byte[(0x14 + tableSize + 15) / 16 * 16];
        BitConverter.GetBytes(0xA94E2A52u).CopyTo(table, 0);
        BitConverter.GetBytes(3u).CopyTo(table, 4);
        BitConverter.GetBytes((uint)files.Count).CopyTo(table, 8);
        BitConverter.GetBytes((uint)tableSize).CopyTo(table, 12);
        BitConverter.GetBytes((ushort)16).CopyTo(table, 16);
        long at = dataStart;
        for (int i = 0; i < files.Count; i++)
        {
            var (_, data, res) = files[i];
            int blocks = (data.Length + 2047) / 2048;
            int o = 0x14 + i * 16;
            BitConverter.GetBytes(res ? BitConverter.ToUInt32(data, 8) : (uint)data.Length).CopyTo(table, o);
            BitConverter.GetBytes(res ? BitConverter.ToUInt32(data, 4) : 0u).CopyTo(table, o + 4);
            BitConverter.GetBytes((uint)(at / 2048)).CopyTo(table, o + 8);
            BitConverter.GetBytes((ushort)blocks).CopyTo(table, o + 12);
            BitConverter.GetBytes((ushort)((res ? 0x2000 : 0) | (blocks * 2048 - data.Length))).CopyTo(table, o + 14);
            at += (long)blocks * 2048;
        }
        names.ToArray().CopyTo(table, 0x14 + files.Count * 16);
        if (key != null) table = ImgArchive.Crypt(table, key, rounds, decrypt: false);
        var ms = new MemoryStream();
        ms.Write(table);
        ms.Write(new byte[dataStart - table.Length]);
        foreach (var (_, data, _) in files)
        {
            ms.Write(data);
            ms.Write(new byte[(data.Length + 2047) / 2048 * 2048 - data.Length]);
        }
        return ms.ToArray();
    }

    private string Img(string rel, byte[] bytes)
    {
        string p = Path.Combine(Game, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    private static (string, byte[], bool)[] Vehicles() => new[]
    {
        ("adder.wft", Resource(0x70, 0x2001, "ORIGINAL ADDER"), true),
        ("adder.wtd", Resource(8, 0x1002, "ORIGINAL TEXTURES"), true),
        ("handling.cfg", Encoding.ASCII.GetBytes("plain file"), false)
    };

    // ---- the format ------------------------------------------------------------------------------------

    [Fact]
    public void A_plain_archive_is_read_with_its_names_sizes_and_kinds()
    {
        string path = Img("pc/models/cdimages/vehicles.img", Build(Vehicles()));
        Assert.True(ImgArchive.IsPlain(path));
        var img = ImgArchive.Open(path);
        Assert.Equal(new[] { "adder.wft", "adder.wtd", "handling.cfg" }, img.Entries.Select(e => e.Name));
        Assert.True(img.Find("ADDER.WFT")!.IsResource);
        Assert.False(img.Find("handling.cfg")!.IsResource);
        Assert.Equal("plain file", Encoding.ASCII.GetString(img.Read(img.Find("handling.cfg")!)));
        Assert.Equal(Vehicles()[0].Item2, img.Read(img.Find("adder.wft")!));
    }

    [Fact]
    public void Adding_and_replacing_files_keeps_the_rest_byte_for_byte()
    {
        string path = Img("v.img", Build(Vehicles()));
        string newCar = Path.Combine(Mod, "zentorno.wft");
        File.WriteAllBytes(newCar, Resource(0x70, 0x2005, "NEW CAR"));
        string newTex = Path.Combine(Mod, "adder.wtd");
        File.WriteAllBytes(newTex, Resource(8, 0x1003, "BETTER TEXTURES"));

        var img = ImgArchive.Open(path);
        img.SetFile("zentorno.wft", newCar);
        img.SetFile("adder.wtd", newTex);
        img.Save(path);

        var back = ImgArchive.Open(path);
        Assert.Equal(new[] { "adder.wft", "adder.wtd", "handling.cfg", "zentorno.wft" }, back.Entries.Select(e => e.Name));
        Assert.Equal(Vehicles()[0].Item2, back.Read(back.Find("adder.wft")!)); // untouched
        Assert.Equal("plain file", Encoding.ASCII.GetString(back.Read(back.Find("handling.cfg")!)));
        Assert.Equal(File.ReadAllBytes(newCar), back.Read(back.Find("zentorno.wft")!));
        Assert.Equal(File.ReadAllBytes(newTex), back.Read(back.Find("adder.wtd")!));
        // The table fields of a resource come from its own header.
        Assert.True(back.Find("zentorno.wft")!.IsResource);
        Assert.Equal(0, new FileInfo(path).Length % 2048); // every file sits on whole blocks
    }

    [Fact]
    public void A_file_that_is_not_a_resource_can_not_replace_a_resource()
    {
        string path = Img("v.img", Build(Vehicles()));
        string junk = Path.Combine(Mod, "adder.wft");
        File.WriteAllText(junk, "not a resource at all");
        var img = ImgArchive.Open(path);
        Assert.Throws<ImgException>(() => img.SetFile("adder.wft", junk));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(1)]
    public void An_encrypted_table_is_opened_with_the_key_and_stays_encrypted(int rounds)
    {
        var key = RandomNumberGenerator.GetBytes(32);
        string path = Img("enc.img", Build(Vehicles(), key, rounds));
        Assert.False(ImgArchive.IsPlain(path));
        Assert.Throws<ImgKeyException>(() => ImgArchive.Open(path));
        Assert.Throws<ImgKeyException>(() => ImgArchive.Open(path, RandomNumberGenerator.GetBytes(32)));

        var img = ImgArchive.Open(path, key);
        Assert.True(img.IsEncrypted);
        Assert.Equal(3, img.Entries.Count);
        img.SetBytes("new.cfg", Encoding.ASCII.GetBytes("hello"));
        img.Save(path);

        Assert.False(ImgArchive.IsPlain(path)); // still encrypted
        var back = ImgArchive.Open(path, key);
        Assert.Equal("hello", Encoding.ASCII.GetString(back.Read(back.Find("new.cfg")!)));
        Assert.Equal(Vehicles()[0].Item2, back.Read(back.Find("adder.wft")!));
    }

    [Fact]
    public void The_key_is_found_in_the_games_program_by_trying_what_looks_like_a_key()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        string path = Img("enc.img", Build(Vehicles(), key));
        var head = ImgArchive.ReadHead(path)!;
        foreach (int at in new[] { 123_456 * 4, 654_321 * 4 + 1 }) // aligned, and not aligned
        {
            var program = RandomNumberGenerator.GetBytes(3_000_000);
            key.CopyTo(program, at);
            Assert.Equal(key, Gta4ImgKeys.Scan(program, head));
        }
        Assert.Null(Gta4ImgKeys.Scan(RandomNumberGenerator.GetBytes(600_000), head)); // not in this program
    }

    // ---- installing into an archive --------------------------------------------------------------------

    private void WithFusionFix()
    {
        Directory.CreateDirectory(Path.Combine(Game, "plugins"));
        File.WriteAllText(Path.Combine(Game, "plugins", "GTAIV.EFLC.FusionFix.asi"), "");
    }

    private void ModFile(string rel, byte[] data)
    {
        string p = Path.Combine(Mod, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, data);
    }

    private ModInstallRecord Install(string mod, GameModItem item)
    {
        item.SourceName = mod;
        var rec = Gta4Mods.Install(item, Game);
        InstalledModsStore.Add(rec);
        return rec;
    }

    [Fact]
    public void A_folder_named_like_an_archive_puts_its_files_into_that_archive_on_a_copy_under_update()
    {
        WithFusionFix();
        string original = Img(@"pc\models\cdimages\vehicles.img", Build(Vehicles()));
        byte[] before = File.ReadAllBytes(original);
        ModFile(@"Pack\pc\models\cdimages\vehicles.img\zentorno.wft", Resource(0x70, 0x2005, "NEW CAR"));
        ModFile(@"Pack\pc\models\cdimages\vehicles.img\adder.wtd", Resource(8, 0x1003, "BETTER TEXTURES"));
        ModFile(@"Pack\readme.txt", Encoding.ASCII.GetBytes("read me"));

        var item = Assert.Single(Gta4Mods.Plan(Mod, "Cars", fusionFix: true).Items);
        Assert.Equal(@"pc\models\cdimages\vehicles.img", item.Archive);
        Assert.False(item.Refused);
        Assert.True(item.CanPlace);
        Assert.Equal("IMG", item.Badge);

        var rec = Install("cars.zip", item);
        Assert.Equal(before, File.ReadAllBytes(original)); // the game's own archive is never touched
        string copy = Path.Combine(Game, @"update\pc\models\cdimages\vehicles.img");
        var img = ImgArchive.Open(copy);
        Assert.NotNull(img.Find("zentorno.wft"));
        Assert.Equal(File.ReadAllBytes(Path.Combine(Mod, @"Pack\pc\models\cdimages\vehicles.img\adder.wtd")), img.Read(img.Find("adder.wtd")!));

        Assert.True(ModUninstaller.Uninstall(rec).Success);
        Assert.False(File.Exists(copy)); // a copy only this mod used goes
        Assert.False(Directory.Exists(Path.Combine(Game, "update")));
        Assert.Equal(before, File.ReadAllBytes(original));
    }

    [Fact]
    public void Without_FusionFix_a_mod_for_an_archive_is_refused()
    {
        Img(@"pc\models\cdimages\vehicles.img", Build(Vehicles()));
        ModFile(@"Pack\pc\models\cdimages\vehicles.img\zentorno.wft", Resource(0x70, 0x2005, "NEW CAR"));
        var item = Assert.Single(Gta4Mods.Plan(Mod, "Cars", fusionFix: false).Items);
        Assert.True(item.Refused);
        Assert.Throws<ModInstallException>(() => Gta4Mods.Install(item, Game));
    }

    [Fact]
    public void Files_for_an_archive_with_no_folder_name_wait_for_the_user_who_picks_the_archive()
    {
        WithFusionFix();
        Img(@"pc\data\cdimages\gtxd.img", Build(Vehicles()));
        ModFile(@"Textures\adder.wtd", Resource(8, 0x1003, "NEW SKIN"));
        ModFile(@"Textures\new.wtd", Resource(8, 0x1004, "EXTRA"));

        var item = Assert.Single(Gta4Mods.Plan(Mod, "Skins", fusionFix: true).Items);
        Assert.True(item.NeedsPlace);
        Assert.True(item.ImgBound);
        Assert.Throws<ModInstallException>(() => Gta4Mods.Install(item, Game)); // not without a place

        item.SourceName = "skins.zip";
        var rec = Gta4Mods.InstallAt(item, @"pc\data\cdimages\gtxd.img", Game);
        InstalledModsStore.Add(rec);
        var img = ImgArchive.Open(Path.Combine(Game, @"update\pc\data\cdimages\gtxd.img"));
        Assert.Equal(new[] { "adder.wft", "adder.wtd", "handling.cfg", "new.wtd" }, img.Entries.Select(e => e.Name).OrderBy(n => n));
        Assert.True(ModUninstaller.Uninstall(rec).Success);
        Assert.False(Directory.Exists(Path.Combine(Game, "update")));
    }

    [Fact]
    public void An_archive_already_under_update_is_changed_where_it_is_and_only_the_mods_files_are_put_back()
    {
        WithFusionFix();
        string path = Img(@"update\GTAIV.EFLC.FusionFix\IV\GTAIV.FusionFix.img", Build(Vehicles()));
        byte[] before = File.ReadAllBytes(path);
        ModFile(@"Skins\adder.wtd", Resource(8, 0x1003, "NEW SKIN"));
        ModFile(@"Skins\added.wtd", Resource(8, 0x1004, "EXTRA"));
        var item = Assert.Single(Gta4Mods.Plan(Mod, "Skins", true).Items);
        item.SourceName = "s.zip";
        var rec = Gta4Mods.InstallAt(item, @"update\GTAIV.EFLC.FusionFix\IV\GTAIV.FusionFix.img", Game);
        InstalledModsStore.Add(rec);
        Assert.Contains("added.wtd", ImgArchive.Open(path).Entries.Select(e => e.Name));

        Assert.True(ModUninstaller.Uninstall(rec).Success);
        var back = ImgArchive.Open(path);
        Assert.Equal(new[] { "adder.wft", "adder.wtd", "handling.cfg" }, back.Entries.Select(e => e.Name));
        Assert.Equal(Vehicles()[1].Item2, back.Read(back.Find("adder.wtd")!)); // the replaced file is back as it was
        Assert.True(File.Exists(path)); // an archive that was there before stays
    }

    [Fact]
    public void Two_mods_in_one_archive_can_be_removed_in_any_order()
    {
        WithFusionFix();
        string original = Img(@"pc\models\cdimages\vehicles.img", Build(Vehicles()));
        byte[] before = File.ReadAllBytes(original);
        string copy = Path.Combine(Game, @"update\pc\models\cdimages\vehicles.img");

        foreach (bool firstLeavesFirst in new[] { true, false })
        {
            ModFile(@"A\pc\models\cdimages\vehicles.img\a.wft", Resource(0x70, 0x2005, "CAR A"));
            ModFile(@"A\pc\models\cdimages\vehicles.img\adder.wtd", Resource(8, 0x1003, "A SKIN"));
            string modA = Path.Combine(Mod, "A");
            var a = Install("a.zip", Assert.Single(Gta4Mods.Plan(modA, "A", true).Items));
            ModFile(@"B\pc\models\cdimages\vehicles.img\b.wft", Resource(0x70, 0x2005, "CAR B"));
            ModFile(@"B\pc\models\cdimages\vehicles.img\adder.wtd", Resource(8, 0x1004, "B SKIN"));
            string modB = Path.Combine(Mod, "B");
            var b = Install("b.zip", Assert.Single(Gta4Mods.Plan(modB, "B", true).Items));
            Assert.Equal(5, ImgArchive.Open(copy).Entries.Count);

            var (first, second) = firstLeavesFirst ? (a, b) : (b, a);
            Assert.True(ModUninstaller.Uninstall(first).Success);
            var middle = ImgArchive.Open(copy);
            Assert.Null(middle.Find(firstLeavesFirst ? "a.wft" : "b.wft")); // its own car is gone
            Assert.NotNull(middle.Find(firstLeavesFirst ? "b.wft" : "a.wft")); // the other mod's car stays

            Assert.True(ModUninstaller.Uninstall(second).Success);
            Assert.False(File.Exists(copy)); // the last one out takes the copy away
            Assert.Equal(before, File.ReadAllBytes(original));
            Directory.Delete(modA, true);
            Directory.Delete(modB, true);
        }
    }

    [Fact]
    public void Two_files_with_one_name_are_refused_before_anything_changes()
    {
        WithFusionFix();
        Img(@"pc\models\cdimages\vehicles.img", Build(Vehicles()));
        ModFile(@"X\Cars\a\car.wft", Resource(0x70, 1, "1"));
        ModFile(@"X\Cars\b\car.wft", Resource(0x70, 1, "2"));
        ModFile(@"X\skin.wtd", Resource(8, 1, "3"));
        var item = Gta4Mods.Plan(Mod, "X", true).Items.Single(i => i.Title.EndsWith("Cars"));
        Assert.True(item.NeedsPlace);
        item.SourceName = "x.zip";
        var ex = Assert.Throws<ModInstallException>(() => Gta4Mods.InstallAt(item, @"pc\models\cdimages\vehicles.img", Game));
        Assert.Contains("car.wft", ex.Message);
        Assert.False(Directory.Exists(Path.Combine(Game, "update")));
    }
}

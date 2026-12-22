using System.IO;
using System.Text.Json;
using Modexa.Core.Format;
using Modexa.Core.Install;
using Xunit;

namespace Modexa.Core.Tests;

/// <summary>Each game folder keeps its own mod list, so copies and restored backups stay manageable.</summary>
public class GameStateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mxstate_" + Guid.NewGuid().ToString("N"));
    private string Game => Path.Combine(_root, "game");

    public GameStateTests()
    {
        Directory.CreateDirectory(Game);
        Write(Game, @"data\handling.meta", "original");
        Write(Game, "GTA5.exe", "exe");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void A_copy_of_the_game_folder_brings_its_mods_and_they_can_be_removed_there()
    {
        var mod = Install(Game, "one", (@"data\handling.meta", "changed"), ("one.asi", "asi"));
        string copy = Path.Combine(_root, "somewhere else", "GTA V");
        CopyTree(Game, copy);

        var there = Assert.Single(InstalledModsStore.ForFolder(copy));
        Assert.Equal(mod.Id, there.Id);
        Assert.Equal(GameState.Root(copy), there.GameFolder);
        Assert.StartsWith(GameState.Dir(copy), there.Files.Single(f => f.OriginalBackup != null).OriginalBackup);

        Assert.True(ModUninstaller.Uninstall(there).Success);
        Assert.Equal("original", Read(copy, @"data\handling.meta"));
        Assert.False(File.Exists(Path.Combine(copy, "one.asi")));
        Assert.Empty(InstalledModsStore.ForFolder(copy));
        // The first folder is left as it was.
        Assert.Equal("changed", Read(Game, @"data\handling.meta"));
        Assert.Single(InstalledModsStore.ForFolder(Game));
    }

    [Fact]
    public void Restoring_a_backup_brings_back_the_list_of_that_time()
    {
        var first = Install(Game, "first", ("first.asi", "1"));
        string backup = Path.Combine(_root, "backup");
        CopyTree(Game, backup);
        Install(Game, "second", (@"data\handling.meta", "second"));
        Assert.Equal(2, InstalledModsStore.ForFolder(Game).Count);

        // What a backup tool does: the folder is replaced by the saved one, at the same path.
        Directory.Delete(Game, true);
        CopyTree(backup, Game);

        Assert.Equal(first.Id, Assert.Single(InstalledModsStore.ForFolder(Game)).Id);
        Assert.Equal("original", Read(Game, @"data\handling.meta"));
        Assert.True(ModUninstaller.Uninstall(InstalledModsStore.ForFolder(Game)[0]).Success);
        Assert.False(File.Exists(Path.Combine(Game, "first.asi")));
    }

    [Fact]
    public void Nothing_in_the_saved_list_holds_the_folder_s_own_path()
    {
        Install(Game, "one", (@"data\handling.meta", "changed"));
        string json = File.ReadAllText(GameState.FilePath(Game));
        Assert.DoesNotContain("mxstate_", json);
        Assert.Contains("%Game%", json);
    }

    [Fact]
    public void A_disabled_mod_and_its_kept_file_travel_with_the_folder()
    {
        string source = Path.Combine(_root, "Pack.oiv");
        File.WriteAllText(source, "package");
        var off = new DisabledMod { Name = "Pack", GameFolder = Game, Source = "Pack.oiv", OriginalPath = source };
        off.KeptPath = DisabledModsStore.Keep(Game, off.Id, source);
        DisabledModsStore.Add(off);
        Assert.NotNull(off.KeptPath);
        File.Delete(source);

        string copy = Path.Combine(_root, "copy");
        CopyTree(Game, copy);
        var there = Assert.Single(DisabledModsStore.ForFolder(copy));
        Assert.StartsWith(GameState.Dir(copy), there.AvailablePath());
        Assert.Equal("package", File.ReadAllText(there.AvailablePath()!));
    }

    [Fact]
    public void Mods_installed_before_move_into_their_game_folder()
    {
        var record = new ModInstallRecord { Name = "old", ModType = MxaModType.Loose, GameFolder = Game, Source = "old.zip" };
        string oldBackups = Path.Combine(AppPaths.BackupsDir, "mods", record.Id);
        Directory.CreateDirectory(oldBackups);
        File.WriteAllText(Path.Combine(oldBackups, "a.bak"), "original");
        record.Files.Add(new InstalledFile { Dest = @"data\handling.meta", OriginalBackup = Path.Combine(oldBackups, "a.bak") });
        Write(Game, @"data\handling.meta", "changed");
        record.Files[0].WrittenStamp = FileStamp.Of(Path.Combine(Game, @"data\handling.meta"));
        Directory.CreateDirectory(AppPaths.DataDir);
        File.WriteAllText(AppPaths.InstalledModsFile, JsonSerializer.Serialize(new[] { record }));

        var moved = Assert.Single(InstalledModsStore.ForFolder(Game));

        Assert.StartsWith(GameState.Dir(Game), moved.Files[0].OriginalBackup);
        Assert.False(Directory.Exists(oldBackups));
        Assert.False(File.Exists(AppPaths.InstalledModsFile));
        Assert.True(ModUninstaller.Uninstall(moved).Success);
        Assert.Equal("original", Read(Game, @"data\handling.meta"));
    }

    [Fact]
    public void A_damaged_list_is_put_aside_and_not_overwritten()
    {
        Install(Game, "one", ("one.asi", "1"));
        File.WriteAllText(GameState.FilePath(Game), "{ broken");
        Assert.Empty(InstalledModsStore.ForFolder(Game));
        Assert.False(GameState.HasReadableList(Game));
        Assert.Equal("{ broken", File.ReadAllText(GameState.FilePath(Game))); // reading never changes it

        Install(Game, "two", ("two.asi", "2"));
        Assert.Single(InstalledModsStore.ForFolder(Game));
        var kept = Assert.Single(Directory.GetFiles(GameState.Dir(Game), "mods.json.damaged-*"));
        Assert.Equal("{ broken", File.ReadAllText(kept));
    }

    [Fact]
    public void A_mod_can_not_write_into_the_list_s_folder()
    {
        var record = new ModInstallRecord { Name = "bad", GameFolder = Game };
        Assert.ThrowsAny<Exception>(() => LooseFileInstaller.Track(record, GameState.FolderName + @"\mods.json"));
        Assert.ThrowsAny<Exception>(() => LooseFileInstaller.Track(record, @"data\..\modstate\originals\x.bak"));
        Assert.Empty(record.Files);
    }

    [Fact]
    public void The_signature_changes_with_the_list_and_the_programs_only()
    {
        string start = GameState.Signature(Game);
        Write(Game, @"data\handling.meta", "something else entirely");
        Assert.Equal(start, GameState.Signature(Game));

        Install(Game, "one", ("readme.txt", "1"));
        string listed = GameState.Signature(Game);
        Assert.NotEqual(start, listed);

        Write(Game, "GTA5.exe", "a game update");
        Assert.NotEqual(listed, GameState.Signature(Game));
        Assert.Equal("gone", GameState.Signature(Path.Combine(_root, "nowhere")));
    }

    private static ModInstallRecord Install(string game, string name, params (string Dest, string Text)[] files)
    {
        string source = Path.Combine(Path.GetTempPath(), "mxsrc_" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var (dest, text) in files) Write(source, dest, text);
            var record = LooseFileInstaller.InstallFolder(source, game, "GtaV", name);
            InstalledModsStore.Add(record);
            return record;
        }
        finally { try { Directory.Delete(source, true); } catch { } }
    }

    private static void Write(string root, string rel, string text)
    {
        string full = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private static string Read(string root, string rel) => File.ReadAllText(Path.Combine(root, rel));

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            File.Copy(file, target, true);
            File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(file));
        }
    }
}

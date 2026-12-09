using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Modexa.Core.Games;
using Modexa.Core.Install;
using Modexa.Core.Prepare;
using Xunit;

namespace Modexa.Core.Tests;

/// <summary>
/// A Mod Runner pack can change on the server while its name and its version stay the same: the installed step then offers an update.
/// </summary>
public class RunnerUpdateTests : IDisposable
{
    /// <summary>A tiny local web server that answers every request (a HEAD, in practice) with the given pack headers.</summary>
    private sealed class PackServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        public string Etag { get; set; }
        public long Length { get; set; }
        /// <summary>The pack's date; a replaced file has another one (a matching date alone keeps two ETags "the same": CDNs vary ETags).</summary>
        public string Modified { get; set; } = OldDate;
        public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/Mod-Runner-Pack.rar";

        public PackServer(string etag, long length)
        {
            Etag = etag;
            Length = length;
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (!_stop.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
                    catch { return; }
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            var stream = client.GetStream();
                            var buf = new byte[4096];
                            await stream.ReadAsync(buf);
                            string head = $"HTTP/1.1 200 OK\r\nContent-Length: {Length}\r\nETag: \"{Etag}\"\r\nLast-Modified: {Modified}\r\nConnection: close\r\n\r\n";
                            await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
                        }
                    });
                }
            });
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }
    }

    private const string OldDate = "Mon, 09 Sep 2024 11:37:00 GMT";
    private const string NewDate = "Tue, 01 Dec 2026 10:00:00 GMT";

    private static string Stamp(string url, long length, string etag)
        => $"{{\"Url\":\"{url}\",\"Length\":{length},\"ETag\":\"\\\"{etag}\\\"\",\"LastModified\":\"{OldDate}\"}}";

    private readonly string _game = Path.Combine(Path.GetTempPath(), "runnerupd_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        foreach (var r in InstalledModsStore.ForFolder(_game)) InstalledModsStore.Remove(r.Id);
        try { Directory.Delete(_game, true); } catch { }
    }

    [Fact]
    public async Task The_same_pack_on_the_server_is_not_a_change()
    {
        using var server = new PackServer("abc", 1000);
        Assert.False(await BundleCache.ChangedSinceAsync(new BundleEntry { Url = server.Url }, Stamp(server.Url, 1000, "abc")));
    }

    [Fact]
    public async Task Another_file_on_the_server_is_a_change_whatever_its_name()
    {
        using var server = new PackServer("def", 1000) { Modified = NewDate };
        Assert.True(await BundleCache.ChangedSinceAsync(new BundleEntry { Url = server.Url }, Stamp(server.Url, 1000, "abc")));
        server.Etag = "abc";
        server.Modified = OldDate;
        server.Length = 2048; // a different size is always another pack
        Assert.True(await BundleCache.ChangedSinceAsync(new BundleEntry { Url = server.Url }, Stamp(server.Url, 1000, "abc")));
    }

    [Fact]
    public async Task Nothing_is_a_change_without_a_record_or_a_server()
    {
        using var server = new PackServer("abc", 1000);
        Assert.False(await BundleCache.ChangedSinceAsync(new BundleEntry { Url = server.Url }, null));
        Assert.False(await BundleCache.ChangedSinceAsync(new BundleEntry { Url = "http://127.0.0.1:1/x.rar" }, Stamp("http://127.0.0.1:1/x.rar", 1, "a")));
        // The manifest points to another pack than the installed one: that is a change.
        Assert.True(await BundleCache.ChangedSinceAsync(new BundleEntry { Url = server.Url }, Stamp("http://example.invalid/old.rar", 1000, "abc")));
    }

    private static PrepareManifest ManifestFor(GameId game, PrepareStep step, string url) => new()
    {
        Steps = { new StepEntry { Step = step, Game = game, Bundles = { new BundleEntry { Url = url, Maps = { new BundleMap { From = "x/", To = "" } } } } } }
    };

    [Theory]
    [InlineData(GameId.Cyberpunk2077, PrepareStep.ModRunner)]
    [InlineData(GameId.RedDeadRedemption2, PrepareStep.ModRunner)]
    [InlineData(GameId.GtaIV, PrepareStep.ScriptHook)]
    [InlineData(GameId.GtaIV, PrepareStep.FusionFix)]
    public async Task An_installed_runner_offers_an_update_when_its_pack_changed_and_not_otherwise(GameId game, PrepareStep step)
    {
        using var server = new PackServer("v1", 5000);
        var manifest = ManifestFor(game, step, server.Url);
        var record = new ModInstallRecord { Name = "Runner", GameFolder = _game, Setup = step, PackStamp = Stamp(server.Url, 5000, "v1") };

        Assert.Equal(StepUpdateState.None, await PrepareUpdates.CheckAsync(manifest, game, GameEdition.Unknown, 0, record));

        server.Etag = "v2"; // the content changed, the version of the game and of the pack's folder did not
        server.Modified = NewDate;
        Assert.Equal(StepUpdateState.Available, await PrepareUpdates.CheckAsync(manifest, game, GameEdition.Unknown, 0, record, versionToken: "2.5"));
    }

    [Fact]
    public async Task A_step_installed_before_the_packs_state_was_kept_starts_counting_from_now()
    {
        using var server = new PackServer("v1", 5000);
        var manifest = ManifestFor(GameId.Cyberpunk2077, PrepareStep.ModRunner, server.Url);
        var record = new ModInstallRecord { Name = "Runner", GameFolder = _game, Setup = PrepareStep.ModRunner };
        Assert.Equal(StepUpdateState.None, await PrepareUpdates.CheckAsync(manifest, GameId.Cyberpunk2077, GameEdition.Unknown, 0, record, versionToken: "2.5"));
    }

    // ---- Cyberpunk 2077: the key bindings go with the Mod Runner -------------------------------------

    private const string Bindings = @"bin\x64\plugins\cyber_engine_tweaks\bindings.json";

    private ModInstallRecord Cet(PrepareStep? setup, string game = "Cp2077")
    {
        Directory.CreateDirectory(_game);
        string src = Path.Combine(_game, "src.dll");
        File.WriteAllText(src, "x");
        var rec = new ModInstallRecord { Name = "CET", Game = game, GameFolder = _game, Setup = setup };
        LooseFileInstaller.CopyTracked(rec, src, @"bin\x64\plugins\cyber_engine_tweaks\cet.dll");
        InstalledModsStore.Add(rec);
        // Cyber Engine Tweaks writes the player's key bindings while the game runs.
        File.WriteAllText(Path.Combine(_game, Bindings), "{}");
        return rec;
    }

    [Fact]
    public void Removing_the_Cyberpunk_Mod_Runner_also_removes_the_key_bindings_file()
    {
        var rec = Cet(PrepareStep.ModRunner);
        var result = ModUninstaller.Uninstall(rec);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.False(File.Exists(Path.Combine(_game, Bindings)));
        Assert.False(Directory.Exists(Path.Combine(_game, "bin"))); // nothing is left behind it
    }

    [Fact]
    public void Removing_an_ordinary_mod_or_another_games_runner_keeps_the_bindings()
    {
        var mod = Cet(setup: null);
        Assert.True(ModUninstaller.Uninstall(mod).Success);
        Assert.True(File.Exists(Path.Combine(_game, Bindings)));

        var other = Cet(PrepareStep.ModRunner, game: "Rdr2");
        Assert.True(ModUninstaller.Uninstall(other).Success);
        Assert.True(File.Exists(Path.Combine(_game, Bindings)));
    }

    [Fact]
    public void Removing_the_Mod_Runner_without_any_bindings_file_is_fine()
    {
        var rec = Cet(PrepareStep.ModRunner);
        File.Delete(Path.Combine(_game, Bindings));
        Assert.True(ModUninstaller.Uninstall(rec).Success);
    }

    // ---- the home grid and the suggested mods ----------------------------------------------------

    [Fact]
    public void Only_GTA_V_IV_Cyberpunk_and_RDR2_are_offered_the_rest_is_coming_soon()
    {
        var offered = GameCatalog.All.Where(g => g.Supported).Select(g => g.Id).ToList();
        Assert.Equal(new[] { GameId.GtaV, GameId.GtaVEnhanced, GameId.GtaIV, GameId.Cyberpunk2077, GameId.RedDeadRedemption2 }, offered);
        Assert.False(GameCatalog.Get(GameId.RedDeadRedemption1).Supported);
        Assert.False(GameCatalog.Get(GameId.GtaSanAndreas).Supported);
    }

    [Fact]
    public void The_supported_gta4_prepare_steps_are_core_mods()
    {
        Assert.Equal(new[] { ModKinds.CoreMods }, new ModInstallRecord { Setup = PrepareStep.ScriptHook }.Kinds);
        Assert.Equal(new[] { ModKinds.CoreMods }, new ModInstallRecord { Setup = PrepareStep.FusionFix }.Kinds);
    }
}

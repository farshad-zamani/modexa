using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Modexa.Core.Engine;
using Modexa.Core.Install;
using Modexa.Core.Licensing;
using Modexa.Core.Remote;
using Xunit;

namespace Modexa.Core.Tests;

/// <summary>A module the test assembly stands in for: loadable by <see cref="EngineModule"/> like a real one.</summary>
public sealed class StandInEngine : IModEngine
{
    public int ApiVersion => ModEngineContract.ApiVersion;
    public LicenseTier Flavor => LicenseTier.Plus;
    public ModInstallRecord InstallPackage(string mxaPath, byte[] contentKey, string gameFolder, string game, string workDir, IProgress<EngineProgress>? progress = null) => throw new NotSupportedException();
    public void Uninstall(ModInstallRecord record) { }
    public bool IsAddonReady(string gameFolder) => false;
    public void BeginChanges(string gameFolder) { }
    public void EndChanges(string gameFolder) { }
    public void Removing(ModInstallRecord record) { }
    public InstallHealth CheckHealth(ModInstallRecord record) => InstallHealth.Ok;
    public IReadOnlyList<ProductNotice> CheckLicenses(LicenseCheckRequest request) => Array.Empty<ProductNotice>();
}

/// <summary>The module download: key from the license gate, sealed file from the host, then the checks.</summary>
[Collection("engine-module")]
public class EngineDownloadTests : IDisposable
{
    private const string Licence = "MDXPLS-ABCDEF-GHJKLM-NPQRST-UVWXYZ-CAR206";
    private static readonly byte[] Key = Enumerable.Range(0, 32).Select(i => (byte)(i * 3 + 1)).ToArray();
    private readonly string _version = Endpoints.AppVersion;

    private sealed class Host : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, string Url, string Body)> Calls = new();
        public Func<HttpRequestMessage, string, HttpResponseMessage> Answer = (_, _) => new HttpResponseMessage(HttpStatusCode.NotFound);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request.Method, request.RequestUri!.ToString(), body));
            return Answer(request, body);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, object o)
        => new(code) { Content = new StringContent(JsonSerializer.Serialize(o), Encoding.UTF8, "application/json") };

    private static byte[] TheModule() => File.ReadAllBytes(typeof(StandInEngine).Assembly.Location);

    private Host Serving(byte[] file, object? gate = null)
    {
        var host = new Host();
        host.Answer = (req, _) => req.Method == HttpMethod.Post
            ? Json(HttpStatusCode.OK, gate ?? new { result = "success", key = Convert.ToBase64String(Key) })
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file) };
        EngineModule.HandlerForTests = () => host;
        return host;
    }

    public void Dispose()
    {
        EngineModule.HandlerForTests = null;
        EngineModule.Remove();
    }

    [Fact]
    public async Task Gets_the_key_for_its_version_and_tier_then_opens_the_sealed_file()
    {
        var host = Serving(EngineBlob.Seal(TheModule(), Key, _version, "plus"));

        var engine = await EngineModule.EnsureAsync(Licence, LicenseTier.Plus);

        Assert.Equal(LicenseTier.Plus, engine.Flavor);
        Assert.True(EngineModule.IsInstalled);
        Assert.Equal(2, host.Calls.Count);
        Assert.Equal(HttpMethod.Post, host.Calls[0].Method);                       // the key first, before any bytes
        Assert.Equal(Endpoints.EngineKey, host.Calls[0].Url);
        Assert.Contains("license_key=" + Licence, host.Calls[0].Body);
        Assert.Contains("version=" + _version, host.Calls[0].Body);
        Assert.Contains("tier=plus", host.Calls[0].Body);
        Assert.Contains("device_id=", host.Calls[0].Body);
        Assert.Equal(HttpMethod.Get, host.Calls[1].Method);
        Assert.Equal(Endpoints.EngineFor(LicenseTier.Plus), host.Calls[1].Url);
    }

    [Fact]
    public async Task A_refused_license_stops_before_the_download()
    {
        var host = new Host { Answer = (_, _) => Json(HttpStatusCode.Forbidden, new { result = "error", code = "not_entitled", message = "no" }) };
        EngineModule.HandlerForTests = () => host;

        var ex = await Assert.ThrowsAsync<LicenseGateException>(() => EngineModule.EnsureAsync(Licence, LicenseTier.Plus));
        Assert.Equal(LicenseGateException.NotEntitled, ex.Code);
        Assert.Single(host.Calls);                                                  // the file was never requested
        Assert.False(EngineModule.IsInstalled);
    }

    [Theory]
    [InlineData("refused", LicenseGateException.Refused)]
    [InlineData("app_update", LicenseGateException.AppUpdate)]
    public async Task Gate_codes_reach_the_caller(string code, string expected)
    {
        EngineModule.HandlerForTests = () => new Host { Answer = (_, _) => Json(HttpStatusCode.Forbidden, new { result = "error", code, message = "x" }) };
        var ex = await Assert.ThrowsAsync<LicenseGateException>(() => EngineModule.EnsureAsync(Licence, LicenseTier.Plus));
        Assert.Equal(expected, ex.Code);
    }

    [Fact]
    public async Task A_file_sealed_for_another_version_or_tier_is_not_accepted()
    {
        Serving(EngineBlob.Seal(TheModule(), Key, "0.0.1", "plus"));
        var ex = await Assert.ThrowsAsync<LicenseGateException>(() => EngineModule.EnsureAsync(Licence, LicenseTier.Plus));
        Assert.Equal(LicenseGateException.BadModule, ex.Code);

        Serving(EngineBlob.Seal(TheModule(), Key, _version, "pro"));
        ex = await Assert.ThrowsAsync<LicenseGateException>(() => EngineModule.EnsureAsync(Licence, LicenseTier.Plus));
        Assert.Equal(LicenseGateException.BadModule, ex.Code);
        Assert.False(EngineModule.IsInstalled);
    }

    [Fact]
    public async Task A_wrong_key_a_plain_module_or_noise_is_not_accepted()
    {
        byte[] module = TheModule();
        foreach (var file in new[]
                 {
                     EngineBlob.Seal(module, Enumerable.Repeat((byte)7, 32).ToArray(), _version, "plus"),  // sealed with another key
                     module,                                                                                   // the module itself, not sealed
                     new byte[4096]                                                                            // noise
                 })
        {
            Serving(file);
            var ex = await Assert.ThrowsAsync<LicenseGateException>(() => EngineModule.EnsureAsync(Licence, LicenseTier.Plus));
            Assert.Equal(LicenseGateException.BadModule, ex.Code);
        }
        Assert.False(EngineModule.IsInstalled);
    }

    [Fact]
    public async Task A_missing_file_means_this_version_is_no_longer_offered()
    {
        var host = new Host
        {
            Answer = (req, _) => req.Method == HttpMethod.Post
                ? Json(HttpStatusCode.OK, new { result = "success", key = Convert.ToBase64String(Key) })
                : new HttpResponseMessage(HttpStatusCode.NotFound)
        };
        EngineModule.HandlerForTests = () => host;
        var ex = await Assert.ThrowsAsync<LicenseGateException>(() => EngineModule.EnsureAsync(Licence, LicenseTier.Plus));
        Assert.Equal(LicenseGateException.AppUpdate, ex.Code);
    }

    [Fact]
    public async Task An_unreachable_gate_is_reported_as_a_network_problem()
    {
        EngineModule.HandlerForTests = () => new Host { Answer = (_, _) => throw new HttpRequestException("offline") };
        var ex = await Assert.ThrowsAsync<LicenseGateException>(() => EngineModule.EnsureAsync(Licence, LicenseTier.Plus));
        Assert.Equal(LicenseGateException.Network, ex.Code);
    }
}

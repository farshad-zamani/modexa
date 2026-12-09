using System.Security.Cryptography;
using Modexa.Core.Engine;
using Modexa.Core.Licensing;
using Modexa.Core.Remote;
using Xunit;

namespace Modexa.Core.Tests;

/// <summary>The sealed wrapper the engine modules travel in on the public download host.</summary>
public class EngineBlobTests
{
    private static byte[] Key(byte seed = 7) => Enumerable.Range(0, 32).Select(i => (byte)(i + seed)).ToArray();
    private static byte[] Module()
    {
        var b = new byte[4096];
        RandomNumberGenerator.Fill(b);
        b[0] = 0x4D; b[1] = 0x5A; // looks like a PE
        return b;
    }

    [Fact]
    public void Seal_then_open_returns_the_module()
    {
        var plain = Module();
        var blob = EngineBlob.Seal(plain, Key(), "1.9.0", "pro");
        Assert.Equal(plain, EngineBlob.Open(blob, Key(), "1.9.0", "pro"));
    }

    [Fact]
    public void The_sealed_file_is_noise_with_no_header()
    {
        var plain = new byte[8192];                       // the worst case: highly regular input
        plain[0] = 0x4D; plain[1] = 0x5A;
        var blob = EngineBlob.Seal(plain, Key(), "1.9.0", "plus");

        Assert.Equal(plain.Length + 12 + 16, blob.Length);               // nonce + data + tag, nothing else
        Assert.False(blob[0] == 0x4D && blob[1] == 0x5A);                 // not a PE
        Assert.True(blob.Distinct().Count() > 240);                       // flat byte distribution
        Assert.DoesNotContain(blob.Skip(12).Take(plain.Length).Chunk(64), c => c.All(x => x == 0)); // no plaintext runs show through
    }

    [Fact]
    public void Two_seals_of_the_same_module_differ()
    {
        var plain = Module();
        Assert.NotEqual(EngineBlob.Seal(plain, Key(), "1.9.0", "pro"), EngineBlob.Seal(plain, Key(), "1.9.0", "pro"));
    }

    [Fact]
    public void Wrong_key_version_or_tier_does_not_open()
    {
        var blob = EngineBlob.Seal(Module(), Key(), "1.9.0", "pro");
        Assert.Null(EngineBlob.Open(blob, Key(8), "1.9.0", "pro"));
        Assert.Null(EngineBlob.Open(blob, Key(), "1.9.1", "pro"));
        Assert.Null(EngineBlob.Open(blob, Key(), "1.9.0", "plus"));
    }

    [Fact]
    public void An_altered_or_truncated_file_does_not_open()
    {
        var blob = EngineBlob.Seal(Module(), Key(), "1.9.0", "pro");
        foreach (int at in new[] { 0, 11, 12, blob.Length / 2, blob.Length - 1 })
        {
            var bad = (byte[])blob.Clone();
            bad[at] ^= 1;
            Assert.Null(EngineBlob.Open(bad, Key(), "1.9.0", "pro"));
        }
        Assert.Null(EngineBlob.Open(blob[..^1], Key(), "1.9.0", "pro"));
        Assert.Null(EngineBlob.Open(new byte[10], Key(), "1.9.0", "pro"));
        Assert.Null(EngineBlob.Open(Module(), Key(), "1.9.0", "pro"));    // a plain module is not a sealed one
    }

    [Fact]
    public void A_key_of_the_wrong_size_is_refused()
    {
        Assert.Throws<ArgumentException>(() => EngineBlob.Seal(Module(), new byte[16], "1.9.0", "pro"));
        Assert.Null(EngineBlob.Open(new byte[64], new byte[16], "1.9.0", "pro"));
    }

    [Fact]
    public void Download_address_carries_version_and_tier_but_no_module_name()
    {
        string pro = Endpoints.EngineFor(LicenseTier.Pro), plus = Endpoints.EngineFor(LicenseTier.Plus);
        Assert.EndsWith($"/{Endpoints.AppVersion}/pro/engine.dat", pro);
        Assert.EndsWith($"/{Endpoints.AppVersion}/plus/engine.dat", plus);
        Assert.DoesNotContain(".dll", pro, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("pro", Endpoints.TierName(LicenseTier.Pro));
        Assert.Equal("plus", Endpoints.TierName(LicenseTier.Plus));
    }
}

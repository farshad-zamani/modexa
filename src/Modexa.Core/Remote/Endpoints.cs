using Modexa.Core.Licensing;

namespace Modexa.Core.Remote;

/// <summary>
/// Every server URL the app talks to, in one place.
///
///   * The licensed module is downloaded from static hosting (<see cref="EngineFor"/>) and opened with the key the
///     license server issues for it (<see cref="EngineKey"/>); it is integrity-pinned by SHA-256 (see <see cref="Engine.EngineHashes"/>).
///   * A purchased mod's key comes from <see cref="ContentKey"/> after the buyer's license is verified.
/// </summary>
public static class Endpoints
{
    /// <summary>FSLM license API (activate / verify).</summary>
    public const string LicenseApi = "https://rockstargame.ir/";

    /// <summary>Module downloads (static), one folder per app version: …/modexa/&lt;version&gt;/{plus|pro}/.</summary>
    public const string EngineRoot = "https://dl.wtmod.com/mods/apps/modexa/";

    /// <summary>
    /// The engine of this app version and tier. Every release adds its own folder and older ones stay,
    /// so an app that isn't updated keeps finding the engine it was built with.
    /// </summary>
    public static string EngineFor(LicenseTier tier) => $"{EngineRoot}{AppVersion}/{TierName(tier)}/{EngineFileName}";

    /// <summary>File name of the module on the download host.</summary>
    public const string EngineFileName = "engine.dat";

    /// <summary>"plus" or "pro": the folder / tier label shared by the download URL, the key request and the seal.</summary>
    public static string TierName(LicenseTier tier) => tier == LicenseTier.Pro ? "pro" : "plus";

    /// <summary>"1.7.0" (major.minor.build of this build).</summary>
    public static string AppVersion
    {
        get
        {
            var v = typeof(Endpoints).Assembly.GetName().Version ?? new Version(1, 0, 0);
            return $"{v.Major}.{v.Minor}.{Math.Max(v.Build, 0)}";
        }
    }

    /// <summary>License-gated per-product content key (POST) used to open a purchased .mxa.</summary>
    public const string ContentKey = "https://rockstargame.ir/wp-json/modexa/key";

    /// <summary>License-gated key (POST) for the module of one app version and tier.</summary>
    public const string EngineKey = "https://rockstargame.ir/wp-json/modexa/engine";

    /// <summary>Remote prepare-bundle manifest (GET, optional; a built-in default is used otherwise).</summary>
    public const string PrepareManifest = "https://rockstargame.ir/modexa-prepare.json";

    /// <summary>
    /// What the mod site (wtmod.com) tells the app: latest articles, suggested mods, product banners, the bottom banner, the
    /// Buy Pro window and where to look for a game. Served by the site's "Modexa app management" plugin (GET); the app has built-in
    /// defaults for everything and works without it.
    /// </summary>
    public const string Feed = "https://wtmod.com/wp-json/modexa-app/v1/feed";

    /// <summary>Where users buy licenses.</summary>
    public const string Shop = "https://rockstargame.ir/shop/";

    /// <summary>Where players get game updates (suggested when a game is too old for the GameConfig pack).</summary>
    public const string GameUpdates = "https://gameever.ir/";

    /// <summary>Product pages promoted on the GTA V pages.</summary>
    public const string BackupManagerPro = "https://rockstargame.ir/shop/games/virtual-products/applications/gta-v-backup-manager-pro/";
    public const string MenyooFa = "https://rockstargame.ir/shop/games/virtual-products/applications/menyoofa-persian-menyoo-%d9%85%d9%86%db%8c%d9%88-%d9%81%d8%a7%d8%b1%d8%b3%db%8c/";
}

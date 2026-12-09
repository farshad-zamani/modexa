using System.Text.Json.Serialization;

namespace Modexa.Core.Format;

/// <summary>How a packaged mod is installed.</summary>
public enum MxaModType
{
    /// <summary>Add-on pack: a dlc.rpf registered in dlclist.xml.</summary>
    Addon = 0,
    /// <summary>Loose/copy-paste files placed at mapped destinations in the game folder.</summary>
    Loose = 1,
    /// <summary>An OpenIV .oiv package, installed by the OIV installer.</summary>
    Oiv = 2
}

/// <summary>
/// Public, unencrypted header info the Free build can read to recognize a .mxa and prompt for a
/// license. Contains no secrets and no file contents.
/// </summary>
public sealed class MxaInfo
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("author")] public string Author { get; set; } = "";
    [JsonPropertyName("type")] public MxaModType ModType { get; set; }
    [JsonPropertyName("licensed")] public bool Licensed { get; set; } = true;

    /// <summary>Target game key, e.g. "GtaV".</summary>
    [JsonPropertyName("game")] public string Game { get; set; } = "GtaV";
    /// <summary>"Legacy", "Enhanced" or "" for any.</summary>
    [JsonPropertyName("edition")] public string Edition { get; set; } = "";
    [JsonPropertyName("minBuild")] public int MinBuild { get; set; }
    [JsonPropertyName("maxBuild")] public int MaxBuild { get; set; }

    /// <summary>FSLM product id this mod's license belongs to (for display / server checks).</summary>
    [JsonPropertyName("productId")] public string? ProductId { get; set; }

    /// <summary>Optional hint shown in the license prompt (e.g. order #, where to find the key).</summary>
    [JsonPropertyName("licenseHint")] public string? LicenseHint { get; set; }

    /// <summary>
    /// A picture of the mod (PNG, JPG, GIF or BMP, Base64), shown while the mod is installed and in its lists — like the icon of an OpenIV
    /// package. Public on purpose: it is promotion art, not content. Optional.
    /// </summary>
    [JsonPropertyName("icon")] public string? Icon { get; set; }

    /// <summary>The biggest picture a package may carry (it lives in the header, which is read before anything is installed).</summary>
    public const int MaxIconBytes = 600 * 1024;

    /// <summary>The picture's bytes, or null when there is none or it isn't a picture of an accepted kind and size.</summary>
    [JsonIgnore]
    public byte[]? IconBytes
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Icon)) return null;
            try
            {
                byte[] b = Convert.FromBase64String(Icon);
                return b.Length is > 0 and <= MaxIconBytes && LooksLikePicture(b) ? b : null;
            }
            catch { return null; }
        }
    }

    /// <summary>Does this start like a PNG, JPEG, GIF or BMP file?</summary>
    public static bool LooksLikePicture(ReadOnlySpan<byte> b)
        => b.Length > 8 && ((b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47)
                            || (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
                            || (b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46)
                            || (b[0] == 0x42 && b[1] == 0x4D));

    [JsonIgnore] public int FormatVersion { get; set; }
}

/// <summary>One file carried by the package and where it installs, relative to the game folder.</summary>
public sealed class MxaFileEntry
{
    [JsonPropertyName("source")] public string Source { get; set; } = "";      // path inside the payload
    [JsonPropertyName("dest")] public string Dest { get; set; } = "";          // path relative to game folder
}

/// <summary>
/// The private install manifest, stored inside the encrypted payload. Describes exactly what to
/// place where. For Addon type, <see cref="DlcName"/> is the dlcpacks folder name to register.
/// </summary>
public sealed class MxaManifest
{
    [JsonPropertyName("type")] public MxaModType ModType { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("files")] public List<MxaFileEntry> Files { get; set; } = new();

    /// <summary>Addon only: dlcpacks folder name (the dlc.rpf is placed under it and registered).</summary>
    [JsonPropertyName("dlcName")] public string? DlcName { get; set; }

    /// <summary>Addon pack of several DLCs (e.g. 32 cars): every dlcpacks folder name to register.</summary>
    [JsonPropertyName("dlcNames")] public List<string> DlcNames { get; set; } = new();

    /// <summary>All DLC names to register (<see cref="DlcName"/> and <see cref="DlcNames"/>).</summary>
    [JsonIgnore]
    public IEnumerable<string> AllDlcs => DlcNames.Prepend(DlcName ?? "").Where(n => !string.IsNullOrWhiteSpace(n))
        .Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Oiv only: the .oiv/.oivs path inside the payload.</summary>
    [JsonPropertyName("oivPath")] public string? OivPath { get; set; }
}

/// <summary>Result of unpacking: the manifest plus the folder the payload was extracted into.</summary>
public sealed class MxaUnpackResult
{
    public MxaManifest Manifest { get; set; } = new();
    public string ExtractedDir { get; set; } = "";
}

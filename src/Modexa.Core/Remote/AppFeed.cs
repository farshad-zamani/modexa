using System.Text.Json;
using System.Text.Json.Serialization;
using Modexa.Core.Games;
using Modexa.Core.I18n;

namespace Modexa.Core.Remote;

/// <summary>A text in Persian and English; a plain JSON string is read as a text for both languages.</summary>
[JsonConverter(typeof(FeedTextConverter))]
public sealed class FeedText
{
    public string? Fa { get; set; }
    public string? En { get; set; }

    public static FeedText Of(string fa, string en) => new() { Fa = fa, En = en };

    /// <summary>A text from the app's own string tables (both languages).</summary>
    public static FeedText Key(string key) => Of(Loc.Instance.In("fa", key), Loc.Instance.In("en", key));

    public bool IsEmpty => string.IsNullOrWhiteSpace(Fa) && string.IsNullOrWhiteSpace(En);

    /// <summary>The text for a language, else the other one. Empty when neither is set.</summary>
    public string Pick(bool rtl)
    {
        string? first = rtl ? Fa : En, second = rtl ? En : Fa;
        return !string.IsNullOrWhiteSpace(first) ? first!.Trim() : !string.IsNullOrWhiteSpace(second) ? second!.Trim() : "";
    }
}

internal sealed class FeedTextConverter : JsonConverter<FeedText>
{
    public override FeedText? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                string s = reader.GetString() ?? "";
                return new FeedText { Fa = s, En = s };
            case JsonTokenType.StartObject:
                var t = new FeedText();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    string name = reader.GetString() ?? "";
                    reader.Read();
                    string? value = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                    if (value == null) { reader.Skip(); continue; }
                    if (name.Equals("fa", StringComparison.OrdinalIgnoreCase)) t.Fa = value;
                    else if (name.Equals("en", StringComparison.OrdinalIgnoreCase)) t.En = value;
                }
                return t;
            default:
                reader.Skip();
                return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, FeedText value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("fa", value.Fa);
        writer.WriteString("en", value.En);
        writer.WriteEndObject();
    }
}

/// <summary>
/// A JSON object read into a dictionary; an empty JSON array ([]) is read as an empty dictionary too — PHP (WordPress) sends an empty
/// array for an empty map.
/// </summary>
internal sealed class LenientDictionaryConverter<TValue> : JsonConverter<Dictionary<string, TValue>>
{
    public override Dictionary<string, TValue>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var result = new Dictionary<string, TValue>(StringComparer.OrdinalIgnoreCase);
        if (reader.TokenType == JsonTokenType.StartArray) { reader.Skip(); return result; }
        if (reader.TokenType != JsonTokenType.StartObject) { reader.Skip(); return result; }
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            string key = reader.GetString() ?? "";
            reader.Read();
            var value = JsonSerializer.Deserialize<TValue>(ref reader, options);
            if (value != null) result[key] = value;
        }
        return result;
    }

    public override void Write(Utf8JsonWriter writer, Dictionary<string, TValue> value, JsonSerializerOptions options)
        => JsonSerializer.Serialize(writer, value, options);
}

/// <summary>One article of the site (the news line).</summary>
public sealed class FeedNewsItem
{
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("url")] public string Url { get; set; } = "";
}

/// <summary>
/// A card of the feed: a suggested mod or a product banner. <see cref="Url"/> is either a direct file (the app downloads and
/// installs it) or a page (the user's browser opens it).
/// </summary>
public sealed class FeedCard
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    /// <summary>Game keys it is shown for (see <see cref="FeedKeys"/>); empty or "all" = every game.</summary>
    [JsonPropertyName("games")] public List<string> Games { get; set; } = new();
    [JsonPropertyName("title")] public FeedText? Title { get; set; }
    [JsonPropertyName("text")] public FeedText? Text { get; set; }
    /// <summary>A very small line under the text ("Creator: …").</summary>
    [JsonPropertyName("creator")] public FeedText? Creator { get; set; }
    [JsonPropertyName("image")] public string? Image { get; set; }
    [JsonPropertyName("url")] public string? Url { get; set; }

    /// <summary>An image inside the app (the built-in cards), used when <see cref="Image"/> is empty.</summary>
    [JsonIgnore] public string? Asset { get; set; }

    public bool AppliesTo(string gameKey)
        => Games.Count == 0 || Games.Any(g => g.Equals("all", StringComparison.OrdinalIgnoreCase) || g.Equals(gameKey, StringComparison.OrdinalIgnoreCase));

    /// <summary>File types the app downloads and installs by itself; any other link is a page for the browser.</summary>
    public static readonly string[] FileExtensions = { ".zip", ".rar", ".7z", ".oiv", ".oivs", ".mxa", ".asi", ".rpf" };

    /// <summary>Is the link a file the app downloads and installs? (Decided by the link's path: "…/mod.rar?x=1" is, "…/mod-page/" isn't.)</summary>
    public static bool IsFileLink(string? url)
    {
        if (!FeedLinks.IsWeb(url)) return false;
        try { return FileExtensions.Contains(Path.GetExtension(new Uri(url!).AbsolutePath).ToLowerInvariant()); }
        catch { return false; }
    }

    [JsonIgnore] public bool IsDirectFile => IsFileLink(Url);

    /// <summary>The file's name (decoded) when the link is a file.</summary>
    [JsonIgnore]
    public string? FileName
    {
        get
        {
            if (!IsDirectFile) return null;
            try { return Path.GetFileName(Uri.UnescapeDataString(new Uri(Url!).AbsolutePath)); }
            catch { return null; }
        }
    }
}

/// <summary>The Buy Pro window.</summary>
public sealed class FeedPro
{
    /// <summary>False hides the button.</summary>
    [JsonPropertyName("show")] public bool? Show { get; set; }
    /// <summary>The menu button's text.</summary>
    [JsonPropertyName("buttonText")] public FeedText? ButtonText { get; set; }
    [JsonPropertyName("title")] public FeedText? Title { get; set; }
    /// <summary>The Pro features, one per line.</summary>
    [JsonPropertyName("features")] public FeedText? Features { get; set; }
    /// <summary>The text of the button under the features.</summary>
    [JsonPropertyName("actionText")] public FeedText? ActionText { get; set; }
    [JsonPropertyName("url")] public string? Url { get; set; }
}

/// <summary>The small line under "Don't have the game?": a text and where it leads.</summary>
public sealed class FeedGameHint
{
    [JsonPropertyName("show")] public bool? Show { get; set; }
    [JsonPropertyName("text")] public FeedText? Text { get; set; }
    [JsonPropertyName("url")] public string? Url { get; set; }
}

public sealed class FeedImageLink
{
    [JsonPropertyName("image")] public string? Image { get; set; }
    [JsonPropertyName("url")] public string? Url { get; set; }
}

public sealed class FeedFooter
{
    [JsonPropertyName("image")] public string? Image { get; set; }
    [JsonPropertyName("url")] public string? Url { get; set; }
    /// <summary>Another banner for a game (game key → banner).</summary>
    [JsonPropertyName("games"), JsonConverter(typeof(LenientDictionaryConverter<FeedImageLink>))]
    public Dictionary<string, FeedImageLink> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class FeedSearchGame
{
    /// <summary>What is searched for ("دانلود GTA V گیم اور").</summary>
    [JsonPropertyName("phrase")] public string? Phrase { get; set; }
    /// <summary>A page to open instead of a search (e.g. the game's Steam page).</summary>
    [JsonPropertyName("url")] public string? Url { get; set; }
}

public sealed class FeedSearch
{
    /// <summary>Search address with <c>{q}</c> where the phrase goes.</summary>
    [JsonPropertyName("engine")] public string? Engine { get; set; }
    [JsonPropertyName("games"), JsonConverter(typeof(LenientDictionaryConverter<FeedSearchGame>))]
    public Dictionary<string, FeedSearchGame> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Only web links are ever opened or downloaded from a feed.</summary>
public static class FeedLinks
{
    public static bool IsWeb(string? url)
        => Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);
}

/// <summary>Game keys used in the feed (and by the site's plugin).</summary>
public static class FeedKeys
{
    public static string? Of(GameId id) => id switch
    {
        GameId.GtaV => "gtav",
        GameId.GtaVEnhanced => "gtave",
        GameId.GtaIV => "gtaiv",
        GameId.Cyberpunk2077 => "cp2077",
        GameId.RedDeadRedemption2 => "rdr2",
        GameId.GtaSanAndreas => "gtasa",
        GameId.RedDeadRedemption1 => "rdr1",
        _ => null
    };

    /// <summary>The keys of the games the app offers.</summary>
    public static readonly string[] Offered = { "gtav", "gtave", "gtaiv", "cp2077", "rdr2" };

    /// <summary>The game's short name, as people write it when they look for it.</summary>
    public static string SearchName(GameId id) => id switch
    {
        GameId.GtaV => "GTA V",
        GameId.GtaVEnhanced => "GTA V Enhanced",
        GameId.GtaIV => "GTA IV",
        GameId.GtaSanAndreas => "GTA San Andreas",
        GameId.RedDeadRedemption1 => "Red Dead Redemption",
        _ => GameCatalog.Get(id).DisplayName
    };
}

/// <summary>
/// What the mod site tells the app (JSON from the "Modexa app management" plugin). Everything is optional: whatever the feed
/// doesn't say is the app's built-in default, so the app is complete without the site.
/// </summary>
public sealed class AppFeed
{
    public const int CurrentSchema = 1;

    [JsonPropertyName("schema")] public int Schema { get; set; } = CurrentSchema;
    [JsonPropertyName("generated")] public string? Generated { get; set; }

    /// <summary>Latest articles per game key ("default" = for the home page and for games with none of their own).</summary>
    [JsonPropertyName("news"), JsonConverter(typeof(LenientDictionaryConverter<List<FeedNewsItem>>))]
    public Dictionary<string, List<FeedNewsItem>> News { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    [JsonPropertyName("search")] public FeedSearch? Search { get; set; }
    [JsonPropertyName("pro")] public FeedPro? Pro { get; set; }
    [JsonPropertyName("gameHint")] public FeedGameHint? GameHint { get; set; }
    [JsonPropertyName("footerBanner")] public FeedFooter? FooterBanner { get; set; }

    /// <summary>Product banners. Null = the built-in ones; a list (even an empty one) replaces them.</summary>
    [JsonPropertyName("banners")] public List<FeedCard>? Banners { get; set; }

    /// <summary>Suggested mods. Null = the built-in ones; a list (even an empty one) replaces them.</summary>
    [JsonPropertyName("suggested")] public List<FeedCard>? Suggested { get; set; }

    public static readonly AppFeed Empty = new();

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip };

    /// <summary>Reads a feed. Null when it isn't one (bad JSON, or made for a newer app than this one).</summary>
    public static AppFeed? Parse(string json)
    {
        try
        {
            var feed = JsonSerializer.Deserialize<AppFeed>(json, Options);
            if (feed == null || feed.Schema < 1 || feed.Schema > CurrentSchema) return null;
            return feed.Cleaned();
        }
        catch { return null; }
    }

    /// <summary>Drops anything that is not a web link and entries without what they need to be shown.</summary>
    private AppFeed Cleaned()
    {
        News = News.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key,
            kv => kv.Value.Where(n => !string.IsNullOrWhiteSpace(n.Title) && FeedLinks.IsWeb(n.Url)).Take(10).ToList(), StringComparer.OrdinalIgnoreCase);
        if (Pro != null && !FeedLinks.IsWeb(Pro.Url)) Pro.Url = null;
        if (GameHint != null && !FeedLinks.IsWeb(GameHint.Url)) GameHint.Url = null;
        if (FooterBanner != null)
        {
            if (!FeedLinks.IsWeb(FooterBanner.Image)) FooterBanner.Image = null;
            if (!FeedLinks.IsWeb(FooterBanner.Url)) FooterBanner.Url = null;
            foreach (var g in FooterBanner.Games.Values) { if (!FeedLinks.IsWeb(g.Image)) g.Image = null; if (!FeedLinks.IsWeb(g.Url)) g.Url = null; }
        }
        if (Search != null)
            foreach (var g in Search.Games.Values) if (!FeedLinks.IsWeb(g.Url)) g.Url = null;
        Banners = Banners?.Where(Usable).ToList();
        Suggested = Suggested?.Where(Usable).ToList();
        return this;
    }

    private static bool Usable(FeedCard c)
    {
        if (c.Title == null || c.Title.IsEmpty) return false;
        if (!FeedLinks.IsWeb(c.Url)) c.Url = null;
        if (!FeedLinks.IsWeb(c.Image)) c.Image = null;
        return true;
    }

    // ---- what to show for a game -----------------------------------------------------------------------------------

    /// <summary>The latest articles for a game's page (<paramref name="gameKey"/> null = the home page).</summary>
    public IReadOnlyList<FeedNewsItem> NewsFor(string? gameKey)
    {
        if (gameKey != null && News.TryGetValue(gameKey, out var own) && own.Count > 0) return own;
        return News.TryGetValue("default", out var all) ? all : Array.Empty<FeedNewsItem>();
    }

    public IReadOnlyList<FeedCard> BannersFor(string gameKey)
        => (Banners ?? FeedDefaults.Banners).Where(c => c.AppliesTo(gameKey)).ToList();

    public IReadOnlyList<FeedCard> SuggestedFor(string gameKey)
        => (Suggested ?? FeedDefaults.Suggested).Where(c => c.AppliesTo(gameKey)).ToList();

    /// <summary>The bottom banner for a page (a game's own, else the shared one), or null.</summary>
    public FeedImageLink? FooterFor(string? gameKey)
    {
        var f = FooterBanner;
        if (f == null) return null;
        if (gameKey != null && f.Games.TryGetValue(gameKey, out var own) && !string.IsNullOrWhiteSpace(own.Image)) return own;
        return string.IsNullOrWhiteSpace(f.Image) ? null : new FeedImageLink { Image = f.Image, Url = f.Url };
    }

    /// <summary>Where "Don't have the game?" takes the user: a page the feed names, else a web search for the phrase.</summary>
    public string SearchUrl(GameId game)
    {
        string? key = FeedKeys.Of(game);
        FeedSearchGame? own = null;
        if (key != null) Search?.Games.TryGetValue(key, out own);
        if (own != null && FeedLinks.IsWeb(own.Url)) return own.Url!;
        string phrase = !string.IsNullOrWhiteSpace(own?.Phrase) ? own!.Phrase!.Trim() : FeedDefaults.SearchPhrase(game);
        string engine = Search?.Engine is { } e && e.Contains("{q}") && FeedLinks.IsWeb(e.Replace("{q}", "x")) ? e : FeedDefaults.SearchEngine;
        return engine.Replace("{q}", Uri.EscapeDataString(phrase));
    }

    /// <summary>The line under "Don't have the game?" (the feed's text and link, else the built-in ones) and whether it is shown.</summary>
    public HintContent HintInfo()
    {
        var d = FeedDefaults.GameHint;
        var text = GameHint?.Text is { IsEmpty: false } own ? own : d.Text!;
        return new HintContent(GameHint?.Show ?? true, text, FeedLinks.IsWeb(GameHint?.Url) ? GameHint!.Url!.Trim() : d.Url!);
    }

    /// <summary>The Buy Pro window's content (the feed's, else the built-in text), and whether its button is shown.</summary>
    public ProContent ProInfo()
    {
        var d = FeedDefaults.Pro;
        FeedText Pick(FeedText? own, FeedText fallback) => own != null && !own.IsEmpty ? own : fallback;
        return new ProContent(
            Show: Pro?.Show ?? true,
            ButtonText: Pick(Pro?.ButtonText, d.ButtonText!),
            Title: Pick(Pro?.Title, d.Title!),
            Features: FeedDefaults.WithoutFormerText(Pro?.Features, d.Features!),
            ActionText: Pick(Pro?.ActionText, d.ActionText!),
            Url: FeedLinks.IsWeb(Pro?.Url) ? Pro!.Url! : d.Url!);
    }
}

public sealed record HintContent(bool Show, FeedText Text, string Url);

public sealed record ProContent(bool Show, FeedText ButtonText, FeedText Title, FeedText Features, FeedText ActionText, string Url);

/// <summary>What the app shows when the feed says nothing (or can't be reached).</summary>
public static class FeedDefaults
{
    public const string SearchEngine = "https://www.google.com/search?q={q}";

    public static string SearchPhrase(GameId game) => $"دانلود {FeedKeys.SearchName(game)} گیم اور";

    /// <summary>The built-in product banners: the shop's GTA V tools (both GTA V pages).</summary>
    public static IReadOnlyList<FeedCard> Banners => new List<FeedCard>
    {
        new()
        {
            Id = "backup-manager", Games = { "gtav" }, Asset = "assets/promo/backup-manager.jpg", Url = Endpoints.BackupManagerPro,
            Title = FeedText.Key("Promo_Bm_Title"), Text = FeedText.Key("Promo_Bm_Text")
        },
        new()
        {
            Id = "backup-manager", Games = { "gtave" }, Asset = "assets/promo/backup-manager.jpg", Url = Endpoints.BackupManagerPro,
            Title = FeedText.Key("Promo_Bm_Title"), Text = FeedText.Key("Promo_Bm_Text_Enhanced")
        },
        new()
        {
            Id = "menyoofa", Games = { "gtav", "gtave" }, Asset = "assets/promo/menyoofa.jpg", Url = Endpoints.MenyooFa,
            Title = FeedText.Key("Promo_Menyoo_Title"), Text = FeedText.Key("Promo_Menyoo_Text")
        }
    };

    /// <summary>The built-in suggested mods.</summary>
    public static IReadOnlyList<FeedCard> Suggested => new List<FeedCard>
    {
        new()
        {
            Id = "farsisaz-rdr2", Games = { "rdr2" }, Url = "https://dl.wtmod.com/mods/RDR2/FarsiSaz-RDR2-Fix-v2.rar",
            Title = FeedText.Key("Sug_FarsiSaz_Title"), Text = FeedText.Key("Sug_FarsiSaz_Desc"), Creator = FeedText.Key("Sug_FarsiSaz_Creator")
        }
    };

    /// <summary>The Buy Pro window's built-in content.</summary>
    public static FeedPro Pro => new()
    {
        Show = true,
        ButtonText = FeedText.Key("ProBuy_Button"),
        Title = FeedText.Key("ProBuy_Title"),
        Features = FeedText.Key("ProBuy_Features"),
        ActionText = FeedText.Key("ProBuy_Action"),
        Url = Endpoints.Shop
    };

    /// <summary>The features text of 1.10 and older: the site's plugin pre-filled it, so a feed may still send it.</summary>
    private const string FormerProFeaturesEn = "Install any mod on GTA V: archives, folders, add-ons, script mods and single game files\nPlace a mod's files by hand wherever its author says\nClean launch and one-click full revert of your game\nThe exclusive black & gold Pro look";
    private const string FormerProFeaturesFa = "نصب هر مادی روی GTA V: فایل فشرده، پوشه، ادآن، ماد اسکریپتی و فایل‌های تکی بازی\nقرار دادن دستی فایل‌های ماد در هر جایی که سازنده‌اش گفته\nاجرای تمیز و بازگردانی کامل بازی تنها با یک کلیک\nپوسته‌ی اختصاصی مشکی و طلایی نسخه‌ی پرو";

    /// <summary>The site's text in each language, unless there is none or it is only the old built-in one.</summary>
    internal static FeedText WithoutFormerText(FeedText? own, FeedText current)
    {
        static string Plain(string? s) => (s ?? "").Replace("\r", "").Trim();
        string Of(string? mine, string former, string? now)
            => Plain(mine).Length == 0 || Plain(mine) == former ? now ?? "" : mine!;
        return own == null ? current : FeedText.Of(Of(own.Fa, FormerProFeaturesFa, current.Fa), Of(own.En, FormerProFeaturesEn, current.En));
    }

    /// <summary>The line under "Don't have the game?": the game site's recommended version.</summary>
    public static FeedGameHint GameHint => new() { Show = true, Text = FeedText.Key("Game_NoGameHint"), Url = Endpoints.GameUpdates };

    /// <summary>The image of a built-in card by its id (a card of the feed with the same id and no image of its own uses it).</summary>
    public static string? AssetFor(string? id) => Banners.FirstOrDefault(b => b.Id == id)?.Asset;
}

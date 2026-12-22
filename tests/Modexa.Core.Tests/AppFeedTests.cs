using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Modexa.Core.Games;
using Modexa.Core.Remote;
using Xunit;

namespace Modexa.Core.Tests;

/// <summary>What the mod site tells the app, and the built-in defaults that cover whatever it doesn't.</summary>
public class AppFeedTests
{
    private static AppFeed Feed(string json) => AppFeed.Parse(json) ?? throw new InvalidOperationException("not a feed");

    [Fact]
    public void An_empty_feed_is_valid_and_everything_is_the_apps_default()
    {
        var feed = Feed("{\"schema\":1}");
        Assert.Empty(feed.NewsFor("gtav"));
        Assert.Null(feed.FooterFor("gtav"));
        Assert.Contains(feed.BannersFor("gtav"), c => c.Id == "backup-manager");
        Assert.Contains(feed.SuggestedFor("rdr2"), c => c.Id == "farsisaz-rdr2");
        Assert.Empty(feed.SuggestedFor("gtaiv"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"schema\":99}")]
    [InlineData("{\"schema\":0}")]
    public void Anything_that_is_not_a_feed_of_this_app_is_refused(string json) => Assert.Null(AppFeed.Parse(json));

    [Fact]
    public void A_text_is_a_string_for_both_languages_or_one_per_language()
    {
        var feed = Feed("{\"banners\":[{\"title\":\"Same\",\"text\":{\"fa\":\"فارسی\",\"en\":\"English\"},\"url\":\"https://x.example/p\"}]}");
        var c = Assert.Single(feed.BannersFor("gtav"));
        Assert.Equal("Same", c.Title!.Pick(rtl: true));
        Assert.Equal("Same", c.Title.Pick(rtl: false));
        Assert.Equal("فارسی", c.Text!.Pick(rtl: true));
        Assert.Equal("English", c.Text.Pick(rtl: false));
        // One language missing: the other one is shown.
        Assert.Equal("English", new FeedText { En = "English" }.Pick(rtl: true));
        Assert.Equal("", new FeedText().Pick(rtl: false));
    }

    [Theory]
    [InlineData("https://dl.wtmod.com/mods/RDR2/FarsiSaz-RDR2-Fix-v2.rar", true)]
    [InlineData("https://x.example/a/b/Mod.ZIP?download=1", true)]
    [InlineData("http://x.example/mod.oiv", true)]
    [InlineData("https://x.example/Mod.asi", true)]
    [InlineData("https://wtmod.com/some-mod-page/", false)]
    [InlineData("https://wtmod.com/mod.rar/page", false)]
    [InlineData("https://store.steampowered.com/app/12210/", false)]
    [InlineData("file:///C:/Windows/mod.zip", false)]
    [InlineData("ftp://x.example/mod.zip", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_link_to_a_file_is_installed_by_the_app_and_any_other_link_opens_the_browser(string? url, bool file)
        => Assert.Equal(file, FeedCard.IsFileLink(url));

    [Fact]
    public void The_file_name_of_a_direct_link_is_what_the_installed_mod_is_known_by()
    {
        var c = new FeedCard { Url = "https://dl.wtmod.com/mods/RDR2/Farsi%20Saz.rar" };
        Assert.Equal("Farsi Saz.rar", c.FileName);
        Assert.Null(new FeedCard { Url = "https://wtmod.com/page/" }.FileName);
    }

    [Fact]
    public void A_card_is_shown_for_the_games_it_names_or_for_all()
    {
        var feed = Feed("{\"suggested\":[" +
            "{\"id\":\"a\",\"games\":[\"gtav\",\"gtave\"],\"title\":\"A\"}," +
            "{\"id\":\"b\",\"games\":[\"all\"],\"title\":\"B\"}," +
            "{\"id\":\"c\",\"title\":\"C\"}," +
            "{\"id\":\"d\",\"games\":[\"rdr2\"],\"title\":\"D\"}]}");
        Assert.Equal(new[] { "a", "b", "c" }, feed.SuggestedFor("gtav").Select(c => c.Id));
        Assert.Equal(new[] { "b", "c", "d" }, feed.SuggestedFor("rdr2").Select(c => c.Id));
        Assert.Equal(new[] { "b", "c" }, feed.SuggestedFor("gtaiv").Select(c => c.Id));
    }

    [Fact]
    public void A_list_in_the_feed_replaces_the_built_in_one_even_when_it_is_empty()
    {
        var own = Feed("{\"suggested\":[],\"banners\":[]}");
        Assert.Empty(own.SuggestedFor("rdr2"));
        Assert.Empty(own.BannersFor("gtav"));
        var none = Feed("{}");
        Assert.NotEmpty(none.SuggestedFor("rdr2"));
        Assert.NotEmpty(none.BannersFor("gtav"));
    }

    [Fact]
    public void A_card_without_a_title_is_dropped_and_links_that_are_not_web_links_are_removed()
    {
        var feed = Feed("{\"suggested\":[{\"id\":\"x\"},{\"id\":\"y\",\"title\":\"Y\",\"url\":\"file:///C:/x.exe\",\"image\":\"javascript:1\"}]}");
        var c = Assert.Single(feed.SuggestedFor("gtav"));
        Assert.Equal("y", c.Id);
        Assert.Null(c.Url);
        Assert.Null(c.Image);
    }

    [Fact]
    public void The_news_of_a_game_is_its_own_else_the_default_and_at_most_ten_web_links()
    {
        var items = string.Join(",", Enumerable.Range(1, 14).Select(i => $"{{\"title\":\"T{i}\",\"url\":\"https://wtmod.com/{i}\"}}"));
        var feed = Feed("{\"news\":{\"default\":[" + items + ",{\"title\":\"Bad\",\"url\":\"file:///x\"}],\"gtaiv\":[{\"title\":\"IV news\",\"url\":\"https://wtmod.com/iv\"}]}}");
        Assert.Equal(10, feed.NewsFor(null).Count);
        Assert.Equal("T1", feed.NewsFor("gtav")[0].Title);
        Assert.Equal("IV news", Assert.Single(feed.NewsFor("gtaiv")).Title);
    }

    [Fact]
    public void Without_anything_from_the_site_the_search_is_a_web_search_for_download_game_over()
    {
        string url = AppFeed.Empty.SearchUrl(GameId.GtaV);
        Assert.StartsWith("https://www.google.com/search?q=", url);
        Assert.Equal("دانلود GTA V گیم اور", Uri.UnescapeDataString(url["https://www.google.com/search?q=".Length..]));
        Assert.Contains("Red%20Dead%20Redemption%202", AppFeed.Empty.SearchUrl(GameId.RedDeadRedemption2));
        Assert.Equal("دانلود GTA V Enhanced گیم اور", FeedDefaults.SearchPhrase(GameId.GtaVEnhanced));
    }

    [Fact]
    public void The_site_can_set_the_phrase_the_engine_or_a_page_per_game()
    {
        var feed = Feed("{\"search\":{\"engine\":\"https://duckduckgo.com/?q={q}\",\"games\":{" +
            "\"gtav\":{\"phrase\":\"خرید جی تی ای\"}," +
            "\"gtaiv\":{\"url\":\"https://store.steampowered.com/app/12210/\"}}}}");
        Assert.Equal("https://duckduckgo.com/?q=" + Uri.EscapeDataString("خرید جی تی ای"), feed.SearchUrl(GameId.GtaV));
        Assert.Equal("https://store.steampowered.com/app/12210/", feed.SearchUrl(GameId.GtaIV));
        Assert.StartsWith("https://duckduckgo.com/?q=", feed.SearchUrl(GameId.Cyberpunk2077)); // the engine is for every game
    }

    [Fact]
    public void An_engine_that_is_not_a_web_address_with_a_place_for_the_phrase_is_ignored()
    {
        Assert.StartsWith("https://www.google.com/", Feed("{\"search\":{\"engine\":\"file:///{q}\"}}").SearchUrl(GameId.GtaV));
        Assert.StartsWith("https://www.google.com/", Feed("{\"search\":{\"engine\":\"https://x.example/\"}}").SearchUrl(GameId.GtaV));
    }

    [Fact]
    public void The_bottom_banner_is_a_games_own_else_the_shared_one()
    {
        var feed = Feed("{\"footerBanner\":{\"image\":\"https://x.example/all.png\",\"url\":\"https://x.example/all\"," +
            "\"games\":{\"gtaiv\":{\"image\":\"https://x.example/iv.png\"}}}}");
        Assert.Equal("https://x.example/all.png", feed.FooterFor(null)!.Image);
        Assert.Equal("https://x.example/all.png", feed.FooterFor("gtav")!.Image);
        Assert.Equal("https://x.example/iv.png", feed.FooterFor("gtaiv")!.Image);
        Assert.Null(AppFeed.Empty.FooterFor("gtav"));
    }

    [Fact]
    public void The_Buy_Pro_window_is_the_sites_text_else_the_built_in_one()
    {
        var def = AppFeed.Empty.ProInfo();
        Assert.True(def.Show);
        Assert.False(def.ButtonText.IsEmpty);
        Assert.NotEmpty(def.Features.Pick(true).Split('\n'));
        Assert.True(FeedLinks.IsWeb(def.Url));

        var own = Feed("{\"pro\":{\"buttonText\":{\"fa\":\"بخر\",\"en\":\"Get\"},\"features\":\"One\\nTwo\",\"url\":\"https://x.example/pro\"}}").ProInfo();
        Assert.Equal("Get", own.ButtonText.Pick(false));
        Assert.Equal(new[] { "One", "Two" }, own.Features.Pick(false).Split('\n'));
        Assert.Equal("https://x.example/pro", own.Url);
        Assert.False(own.Title.IsEmpty); // what the site left empty is the default

        Assert.False(Feed("{\"pro\":{\"show\":false}}").ProInfo().Show);
        Assert.True(FeedLinks.IsWeb(Feed("{\"pro\":{\"url\":\"javascript:1\"}}").ProInfo().Url));
    }

    [Fact]
    public void The_old_pre_filled_pro_text_is_no_choice_of_the_site()
    {
        const string old = "Install any mod on GTA V: archives, folders, add-ons, script mods and single game files\\r\\n"
            + "Place a mod's files by hand wherever its author says\\r\\nClean launch and one-click full revert of your game\\r\\n"
            + "The exclusive black & gold Pro look";
        var current = FeedDefaults.Pro.Features!;
        Assert.Equal(current.En, Feed("{\"pro\":{\"features\":{\"en\":\"" + old + "\"}}}").ProInfo().Features.En);
        var own = Feed("{\"pro\":{\"features\":{\"en\":\"" + old + "\",\"fa\":\"متن سایت\"}}}").ProInfo().Features;
        Assert.Equal("متن سایت", own.Fa);
        Assert.Equal(current.En, own.En);
    }

    [Fact]
    public void Built_in_banners_keep_their_artwork_by_id()
    {
        Assert.Equal("assets/promo/backup-manager.jpg", FeedDefaults.AssetFor("backup-manager"));
        Assert.Equal("assets/promo/menyoofa.jpg", FeedDefaults.AssetFor("menyoofa"));
        Assert.Null(FeedDefaults.AssetFor("other"));
        // Both GTA V pages get both products; the Enhanced one with its own pitch.
        var legacy = FeedDefaults.Banners.Where(b => b.AppliesTo("gtav")).Select(b => b.Id).ToList();
        var enhanced = FeedDefaults.Banners.Where(b => b.AppliesTo("gtave")).Select(b => b.Id).ToList();
        Assert.Equal(new[] { "backup-manager", "menyoofa" }, legacy);
        Assert.Equal(legacy, enhanced);
        Assert.Empty(FeedDefaults.Banners.Where(b => b.AppliesTo("rdr2")));
    }

    // ---- the site's plugin (its real output, made by running the plugin's code) ---------------------------------

    private static AppFeed Fixture(string name)
        => Feed(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)));

    [Fact]
    public void The_feed_the_plugin_makes_is_read_completely()
    {
        var feed = Fixture("feed-from-plugin.json");
        // News: the default list and a game's own; the title's HTML entities are already decoded by the plugin.
        Assert.Equal(new[] { "ماد – جدید & عالی", "Third" }, feed.NewsFor(null).Select(n => n.Title));
        Assert.Equal(new[] { "Second post", "Third" }, feed.NewsFor("gtaiv").Select(n => n.Title));
        Assert.Equal("ماد – جدید & عالی", feed.NewsFor("gtav")[0].Title); // a game with none of its own shows the default
        // Search: engine, a phrase, a page.
        Assert.Equal("https://duckduckgo.com/?q=" + Uri.EscapeDataString("خرید  GTA V"), feed.SearchUrl(GameId.GtaV));
        Assert.Equal("https://store.steampowered.com/app/12210/", feed.SearchUrl(GameId.GtaIV));
        // The Buy Pro window: what the site set, the rest the app's own.
        var pro = feed.ProInfo();
        Assert.True(pro.Show);
        Assert.Equal("بخر", pro.ButtonText.Pick(true));
        Assert.Equal(new[] { "یک", "دو" }, pro.Features.Pick(true).Split('\n'));
        Assert.Equal("https://rockstargame.ir/pro/", pro.Url);
        Assert.False(pro.Title.IsEmpty);
        // The line under "Don't have the game?": the site's text (Persian only, so English shows it too) and link.
        var hint = feed.HintInfo();
        Assert.True(hint.Show);
        Assert.Equal("نسخه‌ی پیشنهادی ما را بگیرید", hint.Text.Pick(true));
        Assert.Equal("نسخه‌ی پیشنهادی ما را بگیرید", hint.Text.Pick(false));
        Assert.Equal("https://gameever.ir/gta-v/", hint.Url);
        // The bottom banner: shared, and one game's own.
        Assert.Equal("https://wtmod.com/up/banner.png", feed.FooterFor("gtav")!.Image);
        Assert.Equal("https://wtmod.com/up/iv.png", feed.FooterFor("gtaiv")!.Image);
        // The site replaced the banners (the hidden one and the titleless one are not sent) and the suggested mods.
        var banner = Assert.Single(feed.BannersFor("gtav"));
        Assert.Equal("my-banner", banner.Id);
        Assert.Equal(new[] { "gtav", "rdr2" }, banner.Games);
        Assert.Equal("Banner", banner.Title!.Pick(false));
        Assert.Empty(feed.BannersFor("gtaiv"));
        var mod = Assert.Single(feed.SuggestedFor("rdr2"));
        Assert.True(mod.IsDirectFile);
        Assert.Equal("سازنده: فارسی ساز", mod.Creator!.Pick(true));
    }

    [Fact]
    public void A_site_that_saved_nothing_sends_a_feed_the_app_reads_with_its_own_banners_and_suggestions()
    {
        // PHP sends an empty map as [] — it must not make the whole feed unreadable.
        var feed = Fixture("feed-from-plugin-defaults.json");
        Assert.Contains(feed.BannersFor("gtave"), c => c.Id == "backup-manager");
        Assert.Contains(feed.SuggestedFor("rdr2"), c => c.Id == "farsisaz-rdr2");
        Assert.Null(feed.FooterFor("gtav"));
        Assert.True(feed.ProInfo().Show);
        var hint = feed.HintInfo();
        Assert.True(hint.Show);
        Assert.Contains("gameever.ir", hint.Text.Pick(true));
        Assert.Contains("gameever.ir", hint.Text.Pick(false));
        Assert.Equal(Endpoints.GameUpdates, hint.Url);
        Assert.StartsWith("https://www.google.com/search?q=", feed.SearchUrl(GameId.GtaV));
        Assert.Equal("دانلود GTA IV گیم اور", Uri.UnescapeDataString(feed.SearchUrl(GameId.GtaIV)["https://www.google.com/search?q=".Length..]));
    }

    [Fact]
    public void The_line_under_the_no_game_button_has_built_in_text_and_link_and_the_site_may_change_or_hide_it()
    {
        var own = AppFeed.Empty.HintInfo();
        Assert.True(own.Show);
        Assert.Equal("نسخه پیشنهادی سایت gameever.ir را دانلود کنید", own.Text.Pick(true));
        Assert.Equal("Download the version recommended by gameever.ir", own.Text.Pick(false));
        Assert.Equal("https://gameever.ir/", own.Url);

        var custom = Feed("{\"gameHint\":{\"text\":{\"fa\":\"فا\",\"en\":\"En\"},\"url\":\"https://x.example/get\"}}").HintInfo();
        Assert.Equal("فا", custom.Text.Pick(true));
        Assert.Equal("En", custom.Text.Pick(false));
        Assert.Equal("https://x.example/get", custom.Url);

        Assert.False(Feed("{\"gameHint\":{\"show\":false}}").HintInfo().Show);
        // Only a web link is ever followed; an empty text is the built-in one.
        var unsafeLink = Feed("{\"gameHint\":{\"text\":\"\",\"url\":\"file:///c:/x\"}}").HintInfo();
        Assert.Equal("https://gameever.ir/", unsafeLink.Url);
        Assert.Contains("gameever.ir", unsafeLink.Text.Pick(true));
    }

    [Theory]
    [InlineData("{\"news\":[],\"footerBanner\":{\"games\":[]},\"search\":{\"games\":[]}}")]
    [InlineData("{\"news\":{\"default\":[]},\"footerBanner\":{\"games\":{}},\"search\":{\"games\":{}}}")]
    public void An_empty_map_may_be_an_empty_array_or_an_empty_object(string json)
    {
        var feed = Feed(json);
        Assert.Empty(feed.NewsFor("gtav"));
        Assert.Null(feed.FooterFor("gtav"));
    }

    // ---- fetching ----------------------------------------------------------------------------------

    private sealed class JsonServer : IDisposable
    {
        private readonly TcpListener _l = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        public string Body = "";
        public int Status = 200;
        public string Url => $"http://127.0.0.1:{((IPEndPoint)_l.LocalEndpoint).Port}/feed";

        public JsonServer()
        {
            _l.Start();
            _ = Task.Run(async () =>
            {
                while (!_stop.IsCancellationRequested)
                {
                    TcpClient c;
                    try { c = await _l.AcceptTcpClientAsync(_stop.Token); } catch { return; }
                    _ = Task.Run(async () =>
                    {
                        using (c)
                        {
                            var s = c.GetStream();
                            await s.ReadAsync(new byte[4096]);
                            byte[] body = Encoding.UTF8.GetBytes(Body);
                            string head = $"HTTP/1.1 {Status} X\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                            await s.WriteAsync(Encoding.ASCII.GetBytes(head));
                            await s.WriteAsync(body);
                        }
                    });
                }
            });
        }

        public void Dispose() { _stop.Cancel(); _l.Stop(); }
    }

    [Fact]
    public async Task A_fetched_feed_is_used_and_kept_and_a_bad_answer_changes_nothing()
    {
        using var server = new JsonServer { Body = "{\"schema\":1,\"news\":{\"default\":[{\"title\":\"مقاله\",\"url\":\"https://wtmod.com/a\"}]}}" };
        AppFeedStore.Use(AppFeed.Empty);
        Assert.True(await AppFeedStore.RefreshAsync(server.Url));
        Assert.Equal("مقاله", Assert.Single(AppFeedStore.Current.NewsFor(null)).Title);
        Assert.True(File.Exists(Path.Combine(AppPaths.CacheDir, "feed.json")));

        server.Body = "<html>maintenance</html>";
        Assert.False(await AppFeedStore.RefreshAsync(server.Url));
        server.Body = "{\"schema\":1}";
        server.Status = 500;
        Assert.False(await AppFeedStore.RefreshAsync(server.Url));
        Assert.Equal("مقاله", Assert.Single(AppFeedStore.Current.NewsFor(null)).Title); // the last good feed stays
        Assert.False(await AppFeedStore.RefreshAsync("http://127.0.0.1:1/feed"));
        AppFeedStore.Use(AppFeed.Empty);
    }

    [Fact]
    public void A_picture_is_kept_under_a_name_made_from_its_address()
    {
        string a = FeedImages.PathFor("https://x.example/a/banner.png?v=2");
        Assert.EndsWith(".png", a);
        Assert.NotEqual(a, FeedImages.PathFor("https://x.example/a/banner.png?v=3"));
        Assert.Equal(a, FeedImages.PathFor("https://x.example/a/banner.png?v=2"));
        Assert.EndsWith(".img", FeedImages.PathFor("https://x.example/a/banner.webp"));
        Assert.StartsWith(AppPaths.CacheDir, a);
    }

    [Fact]
    public async Task Only_web_pictures_are_ever_fetched()
    {
        Assert.Null(await FeedImages.GetAsync("file:///C:/Windows/Web/Wallpaper/Windows/img0.jpg"));
        Assert.Null(await FeedImages.GetAsync(null));
        Assert.Null(await FeedImages.GetAsync("http://127.0.0.1:1/none.png"));
    }
}

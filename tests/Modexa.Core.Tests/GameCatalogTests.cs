using System.IO;
using Modexa.Core.Games;
using Xunit;

namespace Modexa.Core.Tests;

public class GameCatalogTests
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Modexa.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Modexa.sln not found above the test folder.");
    }

    [Fact]
    public void Only_the_four_titles_are_offered_and_GTA_VI_is_listed_as_coming_soon()
    {
        var offered = GameCatalog.All.Where(g => g.Supported).Select(g => g.Id).ToHashSet();
        Assert.Equal(new[] { GameId.GtaV, GameId.GtaVEnhanced, GameId.GtaIV, GameId.Cyberpunk2077, GameId.RedDeadRedemption2 }.ToHashSet(), offered);
        var vi = GameCatalog.Get(GameId.GtaVI);
        Assert.False(vi.Supported);
        Assert.Equal("Grand Theft Auto VI", vi.DisplayName);
        Assert.Null(Modexa.Core.Remote.FeedKeys.Of(GameId.GtaVI)); // nothing to manage on the site: no page, no news
    }

    [Fact]
    public void Every_listed_game_has_its_icon_and_artwork_in_the_app()
    {
        string games = Path.Combine(Root(), "src", "Modexa.App", "assets", "games");
        foreach (var g in GameCatalog.All)
        {
            string key = Path.GetFileNameWithoutExtension(g.LogoAsset);
            Assert.True(File.Exists(Path.Combine(games, key + ".png")), $"{g.DisplayName}: icon missing");
            Assert.True(File.Exists(Path.Combine(games, key + ".jpg")), $"{g.DisplayName}: artwork missing");
        }
    }
}

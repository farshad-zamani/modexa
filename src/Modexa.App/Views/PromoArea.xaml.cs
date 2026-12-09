using System.Windows;
using System.Windows.Controls;
using Modexa.App.Services;
using Modexa.Core.I18n;

namespace Modexa.App.Views;

/// <summary>The product banners of a game's page, read from the feed (or the built-in ones) for that game.</summary>
public partial class PromoArea : UserControl
{
    private string? _game;

    public PromoArea()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            FeedService.Changed -= Rebuild;
            FeedService.Changed += Rebuild;
            Loc.Instance.LanguageChanged -= Rebuild;
            Loc.Instance.LanguageChanged += Rebuild;
            Rebuild();
        };
        Unloaded += (_, _) =>
        {
            FeedService.Changed -= Rebuild;
            Loc.Instance.LanguageChanged -= Rebuild;
        };
    }

    public void SetGame(string gameKey)
    {
        _game = gameKey;
        Rebuild();
    }

    private void Rebuild()
    {
        Cards.Children.Clear();
        if (_game == null) { Visibility = Visibility.Collapsed; return; }
        var cards = FeedService.Feed.BannersFor(_game);
        Visibility = cards.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Cards.Columns = Math.Min(2, Math.Max(1, cards.Count));
        foreach (var card in cards)
        {
            var banner = new PromoBanner { Margin = new Thickness(7) };
            banner.SetCard(card);
            Cards.Children.Add(banner);
        }
    }
}

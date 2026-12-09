using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Modexa.App.Services;
using Modexa.Core.I18n;
using Modexa.Core.Remote;

namespace Modexa.App.Views;

/// <summary>
/// Suggested mods of a game, as boxes in up to three columns: a picture, the title, a few lines about the mod and a button.
/// A link to a file installs the mod by itself (the page does it); a link to a page opens the user's browser.
/// </summary>
public partial class SuggestedView : UserControl
{
    private string? _game;
    private HashSet<string> _installed = new(StringComparer.OrdinalIgnoreCase);

    public SuggestedView()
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

    /// <summary>The user chose a suggested mod's button (install it, or open its page).</summary>
    public event Action<FeedCard>? Invoked;

    /// <summary>The user chose to remove an installed suggested mod.</summary>
    public event Action<FeedCard>? RemoveRequested;

    /// <summary>How many suggestions the page has (for the tab).</summary>
    public int Count { get; private set; }

    public void SetGame(string gameKey)
    {
        _game = gameKey;
        Rebuild();
    }

    /// <summary>The names of the files installed in this game (a suggested mod whose file is among them shows as installed).</summary>
    public void SetInstalled(IEnumerable<string> sources)
    {
        _installed = new HashSet<string>(sources.Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.OrdinalIgnoreCase);
        Rebuild();
    }

    private void Root_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        int cols = e.NewSize.Width >= 900 ? 3 : e.NewSize.Width >= 600 ? 2 : 1;
        if (Cards.Columns != cols) Cards.Columns = cols;
    }

    private void Rebuild()
    {
        Cards.Children.Clear();
        var cards = _game == null ? new List<FeedCard>() : FeedService.Feed.SuggestedFor(_game).ToList();
        Count = cards.Count;
        EmptyNote.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var card in cards) Cards.Children.Add(Build(card));
    }

    private FrameworkElement Build(FeedCard card)
    {
        bool rtl = Loc.Instance.IsRtl;
        var frame = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(0), Margin = new Thickness(7, 0, 7, 14) };
        var column = new StackPanel();
        frame.Child = column;

        // Picture (3:2), the placeholder glyph behind it until it arrives.
        var picture = new Grid { Height = 150, ClipToBounds = true };
        picture.SetResourceReference(Panel.BackgroundProperty, "Bg.Inset");
        var glyph = new TextBlock { Text = "", FontSize = 34, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.5 };
        glyph.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "Text.Muted");
        var image = new Image { Stretch = Stretch.UniformToFill, FlowDirection = FlowDirection.LeftToRight };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        picture.Children.Add(glyph);
        picture.Children.Add(image);
        column.Children.Add(picture);
        _ = FillPicture(card, image, glyph);

        var body = new StackPanel { Margin = new Thickness(16, 14, 16, 16) };
        column.Children.Add(body);
        var title = new TextBlock { Text = card.Title?.Pick(rtl) ?? "", TextWrapping = TextWrapping.Wrap, MaxHeight = 46, TextTrimming = TextTrimming.CharacterEllipsis,
            FlowDirection = DirectionOf(card.Title?.Pick(rtl)) };
        title.SetResourceReference(FrameworkElement.StyleProperty, "Text.CardTitle");
        body.Children.Add(title);

        string text = card.Text?.Pick(rtl) ?? "";
        if (text.Length > 0)
        {
            var desc = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxHeight = 78, TextTrimming = TextTrimming.WordEllipsis, Margin = new Thickness(0, 6, 0, 0), ToolTip = text,
                FlowDirection = DirectionOf(text) };
            desc.SetResourceReference(FrameworkElement.StyleProperty, "Text.Desc");
            body.Children.Add(desc);
        }
        string creator = card.Creator?.Pick(rtl) ?? "";
        if (creator.Length > 0)
        {
            // Very small, under the text.
            var small = new TextBlock { Text = creator, FontSize = 10.5, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, FlowDirection = DirectionOf(creator) };
            small.SetResourceReference(TextBlock.ForegroundProperty, "Text.Muted");
            body.Children.Add(small);
        }

        // The action: install (a file link) / open the page; once installed a chip and "Remove".
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        string? file = card.FileName;
        bool installed = file != null && _installed.Contains(file);
        if (installed)
        {
            var chip = new Border { Style = (Style)FindResource("TierChip"), MinHeight = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            var chipText = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            chipText.Bind(TextBlock.TextProperty, "Common_Installed");
            chipText.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            chip.Child = chipText;
            actions.Children.Add(chip);
            var remove = new Button { Style = (Style)FindResource("DangerButton") };
            remove.Bind(ContentControl.ContentProperty, "Mods_Uninstall");
            remove.Click += (_, _) => RemoveRequested?.Invoke(card);
            actions.Children.Add(remove);
        }
        else
        {
            var go = new Button { Style = (Style)FindResource(card.IsDirectFile ? "PrimaryButton" : "GhostButton"), MinWidth = 120, IsEnabled = card.Url != null };
            go.Bind(ContentControl.ContentProperty, card.IsDirectFile ? "Common_Install" : "Sug_OpenPage");
            go.Click += (_, _) => Invoked?.Invoke(card);
            actions.Children.Add(go);
        }
        body.Children.Add(actions);

        frame.SizeChanged += (_, _) => frame.Clip = new RectangleGeometry(new Rect(0, 0, Math.Max(0, frame.ActualWidth - 2), Math.Max(0, frame.ActualHeight - 2)), 13, 13);
        return frame;
    }

    /// <summary>A text reads in its own direction (an English line in the Persian UI keeps its punctuation on the right side).</summary>
    private static FlowDirection DirectionOf(string? text)
        => text != null && text.Any(c => c is >= '\u0600' and <= '\u06FF') ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    private static async Task FillPicture(FeedCard card, Image image, TextBlock glyph)
    {
        var src = await FeedService.LoadCardImageAsync(card, 640);
        if (src == null) return;
        await image.Dispatcher.InvokeAsync(() =>
        {
            image.Source = src;
            glyph.Visibility = Visibility.Collapsed;
        });
    }
}

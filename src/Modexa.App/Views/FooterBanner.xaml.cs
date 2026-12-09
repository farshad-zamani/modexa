using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Modexa.App.Services;
using Modexa.Core.Remote;

namespace Modexa.App.Views;

/// <summary>
/// The banner of the mod site, floating at the bottom of the page just above the signature. Recommended picture: <b>960 × 90 px</b>
/// (or twice that, 1920 × 180, for sharpness), PNG or JPG: it is shown as wide as the rows of the page (960 px at most) so it adds no new
/// width to the window, centred, with the page visible on both of its sides. While it is shown, every page keeps its bottom clear of it
/// (the <c>Page.Margin</c> resource grows by its height), so scrolling to the end stops above the banner.
/// </summary>
public partial class FooterBanner : UserControl
{
    private static readonly Thickness NormalPageMargin = new(40, 28, 40, 40);
    private string? _game;
    private string? _url;
    private int _ticket;

    public FooterBanner()
    {
        InitializeComponent();
        Loaded += (_, _) => { FeedService.Changed -= Refresh; FeedService.Changed += Refresh; Refresh(); };
        Unloaded += (_, _) => { FeedService.Changed -= Refresh; Reserve(0); };
    }

    public void SetGame(string? gameKey)
    {
        _game = gameKey;
        Refresh();
    }

    private ScrollViewer? _scroll;

    /// <summary>
    /// Lines the banner up with the rows of the page shown: the page's rows are centred beside its scroll bar, so the banner leaves
    /// the same room on its right — it is then exactly as wide as a row, and in the same place.
    /// </summary>
    public void Follow(FrameworkElement page)
    {
        if (_scroll != null) { _scroll.ScrollChanged -= OnScroll; _scroll = null; }
        Margin = new Thickness(40, 0, 40, 10);
        void Attach()
        {
            _scroll = FindScroll(page);
            if (_scroll == null) return;
            _scroll.ScrollChanged += OnScroll;
            Align(_scroll);
        }
        if (page.IsLoaded) Attach(); else page.Loaded += (_, _) => Attach();
    }

    private void OnScroll(object sender, ScrollChangedEventArgs e) => Align((ScrollViewer)sender);

    private void Align(ScrollViewer sv)
    {
        double inset = Math.Max(0, sv.ActualWidth - sv.ViewportWidth);
        if (Math.Abs(Margin.Right - (40 + inset)) > 0.5) Margin = new Thickness(40, 0, 40 + inset, Margin.Bottom);
    }

    private static ScrollViewer? FindScroll(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            if (FindScroll(child) is { } found) return found;
        }
        return null;
    }

    private async void Refresh()
    {
        int ticket = ++_ticket;
        var link = FeedService.Feed.FooterFor(_game);
        if (link?.Image == null) { Hide(); return; }
        var img = await FeedService.LoadImageAsync(link.Image, 1920);
        // Back on the UI thread, whatever thread the picture arrived on.
        await Dispatcher.InvokeAsync(() =>
        {
            if (ticket != _ticket) return; // another page was shown meanwhile
            if (img == null) { Hide(); return; }
            Pic.Source = img;
            _url = link.Url;
            Pic.Cursor = _url != null ? Cursors.Hand : Cursors.Arrow;
            Root.Visibility = Visibility.Visible;
        });
    }

    private void Hide()
    {
        Root.Visibility = Visibility.Collapsed;
        Reserve(0);
    }

    /// <summary>The banner's own height changes with the window's width (the picture keeps its proportions): the pages follow.</summary>
    private void Root_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        Root.Clip = new RectangleGeometry(new Rect(0, 0, Root.ActualWidth, Root.ActualHeight), 12, 12);
        if (Root.Visibility == Visibility.Visible) Reserve(Root.ActualHeight);
    }

    /// <summary>Makes room under every page's content for a banner of this height (0 = none).</summary>
    private void Reserve(double height)
    {
        var margin = height <= 0 ? NormalPageMargin
            : new Thickness(NormalPageMargin.Left, NormalPageMargin.Top, NormalPageMargin.Right, NormalPageMargin.Bottom + height + Margin.Bottom + 6);
        if (Application.Current?.Resources["Page.Margin"] is Thickness now && now == margin) return;
        if (Application.Current != null) Application.Current.Resources["Page.Margin"] = margin;
    }

    private void Pic_Click(object sender, MouseButtonEventArgs e)
    {
        if (_url != null) MainWindow.OpenUrl(_url);
    }
}

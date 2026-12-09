using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Modexa.App.Services;
using Modexa.Core.I18n;
using Modexa.Core.Remote;

namespace Modexa.App.Views;

/// <summary>A clickable product banner (artwork + name + pitch) that opens the product page.</summary>
public partial class PromoBanner : UserControl
{
    private string? _url;
    private FeedCard? _card;

    public PromoBanner() => InitializeComponent();

    /// <summary>Shows a card of the feed (or a built-in one): its picture, title, pitch and the page it opens.</summary>
    public async void SetCard(FeedCard card)
    {
        _card = card;
        _url = card.Url;
        TitleText.Text = card.Title?.Pick(Loc.Instance.IsRtl) ?? "";
        BodyText.Text = card.Text?.Pick(Loc.Instance.IsRtl) ?? "";
        Cursor = _url != null ? Cursors.Hand : Cursors.Arrow;
        LinkRow.Visibility = _url != null ? Visibility.Visible : Visibility.Collapsed;
        var shown = card;
        var img = await FeedService.LoadCardImageAsync(card, 416);
        await Dispatcher.InvokeAsync(() =>
        {
            if (!ReferenceEquals(_card, shown)) return; // another card was set meanwhile
            Art.Source = img; // a banner still works without its picture
        });
    }

    private void Open()
    {
        if (_url != null) MainWindow.OpenUrl(_url);
    }

    private void Root_Click(object sender, MouseButtonEventArgs e) => Open();

    private void Root_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space) { Open(); e.Handled = true; }
    }

    private void Root_MouseEnter(object sender, MouseEventArgs e) => Hover(true);

    private void Root_MouseLeave(object sender, MouseEventArgs e) => Hover(false);

    private void Hover(bool on)
    {
        Frame.SetResourceReference(Border.BorderBrushProperty, on ? "Stroke.Accent" : "Stroke.Subtle");
        Frame.SetResourceReference(Border.BackgroundProperty, on ? "Bg.Elevated" : "Bg.Panel");
        if (!SystemParameters.ClientAreaAnimation) return;
        Lift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(on ? -2 : 0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase() });
    }

    /// <summary>Clips the artwork to the card's rounded corners (on whichever side it sits).</summary>
    private void Frame_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var r = new Rect(0, 0, Math.Max(0, Frame.ActualWidth - 2), Math.Max(0, Frame.ActualHeight - 2));
        ((Grid)Frame.Child).Clip = new RectangleGeometry(r, 13, 13);
    }
}

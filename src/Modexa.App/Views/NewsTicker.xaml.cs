using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Modexa.App.Services;
using Modexa.Core.I18n;
using Modexa.Core.Remote;

namespace Modexa.App.Views;

/// <summary>
/// The news crawl under the title bar: the site's latest articles (up to ten; a game's own when it has some) sliding along, each a
/// link. It moves the way the language reads (Persian: to the right, English: to the left) and stops while the mouse is over it.
/// </summary>
public partial class NewsTicker : UserControl
{
    private const double PixelsPerSecond = 52;
    private string? _game;
    private Storyboard? _storyboard;
    private double _builtFor = -1;

    public NewsTicker()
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
            Stop();
        };
    }

    /// <summary>The game whose page is shown (its feed key), or null for the home page and the other pages.</summary>
    public void SetGame(string? gameKey)
    {
        _game = gameKey;
        Rebuild();
    }

    private void Stop()
    {
        _storyboard?.Stop(this);
        _storyboard = null;
        Mover.RenderTransform = new TranslateTransform();
    }

    private void Rebuild()
    {
        Stop();
        Strip.Children.Clear();
        _builtFor = -1;
        var items = FeedService.Feed.NewsFor(_game);
        if (items.Count == 0) { Bar.Visibility = Visibility.Collapsed; return; }
        Bar.Visibility = Visibility.Visible;
        // Wait for the first layout: the crawl needs the width it slides across.
        Dispatcher.BeginInvoke(new Action(Build), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void Track_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Bar.Visibility == Visibility.Visible && Math.Abs(e.NewSize.Width - _builtFor) > 1) Build();
    }

    private static bool IsPersian(string s) => s.Any(c => c is >= '؀' and <= 'ۿ');

    private void Build()
    {
        double view = Track.ActualWidth;
        var items = FeedService.Feed.NewsFor(_game);
        if (view <= 0 || items.Count == 0) return;
        Stop();
        Strip.Children.Clear();
        _builtFor = view;

        bool rtl = Loc.Instance.IsRtl;
        Strip.FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        // One round: every article, a dot between them. Repeated until it is wider than the window, then shown twice (a seamless loop).
        void AddRound()
        {
            foreach (var item in items)
            {
                var link = new TextBlock
                {
                    Text = item.Title, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,
                    FlowDirection = IsPersian(item.Title) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                    ToolTip = item.Url, Tag = item.Url
                };
                link.SetResourceReference(TextBlock.ForegroundProperty, "Text.Secondary");
                link.MouseEnter += (_, _) => { link.TextDecorations = TextDecorations.Underline; link.SetResourceReference(TextBlock.ForegroundProperty, "Accent"); };
                link.MouseLeave += (_, _) => { link.TextDecorations = null; link.SetResourceReference(TextBlock.ForegroundProperty, "Text.Secondary"); };
                link.MouseLeftButtonUp += (_, e) => { MainWindow.OpenUrl((string)link.Tag); e.Handled = true; };
                Strip.Children.Add(link);

                var dot = new System.Windows.Shapes.Ellipse { Width = 5, Height = 5, Margin = new Thickness(22, 0, 22, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
                dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Accent");
                Strip.Children.Add(dot);
            }
        }

        double round = 0;
        int rounds = 0;
        do
        {
            AddRound();
            rounds++;
            Strip.Measure(new Size(double.PositiveInfinity, 34));
            round = Strip.DesiredSize.Width;
        }
        while (round < view + 40 && rounds < 12);
        double one = round;
        for (int i = 0, n = Strip.Children.Count; i < n; i++) // the second copy: what the loop slides into
            Strip.Children.Add(Clone(Strip.Children[i]));
        Strip.Measure(new Size(double.PositiveInfinity, 34));

        Mover.RenderTransform = new TranslateTransform(rtl ? -one : 0, 0);
        if (!SystemParameters.ClientAreaAnimation) return;
        var slide = new DoubleAnimation(rtl ? -one : 0, rtl ? 0 : -one, TimeSpan.FromSeconds(Math.Max(8, one / PixelsPerSecond)))
        { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(slide, 30);
        Storyboard.SetTarget(slide, Mover);
        Storyboard.SetTargetProperty(slide, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.X)"));
        _storyboard = new Storyboard();
        _storyboard.Children.Add(slide);
        _storyboard.Begin(this, true);
    }

    /// <summary>The same link or dot again (the strip holds two rounds).</summary>
    private static UIElement Clone(UIElement e)
    {
        if (e is TextBlock t)
        {
            var copy = new TextBlock
            {
                Text = t.Text, FontSize = t.FontSize, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,
                FlowDirection = t.FlowDirection, ToolTip = t.ToolTip, Tag = t.Tag
            };
            copy.SetResourceReference(TextBlock.ForegroundProperty, "Text.Secondary");
            copy.MouseEnter += (_, _) => { copy.TextDecorations = TextDecorations.Underline; copy.SetResourceReference(TextBlock.ForegroundProperty, "Accent"); };
            copy.MouseLeave += (_, _) => { copy.TextDecorations = null; copy.SetResourceReference(TextBlock.ForegroundProperty, "Text.Secondary"); };
            copy.MouseLeftButtonUp += (_, ev) => { MainWindow.OpenUrl((string)copy.Tag); ev.Handled = true; };
            return copy;
        }
        var d = (System.Windows.Shapes.Ellipse)e;
        var dot = new System.Windows.Shapes.Ellipse { Width = d.Width, Height = d.Height, Margin = d.Margin, VerticalAlignment = VerticalAlignment.Center, Opacity = d.Opacity };
        dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Accent");
        return dot;
    }

    private void Track_MouseEnter(object sender, MouseEventArgs e) => _storyboard?.Pause(this);

    private void Track_MouseLeave(object sender, MouseEventArgs e) => _storyboard?.Resume(this);
}

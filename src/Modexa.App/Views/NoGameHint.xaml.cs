using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Modexa.App.Services;
using Modexa.Core.I18n;

namespace Modexa.App.Views;

/// <summary>The subtle line under "Don't have the game?" on a game's page (text and link set on the mod site).</summary>
public partial class NoGameHint : UserControl
{
    private string _url = "";

    public NoGameHint()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            FeedService.Changed -= Refresh;
            FeedService.Changed += Refresh;
            Loc.Instance.LanguageChanged -= Refresh;
            Loc.Instance.LanguageChanged += Refresh;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            FeedService.Changed -= Refresh;
            Loc.Instance.LanguageChanged -= Refresh;
        };
    }

    private void Refresh()
    {
        var info = FeedService.Feed.HintInfo();
        string text = info.Text.Pick(Loc.Instance.IsRtl);
        _url = info.Url;
        Line.Text = text;
        Line.ToolTip = _url;
        Visibility = info.Show && text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Line_Click(object sender, MouseButtonEventArgs e)
    {
        if (_url.Length > 0) MainWindow.OpenUrl(_url);
    }
}

using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace Modexa.App.Views;

/// <summary>The tab strip of a game's page. Tab 0: prepare for mods · 1: installed mods · 2: suggested mods.</summary>
public partial class GameTabBar : UserControl
{
    public const int Prepare = 0, Mods = 1, Suggested = 2;

    public GameTabBar() => InitializeComponent();

    /// <summary>Raised when the user picks a tab (or <see cref="Select"/> does).</summary>
    public event Action<int>? SelectionChanged;

    public int Selected { get; private set; }

    public void Select(int tab)
    {
        var button = tab switch { Mods => TabMods, Suggested => TabSuggested, _ => TabPrepare };
        button.IsChecked = true;
    }

    /// <summary>How many mods are installed (shown on the tab); null hides the number.</summary>
    public void SetModsCount(int? count)
    {
        ModsCount.Visibility = count is > 0 ? Visibility.Visible : Visibility.Collapsed;
        ModsCountText.Text = count?.ToString(CultureInfo.InvariantCulture) ?? "";
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        // (While the page loads, the first tab is ticked before its Tag is read.)
        if (sender is not RadioButton { Tag: string text } || !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int tab)) return;
        if (tab == Selected && IsLoaded) return;
        Selected = tab;
        SelectionChanged?.Invoke(tab);
    }
}

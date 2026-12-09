using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Modexa.Core.Games;
using Modexa.Core.Remote;

namespace Modexa.App.Services;

/// <summary>
/// The mod site's feed for the UI: fetched in the background at start and every 20 minutes, kept for offline use, and announced
/// (on the UI thread) when it changes. Pictures are downloaded once and decoded off the UI thread.
/// </summary>
public static class FeedService
{
    private static DispatcherTimer? _timer;
    private static bool _started;

    public static AppFeed Feed => AppFeedStore.Current;

    /// <summary>Raised on the UI thread after a fresh feed arrived.</summary>
    public static event Action? Changed;

    public static void Start()
    {
        if (_started) return;
        _started = true;
        var dispatcher = Application.Current.Dispatcher;
        AppFeedStore.Changed += () => dispatcher.BeginInvoke(new Action(() => Changed?.Invoke()));
        _ = Task.Run(() => AppFeedStore.RefreshAsync());
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMinutes(20) };
        _timer.Tick += (_, _) => _ = Task.Run(() => AppFeedStore.RefreshAsync());
        _timer.Start();
    }

    /// <summary>A picture of the feed (downloaded when needed) as an image, or null.</summary>
    public static async Task<ImageSource?> LoadImageAsync(string? url, int? decodeWidth = null)
    {
        string? file = await Task.Run(() => FeedImages.GetAsync(url));
        return file == null ? null : await Task.Run(() => Decode(file, decodeWidth));
    }

    /// <summary>The picture of a card: its own, else the built-in artwork of that card.</summary>
    public static async Task<ImageSource?> LoadCardImageAsync(FeedCard card, int? decodeWidth = null)
    {
        if (!string.IsNullOrWhiteSpace(card.Image) && await LoadImageAsync(card.Image, decodeWidth) is { } own) return own;
        string? asset = card.Asset ?? FeedDefaults.AssetFor(card.Id);
        return asset == null ? null : LoadAsset(asset);
    }

    /// <summary>An image inside the app ("assets/promo/menyoofa.jpg").</summary>
    public static ImageSource? LoadAsset(string asset)
    {
        try
        {
            var img = new BitmapImage(new Uri($"pack://application:,,,/Modexa;component/{asset}"));
            img.Freeze();
            return img;
        }
        catch { return null; }
    }

    private static ImageSource? Decode(string file, int? decodeWidth)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(file);
            if (decodeWidth is > 0) bmp.DecodePixelWidth = decodeWidth.Value;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            try { File.Delete(file); } catch { } // not a picture: fetched again next time
            return null;
        }
    }

    /// <summary>The key of a game's page in the feed (null for pages that are not a game's).</summary>
    public static string? KeyOf(GameId id) => FeedKeys.Of(id);
}

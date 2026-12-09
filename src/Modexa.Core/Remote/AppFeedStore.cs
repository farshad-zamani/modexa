using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Modexa.Core.Diagnostics;

namespace Modexa.Core.Remote;

/// <summary>
/// The feed of the mod site: the last good copy is kept on disk (so the app shows the same things offline), and a fresh one is
/// fetched in the background. Whatever the site can't give, the built-in defaults of <see cref="AppFeed"/> cover.
/// </summary>
public static class AppFeedStore
{
    private const long MaxBytes = 2 * 1024 * 1024;
    private static readonly object Gate = new();
    private static AppFeed? _current;

    /// <summary>Raised (on a worker thread) after a fresh feed was fetched.</summary>
    public static event Action? Changed;

    /// <summary>When the feed was last asked for (UTC), to not ask again and again.</summary>
    public static DateTime LastAskUtc { get; private set; }

    private static string CacheFile => Path.Combine(AppPaths.CacheDir, "feed.json");

    /// <summary>The feed to show now: the last good copy, or an empty one (all defaults).</summary>
    public static AppFeed Current
    {
        get
        {
            lock (Gate) return _current ??= LoadCached();
        }
    }

    private static AppFeed LoadCached()
    {
        try
        {
            if (File.Exists(CacheFile) && AppFeed.Parse(File.ReadAllText(CacheFile, Encoding.UTF8)) is { } feed) return feed;
        }
        catch { }
        return AppFeed.Empty;
    }

    /// <summary>Asks the site for a fresh feed. False when it couldn't be reached or sent something that isn't a feed (nothing changes then).</summary>
    public static async Task<bool> RefreshAsync(string? url = null, CancellationToken ct = default)
    {
        LastAskUtc = DateTime.UtcNow;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Modexa/" + Endpoints.AppVersion);
            http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            using var resp = await http.GetAsync(url ?? Endpoints.Feed, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;
            if (resp.Content.Headers.ContentLength > MaxBytes) return false;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[16384];
            int n;
            while ((n = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
            {
                buffer.Write(chunk, 0, n);
                if (buffer.Length > MaxBytes) return false;
            }
            string json = Encoding.UTF8.GetString(buffer.ToArray()).TrimStart('﻿');
            var feed = AppFeed.Parse(json);
            if (feed == null) return false;

            lock (Gate) _current = feed;
            try
            {
                AppPaths.EnsureDir(AppPaths.CacheDir);
                AppPaths.WriteAllTextAtomic(CacheFile, json, new UTF8Encoding(false));
            }
            catch { /* the copy in memory is what counts */ }
            Changed?.Invoke();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Info("Feed: " + ex.Message);
            return false;
        }
    }

    /// <summary>Replaces the feed in memory (tests, previews).</summary>
    public static void Use(AppFeed feed)
    {
        lock (Gate) _current = feed;
        Changed?.Invoke();
    }
}

/// <summary>The pictures of the feed: downloaded once, kept on disk, refreshed when old.</summary>
public static class FeedImages
{
    private const long MaxBytes = 8 * 1024 * 1024;
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(12);
    private static string Dir => Path.Combine(AppPaths.CacheDir, "feed-img");

    /// <summary>Where a picture of this address is kept (it may not be downloaded yet).</summary>
    public static string PathFor(string url)
    {
        string ext = ".img";
        try
        {
            string e = Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant();
            if (e is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp") ext = e;
        }
        catch { }
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..20];
        return Path.Combine(Dir, hash + ext);
    }

    /// <summary>The picture on disk (downloaded now when missing or old), or null when there is none.</summary>
    public static async Task<string?> GetAsync(string? url, CancellationToken ct = default)
    {
        if (!FeedLinks.IsWeb(url)) return null;
        string file = PathFor(url!);
        try
        {
            bool have = File.Exists(file);
            if (have && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < MaxAge) return file;
            try
            {
                AppPaths.EnsureDir(Dir);
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Modexa/" + Endpoints.AppVersion);
                using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode || resp.Content.Headers.ContentLength > MaxBytes) return have ? file : null;
                string temp = file + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                try
                {
                    await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                    await using (var dst = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    {
                        var chunk = new byte[16384];
                        long total = 0;
                        int n;
                        while ((n = await src.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
                        {
                            total += n;
                            if (total > MaxBytes) throw new InvalidDataException("picture too large");
                            await dst.WriteAsync(chunk.AsMemory(0, n), ct).ConfigureAwait(false);
                        }
                    }
                    File.Move(temp, file, overwrite: true);
                }
                finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
                return file;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Info("Feed picture: " + ex.Message);
                return have ? file : null; // an old copy is better than none
            }
        }
        catch { return null; }
    }
}

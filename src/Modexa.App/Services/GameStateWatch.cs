using System.Windows;
using System.Windows.Threading;
using Modexa.Core.Diagnostics;
using Modexa.Core.Install;

namespace Modexa.App.Services;

/// <summary>
/// Notices that a game folder was changed by something else (a restored backup, a game update) so the open pages read it
/// again. It looks every couple of seconds and as soon as the window gets the focus back; a change is reported once the
/// folder has been still for two looks, so a restore that is still copying isn't read half-way. One noticed while the
/// user was elsewhere is reported once more when they come back: by then every file is in place.
/// </summary>
public static class GameStateWatch
{
    /// <summary>Raised on the UI thread with the game folder that changed.</summary>
    public static event Action<string>? Changed;

    private static readonly Dictionary<string, (string Mark, int Writes)> Seen = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> Pending = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Again = new(StringComparer.OrdinalIgnoreCase);
    private static Window? _window;
    private static DispatcherTimer? _timer;
    private static bool _looking;

    public static bool Is(string? folder, string changed)
        => folder != null && InstalledModsStore.SameFolder(folder, changed);

    public static void Start(Window window)
    {
        if (_timer != null) return;
        _window = window;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => { if (window.WindowState != WindowState.Minimized) Look(); };
        window.Activated += (_, _) =>
        {
            foreach (var folder in Again.ToList()) Changed?.Invoke(folder);
            Again.Clear();
            Look();
        };
        window.Closed += (_, _) => { _timer?.Stop(); _timer = null; };
        _timer.Start();
        Look();
    }

    private static async void Look()
    {
        if (_looking) return;
        _looking = true;
        try
        {
            // While Modexa itself is changing a folder, its pages refresh by themselves.
            var now = await Task.Run(() => GameState.KnownFolders()
                .Where(f => !FolderChanges.InScope(f))
                .Select(f => (Folder: f, Writes: GameState.Writes(f), Mark: GameState.Signature(f)))
                .ToList());
            foreach (var (folder, writes, mark) in now)
            {
                if (mark == "busy") continue;
                // Seen for the first time, or written by Modexa itself (its pages show that already).
                if (!Seen.TryGetValue(folder, out var before) || before.Writes != writes)
                {
                    Seen[folder] = (mark, writes);
                    Pending.Remove(folder);
                    continue;
                }
                if (before.Mark == mark) { Pending.Remove(folder); continue; }
                if (!Pending.TryGetValue(folder, out var last) || last != mark) { Pending[folder] = mark; continue; }
                if (ModActions.IsRunning || FolderChanges.InScope(folder)) continue;
                Seen[folder] = (mark, writes);
                Pending.Remove(folder);
                if (_window is { IsActive: false }) Again.Add(folder);
                Changed?.Invoke(folder);
            }
        }
        catch (Exception ex) { Log.Error("Watch the game folders", ex); }
        finally { _looking = false; }
    }
}

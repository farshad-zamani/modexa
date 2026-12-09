using System.Windows;
using Modexa.App.Views;
using Modexa.Core.Download;
using Modexa.Core.I18n;
using Modexa.Core.Prepare;
using Modexa.Core.Remote;

namespace Modexa.App.Services;

/// <summary>
/// What a suggested mod's button does. A link to a page opens the user's browser. A link to a file is downloaded (again only when the
/// site's copy changed) and installed by the very same installer as any mod the user gives — so it is read by its structure, shown if it
/// needs a question, recorded, and can be turned off and removed like the rest.
/// </summary>
public static class SuggestedActions
{
    public static async Task<ModResult> InstallAsync(FeedCard card, GameTarget target, IInstallHost host, Window owner, CancellationToken ct)
    {
        string title = card.Title?.Pick(Loc.Instance.IsRtl) ?? card.FileName ?? "";
        string name = card.FileName ?? "mod";
        var progress = new Progress<DownloadProgress>(p => host.ShowBusy(
            PrepareBusy.Phase(new PrepareProgress(PreparePhase.Downloading, p.Percent, p.BytesReceived, p.TotalBytes ?? 0, name), copyStep: false) with { Title = title }));
        string file;
        try
        {
            (file, _) = await BundleCache.GetAsync(new BundleEntry { Url = card.Url }, progress, ct);
        }
        catch (OperationCanceledException) { return new ModResult(false, "", Cancelled: true); }
        catch (Exception ex)
        {
            Modexa.Core.Diagnostics.Log.Error("Suggested download", ex);
            return new ModResult(false, $"{Loc.Instance["Dl_Failed"]}\n{ex.Message}");
        }

        var phase = new Progress<InstallPhase>(p =>
        {
            if (p.Key == InstallPhase.Hide) host.HideBusy();
            else host.ShowBusy(p with { Title = p.Title ?? title });
        });
        var results = await ModInstallService.InstallManyAsync(new[] { file }, target, owner, phase, confirm: false);
        return ModInstallService.Summarize(results);
    }
}

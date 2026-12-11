using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using Modexa.App.Views;
using Modexa.Core;
using Modexa.Core.Diagnostics;
using Modexa.Core.Engine;
using Modexa.Core.Format;
using Modexa.Core.Games;
using Modexa.Core.I18n;
using Modexa.Core.Install;
using Modexa.Core.Licensing;
using Modexa.Core.Prepare;
using Modexa.Core.Rpf;

namespace Modexa.App.Services;

public sealed record ModResult(bool Success, string Message, ModInstallRecord? Record = null, bool Cancelled = false);

/// <summary>
/// Progress of an install for the page's busy card: a localized phase key, a percentage when known,
/// a detail line (file / archive, sizes), the step ("Package 1 of 2"), and the mod's name and icon.
/// </summary>
public readonly record struct InstallPhase(string Key, int? Percent = null, string? Detail = null, string? Step = null,
    string? Title = null, byte[]? Icon = null)
{
    /// <summary>Phase key that tells the page to hide its busy overlay (a dialog is about to show).</summary>
    public const string Hide = "__hide";

    public static implicit operator InstallPhase(string key) => new(key);
}

/// <summary>The game a mod is installed into (always chosen on that game's page).</summary>
public sealed record GameTarget(GameId Id, string Folder, string Title, GameEdition Edition)
{
    public bool IsGtaV => Id is GameId.GtaV or GameId.GtaVEnhanced;
    public bool IsCyberpunk => Id == GameId.Cyberpunk2077;
    public bool IsGta4 => Id == GameId.GtaIV;
    public bool IsRdr2 => Id == GameId.RedDeadRedemption2;

    /// <summary>Games whose mods are read by their structure (archives, folders, mod files): free, every edition.</summary>
    public bool UsesStructure => IsCyberpunk || IsGta4 || IsRdr2;

    /// <summary>The game key written into .mxa headers by the packer.</summary>
    public string MxaKey => Id switch
    {
        GameId.GtaV or GameId.GtaVEnhanced => "GtaV",
        GameId.GtaSanAndreas => "GtaSa",
        GameId.GtaIV => "GtaIV",
        GameId.RedDeadRedemption1 => "Rdr1",
        GameId.RedDeadRedemption2 => "Rdr2",
        GameId.Cyberpunk2077 => "Cp2077",
        _ => Id.ToString()
    };

    public bool Accepts(MxaInfo info)
        => string.Equals(info.Game, MxaKey, StringComparison.OrdinalIgnoreCase)
           || string.Equals(info.Game, Id.ToString(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Every install and uninstall, driven from a game's page:
///
///   .oiv / .oivs (all tiers)  -> public OIV installer (read straight from the zip), fully recorded
///                                for an exact uninstall; several files are installed in name order
///                                (part 1, part 2, …) after one confirmation.
///   .mxa (licensed)           -> license for THIS product -> licensed module -> key for the product -> install.
///   any other mod (Pro)       -> the Pro module lists it, the user ticks what to install.
///   uninstall (all tiers)     -> <see cref="ModUninstaller"/> plays the install record back in reverse.
///
/// UI prompts run on the UI thread; all file work runs on worker threads.
/// </summary>
public static class ModInstallService
{
    public static readonly string[] OivExtensions = { ".oiv", ".oivs" };
    public static readonly string[] RawExtensions = { ".rpf", ".zip", ".rar", ".7z" };
    /// <summary>Single game files a mod may be (placed by hand when Modexa can't tell where they go).</summary>
    public static readonly string[] LooseExtensions =
    {
        ".ytd", ".yft", ".ydr", ".ydd", ".ybn", ".ymap", ".ytyp", ".ycd", ".ymt", ".ynv", ".awc", ".gxt2",
        ".meta", ".xml", ".dat", ".asi", ".dll", ".ini"
    };

    /// <summary>Single files a structure-read mod may be (an ASI plugin, its settings, an IMG archive…): several dropped together are one mod.</summary>
    public static readonly string[] StructureLooseExtensions = { ".asi", ".dll", ".ini", ".cfg", ".dat", ".xml", ".json", ".lua", ".img" };

    /// <summary>
    /// What a game's page accepts: Modexa packages everywhere; on GTA V also OpenIV packages and (Pro) any mod; on Cyberpunk 2077, Red Dead
    /// Redemption 2 and GTA IV archives, folders and (not Cyberpunk) single mod files, and on GTA IV OpenIV packages.
    /// </summary>
    public static bool IsInstallable(string path, GameTarget? target)
    {
        if (path.EndsWith(MxaFile.Extension, StringComparison.OrdinalIgnoreCase)) return true;
        if (target?.IsCyberpunk == true) return CyberpunkMods.IsArchive(path) || Directory.Exists(path);
        if (target is { IsGta4: true } or { IsRdr2: true })
            return GameMods.IsArchive(path) || Directory.Exists(path) || IsLooseStructure(path)
                   || (target.IsGta4 && OivExtensions.Any(x => path.EndsWith(x, StringComparison.OrdinalIgnoreCase)));
        return (target?.IsGtaV ?? true)
               && (OivExtensions.Concat(RawExtensions).Concat(LooseExtensions).Any(x => path.EndsWith(x, StringComparison.OrdinalIgnoreCase))
                   || Directory.Exists(path));
    }

    private static bool IsLoose(string path)
        => File.Exists(path) && LooseExtensions.Any(x => path.EndsWith(x, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Installs several files in name order (so a split mod goes part 1, part 2, …). OpenIV packages
    /// are confirmed together, once.
    /// </summary>
    /// <param name="confirm">False when the user already chose to install (e.g. enabling a disabled mod).</param>
    public static Task<List<ModResult>> InstallManyAsync(IReadOnlyList<string> paths, GameTarget target, Window owner,
        IProgress<InstallPhase>? phase, bool confirm = true)
        => FolderChanges.RunAsync(target.Folder, () => InstallManyCoreAsync(paths, target, owner, phase, confirm));

    private static async Task<List<ModResult>> InstallManyCoreAsync(IReadOnlyList<string> paths, GameTarget target, Window owner,
        IProgress<InstallPhase>? phase, bool confirm)
    {
        var ordered = paths.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(Path.GetFileName, NaturalComparer.Instance).ToList();
        if (target.UsesStructure)
        {
            // Everything that isn't a Modexa package is read together and shown in one list.
            var packages = ordered.Where(p => p.EndsWith(MxaFile.Extension, StringComparison.OrdinalIgnoreCase)).ToList();
            var all = new List<ModResult>();
            var others = ordered.Except(packages).ToList();
            if (others.Count > 0) all.AddRange(await InstallStructuredAsync(others, target, owner, phase, confirm));
            foreach (var m in packages) all.Add(await InstallAsync(m, target, owner, phase, confirm));
            return all;
        }
        var oivs = target.IsGtaV ? ordered.Where(OivInstaller.IsPackageFile).ToList() : new List<string>();
        // Several loose game files dropped together (adder.yft + adder.ytd) are one mod: one list, one place.
        var loose = target.IsGtaV ? ordered.Where(IsLoose).ToList() : new List<string>();
        if (loose.Count < 2) loose.Clear();
        var results = new List<ModResult>();
        if (oivs.Count > 0) results.AddRange(await InstallOivAsync(oivs, target, phase, confirm));
        if (loose.Count > 0) results.Add(await InstallLooseAsync(loose, target, owner, phase));
        foreach (var p in ordered.Except(oivs).Except(loose))
            results.Add(await InstallAsync(p, target, owner, phase, confirm));
        return results;
    }

    /// <summary>Loose files read as one folder (named after the first file), like a mod folder.</summary>
    private static async Task<ModResult> InstallLooseAsync(IReadOnlyList<string> files, GameTarget target, Window owner, IProgress<InstallPhase>? phase)
    {
        string work = NewWorkDir("loose");
        try
        {
            string dir = Path.Combine(work, Path.GetFileNameWithoutExtension(files[0]));
            Directory.CreateDirectory(dir);
            await Task.Run(() => { foreach (var f in files) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), overwrite: true); });
            return await InstallRawAsync(dir, target, owner, phase);
        }
        finally
        {
            CleanupLater(work);
        }
    }

    /// <summary>Routes a file to the right installer for <paramref name="target"/>.</summary>
    public static Task<ModResult> InstallAsync(string path, GameTarget target, Window owner, IProgress<InstallPhase>? phase, bool confirm = true)
        => FolderChanges.RunAsync(target.Folder, () => InstallOneAsync(path, target, owner, phase, confirm));

    private static async Task<ModResult> InstallOneAsync(string path, GameTarget target, Window owner, IProgress<InstallPhase>? phase, bool confirm)
    {
        if (path.EndsWith(MxaFile.Extension, StringComparison.OrdinalIgnoreCase))
            return await InstallPackageAsync(path, target, owner, phase, confirm);
        if (target.UsesStructure)
            return Summarize(await InstallStructuredAsync(new[] { path }, target, owner, phase, confirm));
        if (!target.IsGtaV)
            return Fail("Mods_UnsupportedHere");
        if (OivInstaller.IsPackageFile(path))
            return (await InstallOivAsync(new[] { path }, target, phase)).FirstOrDefault() ?? new ModResult(false, "", Cancelled: true);
        return await InstallRawAsync(path, target, owner, phase);
    }

    // ---- OIV (Free) ------------------------------------------------------------------------------

    public static async Task<List<ModResult>> InstallOivAsync(IReadOnlyList<string> paths, GameTarget target, IProgress<InstallPhase>? phase,
        bool confirm = true)
    {
        if (!await GameProcess.EnsureClosedAsync(target.Folder)) return new() { new ModResult(false, "", Cancelled: true) };
        // GTA V: OpenIV packages install into the mods folder, which the game reads only once it is prepared for mods.
        if (!target.IsGta4 && !await Task.Run(() => PrepareService.IsReadyForMods(target.Folder))) return new() { Fail("Mods_NeedsPrepared") };
        // GTA IV: the package's files go where FusionFix reads them (when it is installed); a package that edits IMG archives is refused.
        var layout = target.IsGta4 ? OivLayout.Gta4 : OivLayout.Gta5;
        bool fusion = target.IsGta4 && await Task.Run(() => Gta4.HasFusionFix(target.Folder));

        // 1) What each package says about itself (only assembly.xml is read: instant even for GBs).
        phase?.Report("Oiv_Reading");
        var items = new List<(string Path, OivPackageInfo Info)>();
        foreach (var path in paths)
        {
            try { items.Add((path, await Task.Run(() => OivInstaller.Inspect(path, layout, fusion)))); }
            catch (Exception ex) when (ex is ModInstallException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return new() { new ModResult(false, Loc.Instance.Format("Oiv_Invalid", $"{Path.GetFileName(path)}: {ex.Message}")) };
            }
        }
        string NameOf((string Path, OivPackageInfo Info) i)
            => string.IsNullOrWhiteSpace(i.Info.Name) ? Path.GetFileNameWithoutExtension(i.Path) : i.Info.Name;
        // Parts always in their order (part 1, 2, 3…), whatever order the files came in.
        // (part 1, 2, 3… however the files write it: "PART ONE", "p2", "3.", "Package.4"…)
        items = ModParts.InInstallOrder(items, i => Path.GetFileName(i.Path));

        // A mod's own OpenIV uninstaller is never installed: in Modexa a mod is removed with "Remove mod".
        var uninstallers = items.Where(i => i.Info.IsUninstaller).ToList();
        if (uninstallers.Count > 0)
        {
            phase?.Report(new InstallPhase(InstallPhase.Hide));
            DialogWindow.Show(Loc.Instance.Format("Oiv_Uninstaller", string.Join("\n", uninstallers.Select(u => "• " + NameOf(u) + "  —  ‎" + Path.GetFileName(u.Path)))),
                DialogKind.Warning);
            items = items.Except(uninstallers).ToList();
            if (items.Count == 0) return new() { new ModResult(false, "", Cancelled: true) };
        }

        // 2) Several packages: the user ticks which ones to install (some are optional, or alternatives
        //    that must not be installed together).
        var (free, drive) = FreeSpace(target.Folder);
        if (items.Count > 1 && confirm)
        {
            phase?.Report(new InstallPhase(InstallPhase.Hide));
            var checks = items.Select(i => new DialogWindow.CheckItem(
                // Each by its file name (what the user sees in the folder) and the folder it is in. Several files given: all ticked.
                Path.GetFileName(i.Path) + (string.IsNullOrWhiteSpace(i.Info.Version) ? "" : "  ·  v" + i.Info.Version), null, Checked: true, Badge: "OIV",
                Location: ShortFolder(Path.GetDirectoryName(Path.GetFullPath(i.Path))))).ToList();
            var picked = DialogWindow.ChooseMany(Loc.Instance["Oiv_Choose_Title"], Loc.Instance.Format("Oiv_Choose_Many", items.Count, target.Title),
                checks, Loc.Instance["Common_Install"], image: items[0].Info.Icon);
            if (picked == null || picked.Count == 0) return new() { new ModResult(false, "", Cancelled: true) };
            items = picked.Select(p => items[p]).ToList();
            confirm = false; // the tick list was the confirmation
        }

        // 3) Disk space: copies of the game archives the packages edit + their content.
        long needed = await Task.Run(() => items.Sum(i => OivInstaller.SpaceNeeded(i.Info, target.Folder)));
        phase?.Report(new InstallPhase(InstallPhase.Hide));
        if (free >= 0 && needed > free)
        {
            DialogWindow.Show(Loc.Instance.Format("Oiv_NoSpace", Size(needed), drive, Size(free)), DialogKind.Warning);
            return new() { new ModResult(false, "", Cancelled: true) };
        }
        var first = items[0];
        var lines = new List<string>();
        if (items.Count == 1)
        {
            lines.Add(Loc.Instance.Format("Oiv_Confirm", NameOf(first), target.Title));
            if (!string.IsNullOrWhiteSpace(first.Info.Version)) lines.Add(Loc.Instance.Format("Oiv_Version", first.Info.Version));
            if (!string.IsNullOrWhiteSpace(first.Info.Author)) lines.Add(Loc.Instance.Format("Oiv_Author", first.Info.Author));
            if (!string.IsNullOrWhiteSpace(first.Info.Description))
                lines.Add("\n" + (first.Info.Description!.Length > 400 ? first.Info.Description[..400] + "…" : first.Info.Description));
        }
        else
        {
            lines.Add(Loc.Instance.Format("Oiv_Confirm_Many", items.Count, target.Title));
            foreach (var i in items)
                lines.Add($"• {NameOf(i)}{(string.IsNullOrWhiteSpace(i.Info.Version) ? "" : "  " + i.Info.Version)}  —  {Path.GetFileName(i.Path)}");
            if (items.Select(i => i.Info.Author).Distinct().Count() == 1 && !string.IsNullOrWhiteSpace(first.Info.Author))
                lines.Add(Loc.Instance.Format("Oiv_Author", first.Info.Author));
        }
        if (needed > 0 && free >= 0) lines.Add("\n" + Loc.Instance.Format("Oiv_Space", Size(needed), drive, Size(free)));
        if (confirm && !DialogWindow.Prompt(string.Join("\n", lines), Loc.Instance["Common_Install"], Loc.Instance["Common_Cancel"],
                DialogKind.Question, image: first.Info.Icon))
            return new() { new ModResult(false, "", Cancelled: true) };

        // 4) The same mod file installed here before (same file name) is replaced. Differently named
        //    files — e.g. the parts of a split mod — are always separate mods, never merged.
        var plan = new List<((string Path, OivPackageInfo Info) Item, ModInstallRecord? Replace)>();
        var installed = InstalledModsStore.ForFolder(target.Folder);
        foreach (var i in items)
        {
            var existing = installed.FirstOrDefault(r => OivInstaller.IsSamePackage(r, i.Path));
            if (existing != null && !DialogWindow.Confirm(Loc.Instance.Format("Oiv_Reinstall", NameOf(i)))) continue;
            plan.Add((i, existing));
        }

        // 5) Install, one package after the other, with one progress for each.
        var results = new List<ModResult>();
        for (int n = 0; n < plan.Count; n++)
        {
            var ((path, info), replace) = plan[n];
            string name = NameOf((path, info));
            string? step = plan.Count > 1 ? Loc.Instance.Format("Busy_Package", n + 1, plan.Count) : null;
            try
            {
                if (replace != null)
                {
                    phase?.Report(new InstallPhase("Mods_Uninstalling", null, replace.Source, step, name, info.Icon));
                    var un = await Task.Run(() => ModUninstaller.Uninstall(replace));
                    if (!un.Success) { results.Add(new ModResult(false, UninstallMessage(un))); continue; }
                }

                phase?.Report(new InstallPhase("Oiv_Phase_Install", 0, Path.GetFileName(path), step, name, info.Icon));
                var record = NewRecord(target, path, name);
                var progress = new Progress<OivProgress>(p => phase?.Report(new InstallPhase(
                    p.Copying ? "Oiv_Phase_Copy" : "Oiv_Phase_Install", Percent(p.Done, p.Total),
                    Detail(p.Current, p.Done, p.Total), step, name, info.Icon)));
                await Task.Run(() =>
                {
                    OivInstaller.Apply(path, target.Folder, record, new OivApplyOptions { Progress = progress, Layout = layout, FusionFix = fusion });
                    InstalledModsStore.Add(record);
                });
                results.Add(Success(record));
            }
            catch (ModInstallException ex)
            {
                Log.Error("OIV install", ex);
                results.Add(new ModResult(false, $"{name}: {InstallMessage(ex)}"));
            }
            catch (Exception ex)
            {
                Log.Error("OIV install", ex);
                results.Add(new ModResult(false, $"{name}: {Loc.Instance["Dl_Failed"]}\n{ex.Message}"));
            }
        }
        if (results.Count == 0) results.Add(new ModResult(false, "", Cancelled: true));
        return results;
    }

    // ---- licensed .mxa ---------------------------------------------------------------------------

    public static async Task<ModResult> InstallPackageAsync(string mxaPath, GameTarget target, Window owner, IProgress<InstallPhase>? phase, bool confirm = true)
    {
        if (!await Task.Run(() => MxaFile.IsMxaFile(mxaPath)))
            return Fail("Mxa_NotPackage");

        MxaInfo info;
        try { info = await Task.Run(() => MxaFile.ReadInfo(mxaPath)); }
        catch { return Fail("Mxa_Corrupt"); }

        // The package must be for this game (and this GTA V edition, when it names one).
        if (!target.Accepts(info))
            return new ModResult(false, Loc.Instance.Format("Mxa_WrongGame", info.Game, target.Title));
        if (target.IsGtaV && Enum.TryParse<GameEdition>(info.Edition, true, out var ed) && ed != GameEdition.Unknown && ed != target.Edition)
            return new ModResult(false, Loc.Instance.Format("Mxa_WrongEdition", ed == GameEdition.Enhanced ? "GTA V Enhanced" : "GTA V Legacy"));
        // Add-ons and OpenIV packages go into the mods folder; purchased mods need the mod loader — all need a prepared game.
        if (target.IsGtaV && (info.ModType is MxaModType.Oiv or MxaModType.Addon || info.Licensed)
            && !await Task.Run(() => PrepareService.IsReadyForMods(target.Folder)))
            return Fail("Mods_NeedsPrepared");
        // What is about to be installed is shown first: a file opened from Explorer is never installed unseen.
        if (confirm && !DialogWindow.Prompt(PackageDescription(info, target), Loc.Instance["Common_Install"], Loc.Instance["Common_Cancel"], DialogKind.Question,
                image: info.IconBytes))
            return new ModResult(false, "", Cancelled: true);
        if (!await GameProcess.EnsureClosedAsync(target.Folder)) return new ModResult(false, "", Cancelled: true);

        // A free Modexa mod: no license, no engine — every edition installs it.
        if (!info.Licensed) return await InstallFreePackageAsync(mxaPath, info, target, phase);

        // 1) A license for this product. Each paid mod is its own product with its own key.
        var license = LicenseStore.ForProduct(info.ProductId);
        if (license == null)
        {
            phase?.Report(new InstallPhase(InstallPhase.Hide));
            var dlg = new LicenseWindow(LicensePurpose.Product, prompt: info.Name, productId: info.ProductId) { Owner = owner };
            if (dlg.ShowDialog() != true)
                return Fail("License_Required");
            ThemeService.Raise(dlg.ActivatedTier); // first license: Free -> Plus
            license = LicenseStore.ForProduct(info.ProductId);
            if (license == null) return Fail("License_Required");
        }

        try
        {
            // 2) The engine (Plus build is enough; a Pro user already has the superset).
            byte[]? picture = info.IconBytes;
            phase?.Report(new InstallPhase("Engine_Downloading", null, null, null, info.Name, picture));
            string engineKey = LicenseStore.Best()?.Key ?? license.Key;
            var engine = await Task.Run(() => EngineModule.EnsureAsync(engineKey, LicenseTier.Plus));

            // 3) The product's content key — the server only issues it if the license covers the product.
            phase?.Report(new InstallPhase("Dl_Verifying", null, null, null, info.Name, picture));
            byte[] contentKey = await Task.Run(() => EngineModule.GetContentKeyAsync(info.ProductId, license.Key));

            // 4) Add-ons edit mods\update\update.rpf: create it now, with visible progress.
            bool needsRpf = target.IsGtaV && info.ModType == MxaModType.Addon;
            int steps = needsRpf && !await Task.Run(() => ModsArchives.IsReady(target.Folder)) ? 3 : 2, at = 0;
            string Step(int i) => Loc.Instance.Format("Busy_Step", i, steps);
            if (steps == 3)
            {
                string? error = await EnsureModsArchiveAsync(target.Folder, ModsArchives.UpdateRpf, phase, Step(++at), info.Name);
                if (error != null) return new ModResult(false, error);
            }

            // 5) Decrypt + install inside the engine, on a worker thread.
            int unpackStep = ++at, installStep = ++at;
            var progress = new Progress<EngineProgress>(p => phase?.Report(new InstallPhase(
                p.Stage == EngineStage.Unpacking ? "Mxa_Phase_Unpack" : "Oiv_Phase_Install",
                Percent(p.Done, p.Total), Detail(p.Current, p.Done, p.Total),
                Step(p.Stage == EngineStage.Unpacking ? unpackStep : installStep), info.Name, picture)));
            phase?.Report(new InstallPhase("Mxa_Phase_Unpack", 0, null, Step(unpackStep), info.Name, picture));
            string work = NewWorkDir("unpack");
            try
            {
                var record = await Task.Run(() =>
                {
                    var rec = engine.InstallPackage(mxaPath, contentKey, target.Folder, info.Game, work, progress);
                    Stamp(rec, target, mxaPath, info.Name);
                    rec.Author ??= string.IsNullOrWhiteSpace(info.Author) ? null : info.Author;
                    ModBackups.SaveIcon(rec, picture);
                    InstalledModsStore.Add(rec);
                    return rec;
                });
                return Success(record);
            }
            finally
            {
                CleanupLater(work);
            }
        }
        catch (LicenseGateException ex)
        {
            Log.Error("Install gate", ex);
            return new ModResult(false, LicenseWindow.GateMessage(ex));
        }
        catch (ModInstallException ex)
        {
            Log.Error("Install", ex);
            return new ModResult(false, InstallMessage(ex));
        }
        catch (Exception ex)
        {
            Log.Error("Install", ex);
            return new ModResult(false, $"{Loc.Instance["Dl_Failed"]}\n{ex.Message}");
        }
    }

    /// <summary>What a Modexa package is, for the question before it is installed: name, author, type, free or purchased.</summary>
    private static string PackageDescription(MxaInfo info, GameTarget target)
    {
        var lines = new List<string> { Loc.Instance.Format("Mxa_Confirm", info.Name, target.Title) };
        if (!string.IsNullOrWhiteSpace(info.Author)) lines.Add(Loc.Instance.Format("Oiv_Author", info.Author));
        lines.Add(Loc.Instance[info.ModType switch { MxaModType.Addon => "Mxa_Type_Addon", MxaModType.Oiv => "Mxa_Type_Oiv", _ => "Mxa_Type_Loose" }]);
        lines.Add(Loc.Instance[info.Licensed ? "Mxa_Kind_Paid" : "Mxa_Kind_Free"]);
        return string.Join("\n", lines);
    }

    /// <summary>Installs a free (unlicensed) .mxa: the public package reader, in every edition.</summary>
    private static async Task<ModResult> InstallFreePackageAsync(string mxaPath, MxaInfo info, GameTarget target, IProgress<InstallPhase>? phase)
    {
        if (ConfirmReplaceSame(mxaPath, target) is { } cancelled) return cancelled;
        byte[]? picture = info.IconBytes;
        var progress = new Progress<EngineProgress>(p => phase?.Report(new InstallPhase(
            p.Stage == EngineStage.Unpacking ? "Mxa_Phase_Unpack" : "Oiv_Phase_Install",
            Percent(p.Done, p.Total), Detail(p.Current, p.Done, p.Total), null, info.Name, picture)));
        phase?.Report(new InstallPhase("Mxa_Phase_Unpack", 0, null, null, info.Name, picture));
        string work = NewWorkDir("unpack");
        try
        {
            var record = await Task.Run(() =>
            {
                var rec = FreePackageInstaller.Install(mxaPath, target.Folder, info.Game, work, progress);
                Stamp(rec, target, mxaPath, info.Name);
                rec.Author ??= string.IsNullOrWhiteSpace(info.Author) ? null : info.Author;
                ModBackups.SaveIcon(rec, picture);
                InstalledModsStore.Add(rec);
                return rec;
            });
            return Success(record);
        }
        catch (ModInstallException ex)
        {
            Log.Error("Free package", ex);
            return new ModResult(false, InstallMessage(ex));
        }
        catch (ModsArchiveException ex)
        {
            Log.Error("Free package", ex);
            return new ModResult(false, Loc.Instance.Format("Mods_NotPrepared", ModsArchiveMessages.For(ex)));
        }
        catch (Exception ex)
        {
            Log.Error("Free package", ex);
            return new ModResult(false, $"{Loc.Instance["Dl_Failed"]}\n{ex.Message}");
        }
        finally
        {
            CleanupLater(work);
        }
    }

    /// <summary>The same package file installed here before: replaced after asking (null = go on).</summary>
    private static ModResult? ConfirmReplaceSame(string path, GameTarget target)
    {
        string source = Path.GetFileName(path);
        var same = InstalledModsStore.ForFolder(target.Folder).FirstOrDefault(r => r.Setup == null
            && string.Equals(r.Source, source, StringComparison.OrdinalIgnoreCase));
        if (same == null) return null;
        if (!DialogWindow.Confirm(Loc.Instance.Format("Oiv_Reinstall", DisplayName(same)))) return new ModResult(false, "", Cancelled: true);
        var un = ModUninstaller.Uninstall(same);
        return un.Success ? null : new ModResult(false, UninstallMessage(un));
    }

    // ---- Cyberpunk 2077 (free, every edition) ----------------------------------------------------

    /// <summary>
    /// Asks which patch the user's Cyberpunk 2077 is (when Modexa can't tell from the game's files) and remembers the answer for
    /// that build. Null = cancelled.
    /// </summary>
    public static string? AskCyberpunkPatch(string gameFolder, IReadOnlyList<string> patches)
    {
        string? raw = CyberpunkPatch.RawVersion(gameFolder);
        string? chosen = DialogWindow.ChooseFromList(Loc.Instance["Cp_PickPatch_Title"], Loc.Instance.Format("Cp_PickPatch", raw ?? "?"),
            patches.Select(p => (p, "v" + p)).ToList(), selected: null, primaryText: Loc.Instance["Common_OK"]);
        if (chosen != null && raw != null) CyberpunkPatch.Remember?.Invoke(raw, chosen);
        return chosen;
    }

    // ---- mods read by their structure (Cyberpunk 2077, Red Dead Redemption 2, GTA IV — free, every edition) ----------------

    /// <summary>One line of the list the user ticks: a mod Modexa read from what was given, or (GTA IV) an OpenIV package.</summary>
    private sealed class Found
    {
        public GameModItem? Item { get; init; }
        public string? OivPath { get; init; }
        public string Source { get; init; } = "";
        public string Label { get; init; } = "";
        public string? Badge { get; init; }
        public string? Detail { get; init; }
        public bool Refused { get; init; }
    }

    private static string StructureKey(GameTarget t) => t.IsCyberpunk ? "Cp2077" : t.IsGta4 ? Gta4Mods.GameKey : Rdr2Mods.GameKey;

    private static Func<string, bool> StructureProtected(GameTarget t)
        => t.IsCyberpunk ? d => CyberpunkMods.IsProtected(d) : t.IsGta4 ? d => Gta4Mods.IsProtected(d) : d => Rdr2Mods.IsProtected(d);

    /// <summary>
    /// The places a game offers for something whose place the user gives. <paramref name="archives"/> (GTA IV) are the game's
    /// archives, offered first for files that only live inside one.
    /// </summary>
    private static IReadOnlyList<(string Label, string Value)>? PlaceChoices(GameTarget t, IReadOnlyList<string>? archives = null)
    {
        var set = t.IsGta4 ? Gta4Mods.PlaceChoices : t.IsRdr2 ? Rdr2Mods.PlaceChoices : null;
        var list = set?.Select(c => (Loc.Instance[c.Key], c.Folder.Length == 0 ? "\\" : c.Folder)).ToList();
        if (list != null && archives is { Count: > 0 })
            list.InsertRange(0, archives.Select(a => (Loc.Instance.Format("Mods_PlaceArchive", a), a)));
        return list;
    }

    /// <summary>The places offered for one item: its game's folders, and for files that live inside archives the game's archives too.</summary>
    private static async Task<IReadOnlyList<(string Label, string Value)>?> PlacesForAsync(GameModItem item, GameTarget target)
        => PlaceChoices(target, target.IsGta4 && item.ImgBound ? await Task.Run(() => ImgInstaller.FindArchives(target.Folder)) : null);

    private static bool IsLooseStructure(string path)
        => File.Exists(path) && StructureLooseExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>
    /// Mods for a game that installs them by their structure, given as archives, folders, single mod files (and, for GTA IV, OpenIV
    /// packages): Modexa reads what is inside each, shows everything found in ONE list (ticked when several files were given), and
    /// installs what stays ticked in one go. Anything it can't be sure about is never installed by guessing: the user says where it goes.
    /// </summary>
    private static async Task<List<ModResult>> InstallStructuredAsync(IReadOnlyList<string> paths, GameTarget target, Window owner,
        IProgress<InstallPhase>? phase, bool confirm)
    {
        if (target.IsGta4 && !Gta4.IsSupported(target.Folder))
            return new() { new ModResult(false, Loc.Instance.Format("Gta4_Unsupported", Gta4.VersionText(target.Folder) ?? Loc.Instance["Gta4_VersionUnknown"], Gta4.SupportedText)) };
        // Red Dead Redemption 2's mods are loaded by the Mod Runner (Lenny's Mod Loader + the ASI loader): without it nothing would load.
        if (target.IsRdr2 && !await Task.Run(() => Rdr2Mods.IsReady(target.Folder))) return new() { Fail("Mods_NeedsPrepared") };
        if (!await GameProcess.EnsureClosedAsync(target.Folder)) return new() { new ModResult(false, "", Cancelled: true) };

        string work = NewWorkDir("mods");
        try
        {
            var dispatcher = Application.Current.Dispatcher;
            string? AskPassword(string archive) => dispatcher.Invoke(() =>
            {
                phase?.Report(new InstallPhase(InstallPhase.Hide));
                return DialogWindow.AskText(Loc.Instance["Raw_Password_Title"], Loc.Instance.Format("Raw_Password", archive),
                    secret: true, primaryText: Loc.Instance["Common_OK"]);
            });

            bool fusion = target.IsGta4 && await Task.Run(() => Gta4.HasFusionFix(target.Folder));
            string? patch = target.IsCyberpunk ? await Task.Run(() => CyberpunkPatch.Detect(target.Folder)) : null;

            var oivs = target.IsGta4 ? paths.Where(OivInstaller.IsPackageFile).ToList() : new List<string>();
            var inputs = paths.Except(oivs).ToList();
            // Several mod files dropped together (a .asi and its .ini…) are one mod, read as a folder.
            var loose = inputs.Where(IsLooseStructure).ToList();
            string? looseFirst = null;
            if (loose.Count > 0)
            {
                looseFirst = loose[0];
                string dir = Path.Combine(work, "loose", GameMods.SafeName(Path.GetFileNameWithoutExtension(loose[0])));
                Directory.CreateDirectory(dir);
                await Task.Run(() => { foreach (var f in loose) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), overwrite: true); });
                inputs = inputs.Except(loose).Append(dir).ToList();
            }

            var found = new List<Found>();
            GameModPlanKind? problem = null;
            var wrongVersions = new List<string>();
            string wrongTitle = "";
            bool cancelledPatch = false;
            var errors = new List<string>();

            // 1) What each thing given holds.
            foreach (var input in inputs)
            {
                string source = Path.GetFileName(input.TrimEnd('\\', '/'));
                string title = Directory.Exists(input) ? source : Path.GetFileNameWithoutExtension(source);
                phase?.Report(new InstallPhase("Raw_Scanning", null, source, null, title));
                var unpacked = new Progress<int>(p => phase?.Report(new InstallPhase("Mods_Unpacking", p, source, null, title)));

                async Task<GameModPlan> PlanOne(string path, string name, string planTitle)
                {
                    string dir = await Task.Run(() => target.IsCyberpunk ? CyberpunkMods.Unpack(path, work, unpacked, AskPassword)
                        : target.IsGta4 ? Gta4Mods.Unpack(path, work, unpacked, AskPassword)
                        : Rdr2Mods.Unpack(path, work, unpacked, AskPassword));
                    GameModPlan Read(string? p) => target.IsCyberpunk ? CyberpunkMods.Plan(dir, planTitle, p)
                        : target.IsGta4 ? Gta4Mods.Plan(dir, planTitle, fusion) : Rdr2Mods.Plan(dir, planTitle);
                    var plan = await Task.Run(() => Read(patch));
                    if (plan.Kind == GameModPlanKind.NeedsPatch)
                    {
                        // A mod made per patch and the game's patch isn't known: asked once, remembered for this build.
                        phase?.Report(new InstallPhase(InstallPhase.Hide));
                        patch = AskCyberpunkPatch(target.Folder, plan.Versions);
                        if (patch != null) plan = await Task.Run(() => Read(patch));
                        else cancelledPatch = true;
                    }
                    bool fromLoose = looseFirst != null && Directory.Exists(path) && path.StartsWith(Path.Combine(work, "loose"), StringComparison.OrdinalIgnoreCase);
                    foreach (var item in plan.Items)
                    {
                        item.SourceName = fromLoose ? Path.GetFileName(looseFirst!) : name;
                        item.SourcePath = fromLoose ? looseFirst! : FullPath(path) ?? path;
                    }
                    return plan;
                }

                var plans = new List<GameModPlan>();
                try
                {
                    var main = await PlanOne(input, source, title);
                    // A folder of downloads that are not unpacked yet: each archive in it is read instead.
                    if (Directory.Exists(input) && main.Items.All(i => i.NeedsPlace)
                        && Directory.GetFiles(input).Any(GameMods.IsArchive))
                    {
                        foreach (var a in Directory.GetFiles(input).Where(GameMods.IsArchive).OrderBy(Path.GetFileName, NaturalComparer.Instance))
                            plans.Add(await PlanOne(a, Path.GetFileName(a), Path.GetFileNameWithoutExtension(a)));
                    }
                    else plans.Add(main);
                }
                catch (ModInstallException ex)
                {
                    Log.Error("Read mod", ex);
                    errors.Add(ex.Message);
                    continue;
                }

                foreach (var plan in plans)
                {
                    if (plan.Kind == GameModPlanKind.WrongVersion) { problem = plan.Kind; wrongVersions.AddRange(plan.Versions); wrongTitle = title; }
                    foreach (var item in plan.Items)
                        found.Add(new Found
                        {
                            Item = item, Source = item.SourceName, Label = item.Title, Badge = item.Badge ?? (item.Version != null ? "v" + item.Version : null),
                            Detail = item.Detail, Refused = item.Refused
                        });
                }
            }

            // OpenIV packages (GTA IV): listed like any other mod. One that edits the game's IMG archives, or is a mod's own uninstaller, is shown, not installed.
            foreach (var oiv in oivs.OrderBy(Path.GetFileName, NaturalComparer.Instance))
            {
                string? detail = null;
                string label = Path.GetFileName(oiv);
                try
                {
                    var info = await Task.Run(() => OivInstaller.Inspect(oiv, OivLayout.Gta4, fusion));
                    if (!string.IsNullOrWhiteSpace(info.Version)) label += "  ·  v" + info.Version;
                    if (info.IsUninstaller) detail = Loc.Instance["Raw_IsUninstaller"];
                    else if (info.Archives.Count > 0) detail = Loc.Instance["Oiv_ImgUnsupported"];
                }
                catch (Exception ex) when (ex is ModInstallException or IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    detail = Loc.Instance.Format("Oiv_Invalid", $"{Path.GetFileName(oiv)}: {ex.Message}");
                }
                found.Add(new Found { OivPath = oiv, Source = Path.GetFileName(oiv), Label = label, Badge = "OIV", Detail = detail, Refused = detail != null });
            }

            phase?.Report(new InstallPhase(InstallPhase.Hide));
            if (found.Count == 0)
            {
                if (problem == GameModPlanKind.WrongVersion)
                    return new() { new ModResult(false, Loc.Instance.Format("Cp_Mod_WrongVersion", wrongTitle,
                        string.Join(Loc.Instance.IsRtl ? "، " : ", ", wrongVersions.Distinct()), patch ?? "?")) };
                if (cancelledPatch) return new() { new ModResult(false, "", Cancelled: true) };
                if (errors.Count > 0) return new() { new ModResult(false, string.Join("\n", errors)) };
                return new() { Fail(paths.Count == 1 && Directory.Exists(paths[0]) ? "Raw_NoModsFolder" : "Raw_NoModsFile") };
            }

            // 2) The user sees what was found and what goes where, in one list.
            string gameLabel = Loc.Instance["Raw_GameFolder"];
            bool many = paths.Count > 1;
            var places = PlaceChoices(target);
            // Files that only live inside a game archive (GTA IV) are offered the game's archives to go into.
            var archivePlaces = target.IsGta4 && found.Any(f => f.Item is { ImgBound: true })
                ? PlaceChoices(target, await Task.Run(() => ImgInstaller.FindArchives(target.Folder))) : places;
            // So many parts that some surely do the same job: nothing is ticked for the user, and they are told to go one part at a time.
            bool crowded = GameMods.IsCrowded(found.Select(f => (f.Label, f.Item?.Location)).ToList());
            var checks = found.Select(f => new DialogWindow.CheckItem(f.Label, f.Detail, Enabled: !f.Refused,
                Checked: many && !crowded && !f.Refused && f.Item is not { NeedsPlace: true } ? true : null,
                Badge: f.Badge,
                Location: ShortFolder(many ? (f.Item?.Location is { Length: > 0 } l ? f.Source + "\\" + l.Replace('/', '\\') : f.Source) : f.Item?.Location?.Replace('/', '\\')),
                Targets: f.Item?.Targets(gameLabel).ToList(),
                PlaceRequired: f.Item is { NeedsPlace: true }, CanPlace: f.Item is { CanPlace: true },
                PlaceChoices: f.Item is { ImgBound: true } ? archivePlaces : places)).ToList();
            string first = Path.GetFileName(paths[0].TrimEnd('\\', '/'));
            int selectable = found.Count(f => !f.Refused);
            if (confirm || found.Count > 1 || selectable == 0 || found.Any(f => f.Item is { NeedsPlace: true }))
            {
                string message = many
                    ? Loc.Instance.Format("Mods_Found_Many", paths.Count, target.Title)
                    : Loc.Instance.Format(selectable == 1 ? "Raw_Found_One" : "Raw_Found", first, target.Title);
                if (crowded) message += "\n\n" + Loc.Instance["Mods_Crowded"];
                var choice = DialogWindow.ChooseList(Loc.Instance["Raw_Found_Title"], message, checks, Loc.Instance["Common_Install"]);
                if (choice == null || choice.Picked.Count == 0) return new() { new ModResult(false, "", Cancelled: true) };
                return await InstallFoundAsync(choice.Picked.Select(i => (found[i], choice.Places.TryGetValue(i, out var p) ? p : null)).ToList(),
                    target, phase, errors);
            }
            return await InstallFoundAsync(found.Where(f => !f.Refused).Select(f => (f, (string?)null)).ToList(), target, phase, errors);
        }
        finally
        {
            CleanupLater(work);
        }
    }

    /// <summary>Installs what stayed ticked: OpenIV packages first (as one group), then each mod, in the order of the list.</summary>
    private static async Task<List<ModResult>> InstallFoundAsync(IReadOnlyList<(Found Found, string? Place)> chosen, GameTarget target,
        IProgress<InstallPhase>? phase, IReadOnlyList<string> notes)
    {
        var results = new List<ModResult>();
        var oivs = chosen.Where(c => c.Found.OivPath != null).Select(c => c.Found.OivPath!).ToList();
        if (oivs.Count > 0) results.AddRange(await InstallOivAsync(oivs, target, phase, confirm: false));

        var mods = chosen.Where(c => c.Found.Item != null).ToList();
        for (int i = 0; i < mods.Count; i++)
        {
            var (f, place) = mods[i];
            var item = f.Item!;
            string? step = mods.Count > 1 ? Loc.Instance.Format("Busy_Package", i + 1, mods.Count) : null;
            if (!await ReplaceSameAsync(item.Title, item.SourcePath, target, phase, step)) { results.Add(new ModResult(false, "", Cancelled: true)); continue; }
            var progress = new Progress<OivProgress>(p => phase?.Report(new InstallPhase("Dl_Installing", Percent(p.Done, p.Total),
                Detail(p.Current, p.Done, p.Total), step, item.Title)));
            phase?.Report(new InstallPhase("Dl_Installing", 0, null, step, item.Title));
            // A place given by the user wins over the one Modexa chose (the "install somewhere else" button).
            results.Add(item.NeedsPlace || place != null
                ? await InstallAtPlaceAsync(item, place, target, phase, step, progress)
                : await RunStructuredAsync(item, target, () => target.IsGta4
                    ? Gta4Mods.Install(item, target.Folder, progress)
                    : GameMods.Install(item, target.Folder, StructureKey(target), StructureProtected(target), progress)));
        }
        foreach (var note in notes) results.Add(new ModResult(false, note));
        return results;
    }

    private static async Task<ModResult> RunStructuredAsync(GameModItem item, GameTarget target, Func<ModInstallRecord> install)
    {
        try
        {
            var record = await Task.Run(() =>
            {
                var rec = install();
                Stamp(rec, target, item.SourcePath, item.Title);
                rec.Name = item.Title;
                InstalledModsStore.Add(rec);
                return rec;
            });
            return Success(record);
        }
        catch (ModInstallException ex)
        {
            Log.Error("Mod install", ex);
            return new ModResult(false, $"{item.Title}: {InstallMessage(ex)}");
        }
        catch (Exception ex)
        {
            Log.Error("Mod install", ex);
            return new ModResult(false, $"{item.Title}: {Loc.Instance["Dl_Failed"]}\n{ex.Message}");
        }
    }

    /// <summary>
    /// Installs an item at the place the user gave. When that place isn't acceptable nothing was installed: the reason is shown and
    /// the user may give another place.
    /// </summary>
    private static async Task<ModResult> InstallAtPlaceAsync(GameModItem item, string? place, GameTarget target, IProgress<InstallPhase>? phase,
        string? step, IProgress<OivProgress> progress)
    {
        while (true)
        {
            if (string.IsNullOrWhiteSpace(place)) return new ModResult(false, "", Cancelled: true);
            phase?.Report(new InstallPhase("Dl_Installing", null, place.Trim(), step, item.Title));
            try
            {
                var p = place;
                var record = await Task.Run(() =>
                {
                    var rec = target.IsGta4
                        ? Gta4Mods.InstallAt(item, p, target.Folder, progress)
                        : GameMods.InstallAt(item, p, target.Folder, StructureKey(target), StructureProtected(target), progress);
                    Stamp(rec, target, item.SourcePath, item.Title);
                    rec.Name = item.Title;
                    InstalledModsStore.Add(rec);
                    return rec;
                });
                return Success(record);
            }
            catch (ModInstallException ex)
            {
                Log.Info("Manual install refused: " + ex.Message);
                phase?.Report(new InstallPhase(InstallPhase.Hide));
                var choices = await PlacesForAsync(item, target);
                var again = DialogWindow.ChooseList(Loc.Instance["Raw_Manual_Title"], ex.Message,
                    new[] { new DialogWindow.CheckItem(item.Title, item.Detail, PlaceRequired: true, PlaceChoices: choices) },
                    Loc.Instance["Common_Install"]);
                place = again != null && again.Places.TryGetValue(0, out var np) ? np : null;
            }
            catch (Exception ex)
            {
                Log.Error("Manual install", ex);
                return new ModResult(false, $"{item.Title}: {Loc.Instance["Dl_Failed"]}\n{ex.Message}");
            }
        }
    }

    /// <summary>
    /// Pro-only: installs any other mod (an archive, a folder or an add-on). The user sees what it holds
    /// and ticks what to install. Nothing is installed blindly.
    /// </summary>
    public static async Task<ModResult> InstallRawAsync(string path, GameTarget target, Window owner, IProgress<InstallPhase>? phase)
    {
        if (!await GameProcess.EnsureClosedAsync(target.Folder)) return new ModResult(false, "", Cancelled: true);
        var pro = await GetProEngineAsync(owner, phase);
        if (pro == null) return Fail("Pro_Required");
        string source = Path.GetFileName(path.TrimEnd('\\', '/'));
        string title = Directory.Exists(path) ? source : Path.GetFileNameWithoutExtension(source);

        string work = NewWorkDir("raw");
        try
        {
            // 1) What is in it. A protected archive the shop's passwords don't open: the user is asked.
            phase?.Report(new InstallPhase("Raw_Scanning", null, source, null, title));
            var unpacked = new Progress<int>(p => phase?.Report(new InstallPhase("Mods_Unpacking", p, source, null, title)));
            var dispatcher = Application.Current.Dispatcher;
            string? AskPassword(string archive) => dispatcher.Invoke(() =>
            {
                phase?.Report(new InstallPhase(InstallPhase.Hide));
                return DialogWindow.AskText(Loc.Instance["Raw_Password_Title"], Loc.Instance.Format("Raw_Password", archive),
                    secret: true, primaryText: Loc.Instance["Common_OK"]);
            });
            ModPlan plan;
            try { plan = await Task.Run(() => pro.Plan(path, work, unpacked, AskPassword)); }
            catch (ModInstallException ex)
            {
                Log.Error("Read mod", ex);
                return new ModResult(false, ex.Message);
            }

            // 2) The user sees everything found and ticks what to install.
            phase?.Report(new InstallPhase(InstallPhase.Hide));
            var packages = ModParts.InInstallOrder(plan.Items.Where(i => i.Kind == ModPlanKind.Package), i => Path.GetFileName(i.Path ?? i.Title));
            var others = plan.Items.Where(i => i.Kind is ModPlanKind.Licensed or ModPlanKind.Mod or ModPlanKind.Manual).ToList();
            var refused = plan.Items.Where(i => i.Kind == ModPlanKind.Refused).ToList();
            if (packages.Count + others.Count == 0)
            {
                // Nothing that is a mod: say just that.
                return new ModResult(false, Loc.Instance[Directory.Exists(path) ? "Raw_NoModsFolder" : "Raw_NoModsFile"]);
            }
            var shown = packages.Concat(others).Concat(refused).ToList();
            var checks = shown.Select(i => new DialogWindow.CheckItem(i.Title, i.Detail, Enabled: i.Kind != ModPlanKind.Refused,
                Badge: i.Badge, Location: i.Location,
                Targets: i.Targets.Select(t => (t.Name, t.Destination)).ToList(),
                PlaceRequired: i.Kind == ModPlanKind.Manual, CanPlace: i.CanPlace)).ToList();
            int selectable = checks.Count(c => c.Enabled);
            // Many parts at once: some surely do the same job. The user is told to give the main folder first, then each optional one.
            bool crowded = GameMods.IsCrowded(shown.Select(i => (i.Title, (string?)i.Location)).ToList());
            var choice = DialogWindow.ChooseList(Loc.Instance["Raw_Found_Title"],
                Loc.Instance.Format(selectable == 1 ? "Raw_Found_One" : "Raw_Found", source, target.Title)
                    + (crowded ? "\n\n" + Loc.Instance["Mods_Crowded"] : ""),
                checks, Loc.Instance["Common_Install"]);
            if (choice == null || choice.Picked.Count == 0) return new ModResult(false, "", Cancelled: true);
            var chosen = choice.Picked.Select(i => (Item: shown[i], Place: choice.Places.TryGetValue(i, out var pl) ? pl : null)).ToList();

            // 3) Install each, in order.
            var results = new List<ModResult>();
            var oivs = chosen.Where(c => c.Item.Kind == ModPlanKind.Package).Select(c => c.Item.Path!).ToList();
            if (oivs.Count > 0) results.AddRange(await InstallOivAsync(oivs, target, phase, confirm: false));
            foreach (var c in chosen.Where(c => c.Item.Kind == ModPlanKind.Licensed))
                results.Add(await InstallPackageAsync(c.Item.Path!, target, owner, phase, confirm: false));
            var mods = chosen.Where(c => c.Item.Kind is ModPlanKind.Mod or ModPlanKind.Manual).ToList();
            if (mods.Any(m => m.Item.NeedsModsArchive && m.Place == null) && !await Task.Run(() => PrepareService.IsReadyForMods(target.Folder)))
            {
                results.Add(Fail("Mods_NeedsPrepared"));
                mods.RemoveAll(m => m.Item.NeedsModsArchive && m.Place == null);
            }
            if (mods.Any(m => m.Item.NeedsModsArchive && m.Place == null))
            {
                // Add-ons are registered in mods\update\update.rpf: make that copy first, with progress.
                string? error = await EnsureModsArchiveAsync(target.Folder, ModsArchives.UpdateRpf, phase, null, title);
                if (error != null) { results.Add(new ModResult(false, error)); mods.RemoveAll(m => m.Item.NeedsModsArchive && m.Place == null); }
            }
            for (int i = 0; i < mods.Count; i++)
            {
                string? step = mods.Count > 1 ? Loc.Instance.Format("Busy_Package", i + 1, mods.Count) : null;
                var (item, place) = mods[i];
                results.Add(place == null && item.Kind == ModPlanKind.Mod
                    ? await InstallPlannedAsync(pro, plan, item, path, target, phase, step)
                    : await InstallAtPlaceAsync(pro, plan, item, place, path, target, phase, step));
            }
            return Summarize(results);
        }
        finally
        {
            CleanupLater(work);
        }
    }

    /// <summary>Installs one listed mod (replacing the same mod installed before).</summary>
    private static async Task<ModResult> InstallPlannedAsync(IProModEngine pro, ModPlan plan, ModPlanItem item, string sourcePath,
        GameTarget target, IProgress<InstallPhase>? phase, string? step)
    {
        if (!await ReplaceSameAsync(item.Title, sourcePath, target, phase, step)) return new ModResult(false, "", Cancelled: true);
        phase?.Report(new InstallPhase("Dl_Installing", null, item.Location, step, item.Title));
        return await RunEngineAsync(item.Title, sourcePath, target, () => pro.Install(plan, item, target.Folder, "GtaV"));
    }

    /// <summary>
    /// Installs an item at the place the user gave (or, when that place isn't certain, asks again with
    /// the reason): files whose place Modexa can't tell, or a mod the user places elsewhere.
    /// </summary>
    private static async Task<ModResult> InstallAtPlaceAsync(IProModEngine pro, ModPlan plan, ModPlanItem item, string? place, string sourcePath,
        GameTarget target, IProgress<InstallPhase>? phase, string? step)
    {
        if (!await ReplaceSameAsync(item.Title, sourcePath, target, phase, step)) return new ModResult(false, "", Cancelled: true);
        while (true)
        {
            if (string.IsNullOrWhiteSpace(place)) return new ModResult(false, "", Cancelled: true);
            // A place inside the mods folder or an archive only works once the game is prepared for mods.
            if ((place.Contains(".rpf", StringComparison.OrdinalIgnoreCase) || place.TrimStart('\\', '/').StartsWith("mods", StringComparison.OrdinalIgnoreCase))
                && !await Task.Run(() => PrepareService.IsReadyForMods(target.Folder)))
                return Fail("Mods_NeedsPrepared");
            phase?.Report(new InstallPhase("Dl_Installing", null, place.Trim(), step, item.Title));
            try
            {
                var p = place;
                var record = await Task.Run(() =>
                {
                    var rec = pro.InstallAt(plan, item, p, target.Folder, "GtaV");
                    Stamp(rec, target, sourcePath, item.Title);
                    rec.Name = item.Title;
                    InstalledModsStore.Add(rec);
                    return rec;
                });
                return Success(record);
            }
            catch (ModInstallException ex)
            {
                // Not certain: nothing was installed. Say why and let the user correct the place.
                Log.Info("Manual install refused: " + ex.Message);
                phase?.Report(new InstallPhase(InstallPhase.Hide));
                var again = DialogWindow.ChooseList(Loc.Instance["Raw_Manual_Title"], ex.Message,
                    new[] { new DialogWindow.CheckItem(item.Title, item.Detail, Badge: item.Badge, Location: item.Location, PlaceRequired: true) },
                    Loc.Instance["Common_Install"]);
                place = again != null && again.Places.TryGetValue(0, out var np) ? np : null;
            }
            catch (Exception ex)
            {
                Log.Error("Manual install", ex);
                return new ModResult(false, $"{item.Title}: {Loc.Instance["Dl_Failed"]}\n{ex.Message}");
            }
        }
    }

    /// <summary>
    /// One short message for many results: "N mods installed" with their names, then what failed
    /// (with the reason) — never a wall of sentences.
    /// </summary>
    public static ModResult Summarize(IReadOnlyList<ModResult> results)
    {
        var shown = results.Where(r => !r.Cancelled).ToList();
        if (shown.Count == 0) return new ModResult(false, "", Cancelled: true);
        if (shown.Count <= 2) return new ModResult(shown.All(r => r.Success), string.Join("\n\n", shown.Select(r => r.Message)), shown.FirstOrDefault()?.Record);
        var ok = shown.Where(r => r.Success).ToList();
        var bad = shown.Where(r => !r.Success).ToList();
        var lines = new List<string>();
        if (ok.Count > 0)
        {
            lines.Add(Loc.Instance.Format("Mods_InstalledCount", ok.Count));
            lines.AddRange(ok.Select(r => "• " + (r.Record?.Name ?? FirstLine(r.Message))));
        }
        if (bad.Count > 0)
        {
            if (lines.Count > 0) lines.Add("");
            lines.Add(Loc.Instance.Format("Mods_FailedCount", bad.Count));
            lines.AddRange(bad.Select(r => "• " + FirstLine(r.Message)));
        }
        return new ModResult(bad.Count == 0, string.Join("\n", lines), ok.FirstOrDefault()?.Record);
    }

    private static string FirstLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? s;
    /// <summary>The same mod from the same file installed before: removed first (after asking). False = cancelled / failed.</summary>
    private static async Task<bool> ReplaceSameAsync(string title, string sourcePath, GameTarget target, IProgress<InstallPhase>? phase, string? step)
    {
        string source = Path.GetFileName(sourcePath.TrimEnd('\\', '/'));
        var same = InstalledModsStore.ForFolder(target.Folder).FirstOrDefault(r => r.Setup == null && r.ProductId == null && r.ModType != MxaModType.Oiv
            && string.Equals(r.Source, source, StringComparison.OrdinalIgnoreCase) && string.Equals(r.Name, title, StringComparison.OrdinalIgnoreCase));
        if (same == null) return true;
        phase?.Report(new InstallPhase(InstallPhase.Hide));
        if (!DialogWindow.Confirm(Loc.Instance.Format("Oiv_Reinstall", DisplayName(same)))) return false;
        phase?.Report(new InstallPhase("Mods_Uninstalling", null, same.Source, step, title));
        var un = await Task.Run(() => ModUninstaller.Uninstall(same));
        if (!un.Success) DialogWindow.Show(UninstallMessage(un), DialogKind.Warning);
        return un.Success;
    }

    private static async Task<ModResult> RunEngineAsync(string title, string sourcePath, GameTarget target, Func<ModInstallRecord> install)
    {
        try
        {
            var record = await Task.Run(() =>
            {
                var rec = install();
                Stamp(rec, target, sourcePath, title);
                rec.Name = title;
                InstalledModsStore.Add(rec);
                return rec;
            });
            return Success(record);
        }
        catch (ModInstallException ex)
        {
            Log.Error("Raw install", ex);
            return new ModResult(false, $"{title}: {InstallMessage(ex)}");
        }
        catch (Exception ex)
        {
            Log.Error("Raw install", ex);
            return new ModResult(false, $"{title}: {Loc.Instance["Dl_Failed"]}\n{ex.Message}");
        }
    }

    /// <summary>"D:\…\Optional Add-Ons\4. Parallax Roads" → "…\Optional Add-Ons\4. Parallax Roads": the last folders only.</summary>
    public static string? ShortFolder(string? dir, int keep = 3)
    {
        if (string.IsNullOrWhiteSpace(dir)) return null;
        var segs = dir.TrimEnd('\\', '/').Split('\\', '/').Where(s => s.Length > 0 && !s.EndsWith(':')).ToList();
        if (segs.Count == 0) return dir;
        return segs.Count <= keep ? string.Join("\\", segs) : "…\\" + string.Join("\\", segs.Skip(segs.Count - keep));
    }

    /// <summary>The loaded Pro module, fetching it for an existing PRO key or offering activation.</summary>
    private static async Task<IProModEngine?> GetProEngineAsync(Window owner, IProgress<InstallPhase>? phase)
    {
        // Pro features follow the verified license, not a file left on disk.
        if (ThemeService.CurrentTier == LicenseTier.Pro && EngineModule.Load() is IProModEngine loaded) return loaded;

        var best = LicenseStore.Best();
        if (best?.Tier == LicenseTier.Pro && ThemeService.CurrentTier == LicenseTier.Pro)
        {
            try
            {
                phase?.Report("Engine_Downloading");
                var e = await Task.Run(() => EngineModule.EnsureAsync(best.Key, LicenseTier.Pro));
                if (e is IProModEngine p) { ThemeService.Apply(LicenseTier.Pro); return p; }
            }
            catch (LicenseGateException ex)
            {
                DialogWindow.Show($"{Loc.Instance["Pro_EngineFailed"]}\n{LicenseWindow.GateMessage(ex)}", DialogKind.Warning);
                return null;
            }
        }

        phase?.Report(new InstallPhase(InstallPhase.Hide));
        var dlg = new LicenseWindow(LicensePurpose.Pro) { Owner = owner };
        if (dlg.ShowDialog() != true || dlg.ActivatedTier != LicenseTier.Pro) return null;
        ThemeService.Apply(LicenseTier.Pro);
        return EngineModule.Load() as IProModEngine;
    }

    // ---- uninstall (all tiers) -------------------------------------------------------------------

    /// <summary>
    /// Removes mods exactly as they were installed (newest first, e.g. both parts of a split mod).
    /// Returns a message for the user.
    /// </summary>
    public static async Task<ModResult> UninstallAsync(IReadOnlyList<ModInstallRecord> records, IProgress<InstallPhase>? phase = null)
    {
        if (records.Count == 0) return new ModResult(false, "", Cancelled: true);
        if (!await GameProcess.EnsureClosedAsync(records[0].GameFolder)) return new ModResult(false, "", Cancelled: true);
        var folders = records.Select(r => r.GameFolder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        await Task.Run(() => folders.ForEach(FolderChanges.Begin));
        try { return await UninstallCoreAsync(records, phase); }
        finally { await Task.Run(() => folders.ForEach(FolderChanges.End)); }
    }

    private static async Task<ModResult> UninstallCoreAsync(IReadOnlyList<ModInstallRecord> records, IProgress<InstallPhase>? phase)
    {
        var errors = new List<string>();
        var kept = new List<string>();
        long freed = 0;
        try
        {
            var ordered = records.OrderByDescending(r => r.InstalledUtc).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                var r = ordered[i];
                string title = DisplayName(r);
                string? stepText = ordered.Count > 1 ? Loc.Instance.Format("Busy_Package", i + 1, ordered.Count) : null;
                byte[]? icon = IconBytes(r);
                phase?.Report(new InstallPhase("Mods_Uninstalling", null, r.Source, stepText, title, icon));
                var step = new Progress<string>(s => phase?.Report(new InstallPhase("Mods_Uninstalling", null, s.Replace('/', '\\'), stepText, title, icon)));
                var result = await Task.Run(() => ModUninstaller.Uninstall(r, step));
                freed += result.FreedBytes;
                kept.AddRange(result.Kept);
                errors.AddRange(result.Errors.Select(e => ordered.Count > 1 ? $"{title}: {e}" : e));
            }
        }
        catch (Exception ex)
        {
            Log.Error("Uninstall", ex);
            return new ModResult(false, $"{Loc.Instance["Dl_Failed"]}\n{ex.Message}");
        }

        if (errors.Count > 0)
            return new ModResult(false, Loc.Instance.Format("Mods_UninstallIncomplete", string.Join("\n", errors.Take(6).Select(e => "• " + e))));
        string done = records.Count == 1
            ? Loc.Instance.Format("Mods_Uninstalled", DisplayName(records[0]))
            : Loc.Instance.Format("Mods_RemovedCount", records.Count) + "\n" + string.Join("\n", records.Select(r => "• " + DisplayName(r)));
        if (freed > 64L * 1024 * 1024) done += "\n\n" + Loc.Instance.Format("Mods_Freed", Size(freed));
        // Files another program changed after the mod wrote them are never deleted silently: name them.
        if (kept.Count > 0)
            done += "\n\n" + Loc.Instance.Format("Mods_KeptFiles", string.Join("\n", kept.Take(8).Select(k => "• ‎" + k))
                                                                     + (kept.Count > 8 ? $"\n… (+{kept.Count - 8})" : ""));
        return new ModResult(true, done);
    }

    public static Task<ModResult> UninstallAsync(ModInstallRecord record) => UninstallAsync(new[] { record });



    /// <summary>Installed records that are parts of the same split mod as <paramref name="record"/> (itself included).</summary>
    public static List<ModInstallRecord> PartsOf(ModInstallRecord record)
        => InstalledModsStore.ForFolder(record.GameFolder)
            .Where(r => r.Id == record.Id || ModParts.SameMod(record, r))
            .ToList();

    /// <summary>Deletes archive copies Modexa made that no installed mod uses any more.</summary>
    public static async Task<ModResult> FreeUnusedAsync(string gameFolder, IReadOnlyList<UnusedArchive> unused, IProgress<InstallPhase>? phase)
    {
        if (!await GameProcess.EnsureClosedAsync(gameFolder)) return new ModResult(false, "", Cancelled: true);
        var errors = new List<string>();
        long freed = 0;
        foreach (var u in unused)
        {
            phase?.Report(new InstallPhase("Mods_Uninstalling", null, u.Archive.Replace('/', '\\')));
            try
            {
                await Task.Run(() => ModsArchives.Release(gameFolder, u.Archive));
                freed += u.Bytes;
            }
            catch (Exception ex) { errors.Add($"{u.Archive}: {ex.Message}"); }
        }
        return errors.Count == 0
            ? new ModResult(true, Loc.Instance.Format("Mods_Freed", Size(freed)))
            : new ModResult(false, Loc.Instance.Format("Mods_UninstallIncomplete", string.Join("\n", errors.Take(6).Select(e => "• " + e))));
    }

    private static string UninstallMessage(UninstallResult result)
        => Loc.Instance.Format("Mods_UninstallIncomplete", string.Join("\n", result.Errors.Take(6).Select(e => "• " + e)));

    // ---- helpers ---------------------------------------------------------------------------------

    /// <summary>The name shown for a record (prepare steps in the current language).</summary>
    public static string DisplayName(ModInstallRecord r) => r.Setup switch
    {
        Core.Prepare.PrepareStep.ModRunner when r.Game != "GtaV" => Loc.Instance["Simple_Step_Runner"],
        Core.Prepare.PrepareStep.ModRunner => Loc.Instance["GtaV_Step_ModRunner"],
        Core.Prepare.PrepareStep.GameConfig => Loc.Instance["GtaV_Step_GameConfig"],
        Core.Prepare.PrepareStep.Menu => Loc.Instance["GtaV_Step_Menu"],
        Core.Prepare.PrepareStep.AddonSpawner => Loc.Instance["GtaV_Step_Spawner"],
        Core.Prepare.PrepareStep.ScriptHook => Loc.Instance["Gta4_Step_ScriptHook"],
        Core.Prepare.PrepareStep.FusionFix => Loc.Instance["Gta4_Step_FusionFix"],
        _ => string.IsNullOrWhiteSpace(r.Name) ? "(mod)" : r.Name
    };

    private static byte[]? IconBytes(ModInstallRecord r)
    {
        try { return r.IconFile != null && File.Exists(r.IconFile) ? File.ReadAllBytes(r.IconFile) : null; }
        catch { return null; }
    }

    private static ModResult Fail(string key) => new(false, Loc.Instance[key]);

    private static int? Percent(long done, long total) => total > 0 ? (int)Math.Clamp(done * 100 / total, 0, 100) : null;

    /// <summary>"x64\audio\sfx\RADIO_02_POP.rpf  ·  3.2 GB / 17.5 GB"</summary>
    private static string? Detail(string? current, long done, long total)
    {
        string bytes = total > 0 ? $"{Size(done)} / {Size(total)}" : "";
        string where = string.IsNullOrEmpty(current) ? "" : current.Replace('/', '\\');
        return where.Length == 0 ? bytes : bytes.Length == 0 ? where : $"{where}  ·  {bytes}";
    }

    /// <summary>Human size, always with Latin digits ("3.2 GB").</summary>
    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0", CultureInfo.InvariantCulture) + " MB",
        >= 1L << 10 => (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB",
        _ => bytes.ToString(CultureInfo.InvariantCulture) + " B"
    };

    private static (long free, string drive) FreeSpace(string folder)
    {
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!);
            return d.IsReady ? (d.AvailableFreeSpace, d.Name.TrimEnd('\\')) : (-1, d.Name);
        }
        catch { return (-1, ""); }
    }

    private static ModInstallRecord NewRecord(GameTarget target, string source, string name) => new()
    {
        Name = name,
        Game = target.MxaKey,
        GameTitle = target.Title,
        GameFolder = target.Folder,
        Source = Path.GetFileName(source.TrimEnd('\\', '/')),
        SourcePath = FullPath(source),
        InstalledUtc = DateTime.UtcNow
    };

    private static string? FullPath(string path)
    {
        try { return Path.GetFullPath(path.TrimEnd('\\', '/')); }
        catch { return null; }
    }

    private static void Stamp(ModInstallRecord rec, GameTarget target, string source, string? name)
    {
        rec.GameTitle = target.Title;
        rec.GameFolder = target.Folder;
        rec.Source = Path.GetFileName(source.TrimEnd('\\', '/'));
        rec.SourcePath = FullPath(source);
        if (string.IsNullOrWhiteSpace(rec.Name) && !string.IsNullOrWhiteSpace(name)) rec.Name = name!;
        rec.InstalledUtc = DateTime.UtcNow;
    }

    /// <summary>"Done", plus anything the installer had to skip (unsupported package parts).</summary>
    private static ModResult Success(ModInstallRecord record)
    {
        // Installed again from the same file: its "disabled" entry (if any) is no longer needed.
        try { DisabledModsStore.RemoveSameSource(record.GameFolder, record.Source); } catch { }
        string done = Loc.Instance.Format("Mods_Installed_Ok", record.Name);
        if (record.Warnings.Count == 0) return new ModResult(true, done, record);
        var shown = record.Warnings.Take(8).Select(w => "• " + w).ToList();
        if (record.Warnings.Count > shown.Count) shown.Add($"… (+{record.Warnings.Count - shown.Count})");
        return new ModResult(true, done + "\n\n" + Loc.Instance.Format("Mods_Warnings", string.Join("\n", shown)), record);
    }

    /// <summary>
    /// Creates mods\&lt;archive&gt; (copy of the game's, converted to OPEN) when it is missing.
    /// Returns a user-facing error, or null when the archive is ready.
    /// </summary>
    private static async Task<string?> EnsureModsArchiveAsync(string gameFolder, string archive, IProgress<InstallPhase>? phase,
        string? step, string? title)
    {
        if (await Task.Run(() => ModsArchives.IsReady(gameFolder, archive))) return null;
        long size = await Task.Run(() => ModsArchives.CopySize(gameFolder, archive));
        string name = archive.Replace('/', '\\');
        phase?.Report(new InstallPhase("Prep_CreatingModsRpf", 0, name, step, title));
        long last = 0;
        var copied = new Progress<long>(n =>
        {
            if (n - last < (16 << 20) && n < size) return;
            last = n;
            phase?.Report(new InstallPhase("Prep_CreatingModsRpf", Percent(n, size), Detail(name, n, size), step, title));
        });
        try
        {
            await Task.Run(() => ModsArchives.EnsureOpen(gameFolder, archive, copied: copied));
            return null;
        }
        catch (ModsArchiveException ex)
        {
            Log.Error("Create mods archive", ex);
            return Loc.Instance.Format("Mods_NotPrepared", ModsArchiveMessages.For(ex));
        }
    }

    private static string InstallMessage(ModInstallException ex) => ex.Code switch
    {
        ModInstallException.NotPrepared => Loc.Instance.Format("Mods_NotPrepared",
            ex.InnerException is ModsArchiveException mae ? ModsArchiveMessages.For(mae) : ex.Message),
        ModInstallException.Unsupported => $"{Loc.Instance["Mods_Unsupported"]}\n{ex.Message}",
        ModInstallException.BadPackage => Loc.Instance.Format("Oiv_Invalid", ex.Message),
        _ => $"{Loc.Instance["Dl_Failed"]}\n{ex.Message}"
    };

    private static string NewWorkDir(string kind)
    {
        string dir = Path.Combine(AppPaths.CacheDir, kind, Guid.NewGuid().ToString("N"));
        AppPaths.EnsureDir(dir);
        return dir;
    }

    private static void CleanupLater(string dir)
        => _ = Task.Run(() => { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } });

    /// <summary>Opens a folder in Windows Explorer.</summary>
    public static void OpenFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
        try { Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{folder}\"", UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Open folder", ex); }
    }
}

/// <summary>Orders "Package.2.oiv" before "Package.10.oiv" (numbers compared by value).</summary>
public sealed class NaturalComparer : IComparer<string?>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? a, string? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a == null) return -1;
        if (b == null) return 1;
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                string na = a[si..i].TrimStart('0'), nb = b[sj..j].TrimStart('0');
                int c = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : string.CompareOrdinal(na, nb);
                if (c != 0) return c;
            }
            else
            {
                int c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                if (c != 0) return c;
                i++;
                j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}

using System.Windows;
using System.Windows.Controls;
using Modexa.App.Navigation;
using Modexa.App.Services;
using Modexa.Core.Games;
using Modexa.Core.I18n;
using Modexa.Core.Install;
using Modexa.Core.Prepare;
using Modexa.Core.Remote;
using WinForms = System.Windows.Forms;

namespace Modexa.App.Views;

/// <summary>
/// Page of the games that are prepared with a few tools matched to their version (GTA IV, Cyberpunk 2077, Red Dead
/// Redemption 2; San Andreas and RDR1 when offered): the right pack is picked by the detected game version. GTA IV has
/// two parts (Script Hook .NET, FusionFix) and runs only on the Complete Edition 1.2.0.59; Red Dead Redemption 2 also
/// lists suggested mods. All disk work runs off the UI thread.
/// </summary>
public partial class SimpleGameView : UserControl, IInstallHost
{
    private readonly INavigator _nav;
    private readonly GameId _game;
    private readonly SimpleGame _def;
    private PrepareManifest _manifest = PrepareManifest.Empty();
    private CancellationTokenSource? _cts;
    private string? _folder;
    private string? _version;
    private string _statusKey = "Common_Detecting";
    private bool _checkingUpdates;
    /// <summary>The prepare step each card on this page installs.</summary>
    private readonly Dictionary<PrepareStep, StepCard> _cards = new();
    /// <summary>The game's key in the mod site's feed (news, banners, suggested mods…).</summary>
    private readonly string _key;

    public SimpleGameView(INavigator nav, GameId game)
    {
        _nav = nav;
        _game = game;
        _def = SimpleGames.Get(game);
        _key = FeedKeys.Of(game) ?? game.ToString().ToLowerInvariant();
        InitializeComponent();
        InstallPanel.Game = game;
        TitleText.Text = GameCatalog.Get(game).DisplayName;
        Backdrop.SetGame(game);

        // Each game's texts say what it needs, instead of the loader/ASI wording of the others.
        if (game == GameId.Cyberpunk2077)
        {
            SubtitleText.SetBinding(TextBlock.TextProperty, Tr.B("Cp_Subtitle"));
            PrepareDescText.SetBinding(TextBlock.TextProperty, Tr.B("Cp_Prepare_Desc"));
            StepRunner.SetBinding(StepCard.DescriptionProperty, Tr.B("Cp_Step_Desc"));
        }
        else if (game == GameId.RedDeadRedemption2)
        {
            SubtitleText.SetBinding(TextBlock.TextProperty, Tr.B("Rdr2_Subtitle"));
            PrepareDescText.SetBinding(TextBlock.TextProperty, Tr.B("Rdr2_Prepare_Desc"));
            StepRunner.SetBinding(StepCard.DescriptionProperty, Tr.B("Rdr2_Step_Desc"));
        }
        else if (game == GameId.GtaIV)
        {
            // Two parts instead of one Mod Runner, in this order.
            SubtitleText.SetBinding(TextBlock.TextProperty, Tr.B("Gta4_Subtitle"));
            PrepareDescText.SetBinding(TextBlock.TextProperty, Tr.B("Gta4_Prepare_Desc"));
            StepRunner.Visibility = Visibility.Collapsed;
            StepScriptHook.Visibility = Visibility.Visible;
            StepFusionFix.Visibility = Visibility.Visible;
            _cards[PrepareStep.ScriptHook] = StepScriptHook;
            _cards[PrepareStep.FusionFix] = StepFusionFix;
            Gta4Note.Visibility = Visibility.Visible;
        }
        if (game != GameId.GtaIV) _cards[PrepareStep.ModRunner] = StepRunner;

        // The mod site's choices for this game: product banners, suggested mods.
        Promos.SetGame(_key);
        Suggested.SetGame(_key);
        Suggested.Invoked += card => _ = SuggestedClickAsync(card);
        Suggested.RemoveRequested += card => _ = SuggestedRemoveAsync(card);
        Tabs.SelectionChanged += ShowTab;

        Loaded += OnLoaded;
        Unloaded += (_, _) =>
        {
            Loc.Instance.LanguageChanged -= OnLanguageChanged;
            GameStateWatch.Changed -= OnOutsideChange;
        };
        InstallPanel.Host = this;
        InstallPanel.Changed += () => _ = RefreshStateAsync();
        RefreshFolderText();
        RefreshGta4Note();
    }

    /// <summary>A Modexa package to install once the game folder is known (opened from Explorer).</summary>
    public string? PendingFile { get; set; }

    /// <summary>Mod files to install once the game folder is known (dropped on the window).</summary>
    public IReadOnlyList<string>? PendingFiles { get; set; }

    public GameId Game => _game;

    public Task InstallFileAsync(string path) => InstallFilesAsync(new[] { path });

    public Task InstallFilesAsync(IReadOnlyList<string> paths)
    {
        Tabs.Select(GameTabBar.Mods); // the user sees where the mods go
        return InstallPanel.InstallAsync(paths);
    }

    public void ShowBusy(InstallPhase phase) => Busy.Update(phase);

    public void HideBusy() => Busy.Hide();

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => ModInstallService.OpenFolder(_folder);

    /// <summary>"Don't have the game?": the user's browser opens a search for downloading it (or the page the mod site names).</summary>
    private void NoGame_Click(object sender, RoutedEventArgs e) => MainWindow.OpenUrl(FeedService.Feed.SearchUrl(_game));

    /// <summary>Shows a tab (<see cref="GameTabBar.Prepare"/>, <see cref="GameTabBar.Mods"/>, <see cref="GameTabBar.Suggested"/>).</summary>
    public void SelectTab(int tab) => Tabs.Select(tab);

    private void ShowTab(int tab)
    {
        TabPrepare.Visibility = tab == GameTabBar.Prepare ? Visibility.Visible : Visibility.Collapsed;
        TabMods.Visibility = tab == GameTabBar.Mods ? Visibility.Visible : Visibility.Collapsed;
        TabSuggested.Visibility = tab == GameTabBar.Suggested ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLanguageChanged()
    {
        RefreshFolderText();
        RefreshGta4Note();
    }

    /// <summary>The game's version as the packs name it (GTA IV's packs are made for one build and don't use it).</summary>
    private string? VersionToken => _game == GameId.GtaIV ? null : _version;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loc.Instance.LanguageChanged -= OnLanguageChanged;
        Loc.Instance.LanguageChanged += OnLanguageChanged;
        GameStateWatch.Changed -= OnOutsideChange;
        GameStateWatch.Changed += OnOutsideChange;
        if (_folder != null) return;

        string? saved = ((App)Application.Current).Settings.GetSimpleFolder(_game);
        var def = _def;
        try
        {
            var result = await Task.Run(() =>
            {
                var manifest = PrepareManifest.LoadLocal();
                string? folder = !string.IsNullOrWhiteSpace(saved) && def.IsFolder(saved!)
                    ? saved
                    : GameDetector.DetectSimple(def.Id);
                string? version = folder != null ? def.DetectVersion(folder) : null;
                return (manifest, folder, version);
            });
            _manifest = result.manifest;
            SetFolder(result.folder, result.version);
        }
        catch
        {
            SetFolder(null, null);
        }

        try { _manifest = await Task.Run(PrepareManifest.RefreshAsync); } catch { }
        await RefreshStateAsync();

        if (PendingFile is { } pending)
        {
            PendingFile = null;
            await InstallFileAsync(pending);
        }
        if (PendingFiles is { Count: > 0 } files)
        {
            PendingFiles = null;
            await InstallFilesAsync(files);
        }
    }

    /// <summary>The game folder was changed by something else (a restored backup): its version and everything in it may be others.</summary>
    private async void OnOutsideChange(string changed)
    {
        if (_cts != null || _folder == null || !GameStateWatch.Is(_folder, changed)) return;
        string folder = _folder;
        var def = _def;
        var version = await Task.Run(() => def.IsFolder(folder) ? def.DetectVersion(folder) : null);
        if (_cts != null || _folder != folder) return;
        SetFolder(folder, version); // the installed list refreshes with it
        await RefreshStateAsync();
    }

    private void SetFolder(string? folder, string? version)
    {
        _folder = string.IsNullOrWhiteSpace(folder) ? null : folder;
        _version = version;
        _statusKey = "Common_NotDetected";
        if (_folder != null)
        {
            var app = (App)Application.Current;
            app.Settings.SetSimpleFolder(_game, _folder);
            app.Settings.Save();
        }
        // Cyberpunk: when the patch can't be told, the game's file version is shown (and the patch asked when it matters).
        string? shown = _version ?? (_game == GameId.Cyberpunk2077 && _folder != null ? CyberpunkPatch.RawVersion(_folder) : null);
        VersionChip.Visibility = _folder != null && shown != null ? Visibility.Visible : Visibility.Collapsed;
        VersionText.Text = shown ?? "—";
        BtnOpenFolder.IsEnabled = _folder != null;
        RunningBar.Folder = _folder;
        InstallPanel.SetTarget(_folder == null ? null
            : new GameTarget(_game, _folder, GameCatalog.Get(_game).DisplayName, GameEdition.Unknown));
        RefreshFolderText();
        RefreshGta4Note();
    }

    private void RefreshFolderText()
    {
        if (_folder != null)
        {
            FolderText.Text = _folder;
            FolderText.FlowDirection = FlowDirection.LeftToRight;
            FolderText.TextAlignment = Loc.Instance.IsRtl ? TextAlignment.Right : TextAlignment.Left;
            FolderText.ToolTip = _folder;
        }
        else
        {
            FolderText.Text = Loc.Instance[_statusKey];
            FolderText.ClearValue(FlowDirectionProperty);
            FolderText.TextAlignment = TextAlignment.Left;
            FolderText.ToolTip = null;
        }
    }

    /// <summary>GTA IV: states the one supported build — and, when the game is another one, that nothing can be done with it.</summary>
    private void RefreshGta4Note()
    {
        if (_game != GameId.GtaIV) return;
        bool wrong = _folder != null && !Gta4.IsSupported(_version == null ? null : Version.TryParse(_version, out var v) ? v : null);
        Gta4NoteText.Text = wrong
            ? Loc.Instance.Format("Gta4_Unsupported", _version ?? Loc.Instance["Gta4_VersionUnknown"], Gta4.SupportedText)
            : Loc.Instance.Format("Gta4_Supported_Note", Gta4.SupportedText);
    }

    /// <summary>True when the game can be prepared and given mods (GTA IV only on its one supported build); otherwise tells the user why.</summary>
    private bool EnsureSupported()
    {
        if (_game != GameId.GtaIV || _folder == null) return true;
        if (Gta4.IsSupported(_folder)) return true;
        DialogWindow.Show(Loc.Instance.Format("Gta4_Unsupported", Gta4.VersionText(_folder) ?? Loc.Instance["Gta4_VersionUnknown"], Gta4.SupportedText), DialogKind.Warning);
        return false;
    }

    private void Back_Click(object sender, RoutedEventArgs e) => _nav.GoHome();

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new WinForms.FolderBrowserDialog
        {
            Description = Loc.Instance.Format("Folder_Select_Generic", GameCatalog.Get(_game).DisplayName),
            UseDescriptionForTitle = true
        };
        if (dlg.ShowDialog() != WinForms.DialogResult.OK) return;
        string path = dlg.SelectedPath;
        var def = _def;

        var (ok, version) = await Task.Run(() => (def.IsFolder(path), def.IsFolder(path) ? def.DetectVersion(path) : null));
        if (!ok)
        {
            DialogWindow.Show(Loc.Instance.Format("Folder_Invalid_Generic", GameCatalog.Get(_game).DisplayName), DialogKind.Warning);
            return;
        }
        SetFolder(path, version);
        await RefreshStateAsync();
    }

    // ---- prepare steps ---------------------------------------------------------------------------

    // An installed step's button removes it, an update is offered as "Update"; otherwise it installs.
    private void Runner_Click(object sender, RoutedEventArgs e) => _ = StepClickAsync(StepRunner, PrepareStep.ModRunner);
    private void ScriptHook_Click(object sender, RoutedEventArgs e) => _ = StepClickAsync(StepScriptHook, PrepareStep.ScriptHook);
    private void FusionFix_Click(object sender, RoutedEventArgs e) => _ = StepClickAsync(StepFusionFix, PrepareStep.FusionFix);

    private Task StepClickAsync(StepCard card, PrepareStep step)
        => card.IsUpdate ? RunAsync(step, update: true) : card.IsDone ? RemoveStepAsync(step) : RunAsync(step);

    private async Task RemoveStepAsync(PrepareStep step)
    {
        if (_folder == null || _cts != null) return;
        string folder = _folder;
        var steps = await Task.Run(() => PrepareService.InstalledSteps(folder));
        if (!steps.TryGetValue(step, out var record)) { await RefreshStateAsync(); return; }
        await RemoveRecordAsync(record);
    }

    /// <summary>Removes an installed item (a prepare step or a suggested mod) exactly like any installed mod.</summary>
    private async Task RemoveRecordAsync(ModInstallRecord record)
    {
        if (_folder == null || _cts != null) return;
        var records = await ModInstallPanel.ConfirmUninstallAsync(record);
        if (records == null) return;

        _cts = new CancellationTokenSource();
        bool busy = true;
        Busy.Show("Mods_Uninstalling");
        try
        {
            var result = await ModInstallService.UninstallAsync(records, new Progress<InstallPhase>(p => { if (busy) Busy.Update(p); }));
            busy = false;
            Busy.Hide();
            DialogWindow.Show(result.Message, result.Success ? DialogKind.Success : DialogKind.Warning);
        }
        finally
        {
            busy = false;
            Busy.Hide();
            _cts?.Dispose();
            _cts = null;
            await RefreshStateAsync();
            InstallPanel.Refresh();
        }
    }

    private async Task RunAsync(PrepareStep step, bool update = false)
    {
        if (_folder == null)
        {
            DialogWindow.Show(Loc.Instance["Dl_NoGameFolder"], DialogKind.Warning);
            return;
        }
        if (!EnsureSupported()) return;
        if (_cts != null) return;
        if (!await GameProcess.EnsureClosedAsync(_folder)) return; // its files are locked while the game is open
        if (_cts != null) return;
        bool retry = false;

        _cts = new CancellationTokenSource();
        Busy.Show("Dl_Downloading", cancellable: true);
        var progress = new Progress<PrepareProgress>(p => Busy.Update(PrepareBusy.Phase(p, copyStep: false)));

        try
        {
            var svc = new PrepareService(_manifest);
            var result = await svc.RunAsync(_game, step, _folder, GameEdition.Unknown, 0,
                VersionToken, progress, _cts.Token, update: update);
            Busy.Hide();

            if (result.VersionWarning != null)
                DialogWindow.Show(Loc.Instance.Format("Simple_VersionWarn", result.VersionWarning, _version ?? "?"), DialogKind.Warning);
            else
                DialogWindow.Show(DoneText(step), DialogKind.Success);
        }
        catch (OperationCanceledException) { Busy.Hide(); }
        catch (PrepareVersionException ex)
        {
            Busy.Hide();
            if (_game == GameId.Cyberpunk2077 && string.IsNullOrEmpty(ex.Detected))
            {
                // The game's patch isn't known: ask once (remembered for this build), then go on. Nothing is installed by guessing.
                if (ModInstallService.AskCyberpunkPatch(_folder!, ex.Available) is { } patch)
                {
                    _version = patch;
                    SetFolder(_folder, patch);
                    retry = true;
                }
            }
            else
                DialogWindow.Show(Loc.Instance.Format("Simple_VersionUnsupported", ex.Detected, string.Join(Loc.Instance.IsRtl ? "، " : ", ", ex.Available)), DialogKind.Warning);
        }
        catch (PrepareNotConfiguredException)
        {
            Busy.Hide();
            DialogWindow.Show(Loc.Instance["Prepare_NotConfigured"], DialogKind.Info);
        }
        catch (PrepareLayoutException ex)
        {
            Busy.Hide();
            Modexa.Core.Diagnostics.Log.Error("Prepare layout", ex);
            DialogWindow.Show(Loc.Instance["Prepare_LayoutChanged"], DialogKind.Error);
        }
        catch (Exception ex)
        {
            Busy.Hide();
            Modexa.Core.Diagnostics.Log.Error("Prepare", ex);
            DialogWindow.Show($"{Loc.Instance["Dl_Failed"]}\n\n{ex.Message}", DialogKind.Error);
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            // The step is now in the installed list (with its own uninstall button).
            await RefreshStateAsync();
            InstallPanel.Refresh();
        }
        if (retry) await RunAsync(step, update);
    }

    /// <summary>What the dialog says once a step is installed.</summary>
    private string DoneText(PrepareStep step) => _game switch
    {
        GameId.Cyberpunk2077 => Loc.Instance["Cp_RunnerDone"],
        GameId.RedDeadRedemption2 => Loc.Instance["Rdr2_RunnerDone"],
        GameId.GtaIV => Loc.Instance.Format("Mods_Installed_Ok", ModInstallService.DisplayName(new ModInstallRecord { Setup = step, Game = "GtaIV" })),
        _ => Loc.Instance["Simple_RunnerDone"]
    };

    private async void Revert_Click(object sender, RoutedEventArgs e)
    {
        if (_folder == null) { DialogWindow.Show(Loc.Instance["Dl_NoGameFolder"], DialogKind.Warning); return; }
        string folder = _folder;
        if (!await Task.Run(() => PrepareService.HasBackups(folder) || InstalledModsStore.ForFolder(folder).Count > 0))
        {
            DialogWindow.Show(Loc.Instance["GtaV_Revert_Nothing"], DialogKind.Info);
            return;
        }
        if (!DialogWindow.Confirm(Loc.Instance["GtaV_Revert_Confirm"], danger: true)) return;
        if (!await GameProcess.EnsureClosedAsync(folder)) return;

        Busy.Show("Dl_Restoring");
        try
        {
            var step = new Progress<string>(s => Busy.Update(new InstallPhase("Dl_Restoring", null, s.Replace('/', '\\'))));
            var errors = await Task.Run(() => ModUninstaller.UninstallAll(folder, step));
            await Task.Run(() => PrepareService.Revert(folder));
            Busy.Hide();
            DialogWindow.Show(errors.Count == 0 ? Loc.Instance["Common_Done"]
                : Loc.Instance.Format("Mods_UninstallIncomplete", string.Join("\n", errors.Take(6).Select(x => "• " + x))),
                errors.Count == 0 ? DialogKind.Success : DialogKind.Warning);
            InstallPanel.Refresh();
        }
        catch (Exception ex)
        {
            Busy.Hide();
            DialogWindow.Show($"{Loc.Instance["Dl_Failed"]}\n\n{ex.Message}", DialogKind.Error);
        }
        await RefreshStateAsync();
    }

    private async Task RefreshStateAsync()
    {
        if (_folder == null)
        {
            foreach (var card in _cards.Values) card.SetDone(false);
            Tabs.SetModsCount(null);
            Suggested.SetInstalled(Array.Empty<string>());
            return;
        }
        string folder = _folder;
        bool gta4 = _game == GameId.GtaIV;
        var (state, foreign, installed) = await Task.Run(() => (
            PrepareService.InstalledSteps(folder),
            gta4 ? PrepareService.ForeignStepsIv(folder) : new HashSet<PrepareStep>(),
            InstalledModsStore.ForFolder(folder)));
        if (folder != _folder) return; // the folder changed meanwhile

        foreach (var (step, card) in _cards)
        {
            card.SetDone(state.ContainsKey(step));
            card.SetForeign(foreign.Contains(step));
        }
        var mods = installed.Where(r => r.Setup == null).ToList();
        Tabs.SetModsCount(mods.Count);
        Suggested.SetInstalled(mods.Select(r => r.Source ?? ""));
        _ = CheckUpdatesAsync(folder, state);
    }

    /// <summary>
    /// In the background: is an installed step's pack another one than the one installed (its content changed, even for the same game
    /// version), or the game's version changed? The step's button then becomes "Update". One small request per pack, no download.
    /// </summary>
    private async Task CheckUpdatesAsync(string folder, Dictionary<PrepareStep, ModInstallRecord> state)
    {
        if (_checkingUpdates) return;
        _checkingUpdates = true;
        try
        {
            string? token = VersionToken;
            foreach (var (step, record) in state)
            {
                if (!_cards.TryGetValue(step, out var card)) continue;
                StepUpdateState s;
                try { s = await Task.Run(() => PrepareUpdates.CheckAsync(_manifest, _game, GameEdition.Unknown, 0, record, default, token)); }
                catch (Exception ex) { Modexa.Core.Diagnostics.Log.Info($"Update check {step}: {ex.Message}"); continue; }
                if (folder != _folder) return;
                if (s == StepUpdateState.Available) card.SetUpdate(true);
                else if (s == StepUpdateState.GameUpdatedNoPack) card.SetGameUpdated();
            }
        }
        finally { _checkingUpdates = false; }
    }

    // ---- suggested mods --------------------------------------------------------------------------

    /// <summary>A suggested mod's button: a link to a file installs it here; a link to a page opens the user's browser.</summary>
    private async Task SuggestedClickAsync(FeedCard card)
    {
        if (!card.IsDirectFile)
        {
            if (card.Url != null) MainWindow.OpenUrl(card.Url);
            return;
        }
        if (_folder == null) { DialogWindow.Show(Loc.Instance["Dl_NoGameFolder"], DialogKind.Warning); return; }
        if (!EnsureSupported()) return;
        if (_cts != null || ModActions.IsRunning) return;
        string folder = _folder;
        _cts = new CancellationTokenSource();
        Busy.Show("Dl_Downloading", cancellable: true);
        try
        {
            var target = new GameTarget(_game, folder, GameCatalog.Get(_game).DisplayName, GameEdition.Unknown);
            var result = await SuggestedActions.InstallAsync(card, target, this, Window.GetWindow(this)!, _cts.Token);
            Busy.Hide();
            if (!result.Cancelled && result.Message.Length > 0)
                DialogWindow.Show(result.Message, result.Success ? DialogKind.Success : DialogKind.Warning);
        }
        finally
        {
            Busy.Hide();
            _cts?.Dispose();
            _cts = null;
            await RefreshStateAsync();
            InstallPanel.Refresh();
        }
    }

    private async Task SuggestedRemoveAsync(FeedCard card)
    {
        if (_folder == null || card.FileName is not { } file) return;
        string folder = _folder;
        var record = await Task.Run(() => InstalledModsStore.ForFolder(folder).FirstOrDefault(r => r.Setup == null
            && string.Equals(r.Source, file, StringComparison.OrdinalIgnoreCase)));
        if (record == null) { await RefreshStateAsync(); return; }
        await RemoveRecordAsync(record);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();
}

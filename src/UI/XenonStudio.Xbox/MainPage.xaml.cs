using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;
using Windows.System.Profile;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;
using XenonStudio.Xbox.Interop;
using XenonStudio.Xbox.Models;
using XenonStudio.Xbox.Services;
using XenonStudio.Xbox.Services.AI;

namespace XenonStudio.Xbox
{
    public sealed partial class MainPage : Page
    {
        private static readonly string[] ProSectionOrder =
        {
            "projects", "code", "terminal", "agents", "github", "ai", "console", "settings"
        };

        private const string DefaultPluginManifest =
            "{\n  \"id\": \"ra-sample-skill\",\n  \"name\": \"RA Sample Skill\",\n  \"version\": \"0.4.0\",\n  \"author\": \"swa17448\",\n  \"description\": \"Modèle de skill validé par xenon_core.dll\",\n  \"permissions\": [\"read_file\"]\n}";

        private AppSettings _settings = new AppSettings();
        private readonly List<EditorTabState> _tabs = new List<EditorTabState>();
        private EditorTabState _activeTab;
        private RecoveryDraftInfo _pendingRecovery;
        private List<ConversationSession> _sessions = new List<ConversationSession>();
        private ConversationSession _currentSession;

        private bool _suppressEditorChanged;
        private bool _suppressWorkspaceChanged;
        private bool _suppressProjectChanged;
        private bool _suppressSessionSelection;
        private bool _suppressComposerAgentChanged;
        private bool _suppressTemplateChanged;
        private bool _suppressGeminiModelChanged;
        private bool _suppressGitHubBranchChanged;
        private bool _suppressRaxModelChanged;
        private bool _isLoaded;
        private bool _isUnloaded;

        private string _activeMode = "chat";
        private string _activeSection = "projects";
        private bool _sessionsSidebarOpen;
        private bool _artifactSheetOpen;
        private bool _composerPlusOpen;
        private bool _attachContextEnabled;
        private bool _zenActive;
        private bool _zenChordLatched;
        private bool _symbolsVisible;
        private string _activityFilter = "all";
        private string _terminalCwd = "/workspaces/default/RA-Starter";
        private string _lastProposedCode;
        private string _lastRustSummary = "—";
        private int _lastRustPassed;
        private int _lastRustTotal = 10;
        private bool _lastNetworkOk;

        private StackPanel _activeStreamContainer;
        private TextBlock _activeStreamTextBlock;
        private TextBlock _activeStreamMetaBlock;

        private List<GeminiModelInfo> _discoveredModels = new List<GeminiModelInfo>();
        private List<AiModelDescriptor> _localRaxModels = new List<AiModelDescriptor>();
        private readonly List<string> _terminalHistory = new List<string>();
        private int _terminalHistoryIdx = -1;
        private readonly StringBuilder _terminalPlainText = new StringBuilder();
        private List<PaletteCommandItem> _paletteIndex = new List<PaletteCommandItem>();
        private List<ActivityEntry> _allActivityEntries = new List<ActivityEntry>();
        private Control _overlayReturnFocus;
        private CancellationTokenSource _geminiCts;
        private CancellationTokenSource _githubCts;
        private CancellationTokenSource _agentCts;
        private DispatcherTimer _autoSaveTimer;
        private DispatcherTimer _highlightDebounceTimer;
        private int _lastLineNumberCount = -1;
        private int _busyCount;

        public MainPage()
        {
            App.WriteBootLog("[BOOT 4] MainPage.ctor start");
            try
            {
                this.InitializeComponent();
            }
            catch (Exception ex)
            {
                App.WriteBootLog("[CRASH MainPage.InitializeComponent] " + ex);
                throw;
            }
            App.WriteBootLog("[BOOT 5] MainPage.InitializeComponent OK");

            this.Loaded += OnPageLoaded;
            this.Unloaded += OnPageUnloaded;
            if (Window.Current != null)
            {
                Window.Current.Activated += OnWindowActivated;
            }
            ActivityService.EntryRecorded += OnActivityEntryRecorded;
            App.FlushBeforeSuspendAsync = FlushBeforeSuspendAsync;
        }

        private void OnPageUnloaded(object sender, RoutedEventArgs e)
        {
            _isUnloaded = true;
            this.Loaded -= OnPageLoaded;
            this.Unloaded -= OnPageUnloaded;
            if (Window.Current != null)
            {
                Window.Current.Activated -= OnWindowActivated;
            }
            ActivityService.EntryRecorded -= OnActivityEntryRecorded;
            if (App.FlushBeforeSuspendAsync == FlushBeforeSuspendAsync)
            {
                App.FlushBeforeSuspendAsync = null;
            }
            if (_autoSaveTimer != null)
            {
                _autoSaveTimer.Stop();
                _autoSaveTimer.Tick -= OnAutoSaveTimerTick;
                _autoSaveTimer = null;
            }
            if (_highlightDebounceTimer != null)
            {
                _highlightDebounceTimer.Stop();
                _highlightDebounceTimer.Tick -= OnHighlightDebounceTick;
                _highlightDebounceTimer = null;
            }
            CancelAndDisposeCts(ref _geminiCts);
            CancelAndDisposeCts(ref _githubCts);
            CancelAndDisposeCts(ref _agentCts);
        }

        private static void CancelAndDisposeCts(ref CancellationTokenSource cts)
        {
            CancellationTokenSource local = cts;
            cts = null;
            if (local == null) return;
            try
            {
                if (!local.IsCancellationRequested)
                {
                    local.Cancel();
                }
            }
            catch
            {
                // Best-effort cancellation during teardown.
            }
            finally
            {
                local.Dispose();
            }
        }

        private async void OnAutoSaveTimerTick(object sender, object e)
        {
            if (_isUnloaded) return;
            try
            {
                await SaveDirtyDraftsAsync();
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("AutoSaveTimer", ex.Message);
            }
        }

        private bool IsEn
        {
            get { return string.Equals(_settings.Language, "en-US", StringComparison.OrdinalIgnoreCase); }
        }

        private string Loc(string fr, string en)
        {
            return IsEn ? en : fr;
        }

        private async void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            App.WriteBootLog("[BOOT 6] OnPageLoaded start");
            try
            {
                // Wire radial XYFocus navigation strictly in C# (Xbox startup safety).
                RadialTopBtn.XYFocusRight = RadialRightBtn;
                RadialTopBtn.XYFocusDown = RadialLeftBtn;
                RadialRightBtn.XYFocusLeft = RadialTopBtn;
                RadialRightBtn.XYFocusDown = RadialZenBtn;
                RadialLeftBtn.XYFocusUp = RadialTopBtn;
                RadialLeftBtn.XYFocusRight = RadialZenBtn;
                RadialLeftBtn.XYFocusDown = RadialCloseBtn;
                RadialZenBtn.XYFocusUp = RadialRightBtn;
                RadialZenBtn.XYFocusLeft = RadialLeftBtn;
                RadialZenBtn.XYFocusDown = RadialCloseBtn;
                RadialCloseBtn.XYFocusUp = RadialLeftBtn;

                // Explicit TV overscan safe-area on Xbox (layout scaling disabled in App).
                if (string.Equals(AnalyticsInfo.VersionInfo.DeviceFamily, "Windows.Xbox", StringComparison.OrdinalIgnoreCase))
                {
                    RootShell.Padding = new Thickness(24, 18, 24, 18);
                }

                PluginManifestBox.Text = DefaultPluginManifest;

                _settings = await SettingsService.LoadAsync();
                ApplySettingsVisuals();
                _isLoaded = true;
                App.WriteBootLog("[BOOT 7] Settings & UI applied");

                string savedOrch = await WorkspaceService.LoadOrchestrationSnapshotAsync();
                if (!string.IsNullOrEmpty(savedOrch))
                {
                    XenonCoreBridge.RestoreOrchestrationSnapshot(savedOrch);
                }
                else
                {
                    XenonCoreBridge.ApplyPermissionPosture(_settings.PermissionPosture ?? "ask");
                }

                await HydrateCachedGeminiModelsAsync();

                await WorkspaceService.EnsureDefaultWorkspaceAsync();
                ApplyActiveWorkspaceHeader();
                await RefreshWorkspaceListsAsync();
                await RefreshPromptTemplatesAsync();
                await RefreshAgentsViewAsync();
                await RefreshGeminiStatusBadgeAsync();
                await RefreshGeminiHistoryAsync();
                await RefreshPortalHistoryAsync();
                await RefreshActivityAsync();
                await LoadConversationSessionsAsync();
                App.WriteBootLog("[BOOT 8] Workspace, sessions & Rust ready");

                await RunDiagnosticsAsync();
                await RefreshTelemetryStripAsync();
                App.WriteBootLog("[BOOT 9] Diagnostics ready");
                _ = RunPendingRaxValidationAsync();

                List<RecoveryDraftInfo> drafts = await WorkspaceService.ListRecoveryDraftsAsync();
                if (drafts.Count > 0)
                {
                    _pendingRecovery = drafts[0];
                    RecoveryBannerText.Text = Loc(
                        "Brouillon récupéré : " + _pendingRecovery.RelativePath + " (" + _pendingRecovery.SavedAtUtc + ")",
                        "Recovered draft: " + _pendingRecovery.RelativePath + " (" + _pendingRecovery.SavedAtUtc + ")");
                    RecoveryBanner.Visibility = Visibility.Visible;
                }

                _terminalCwd = "/workspaces/" + _settings.ActiveWorkspaceId + "/" + _settings.ActiveProjectName;
                TerminalCwdText.Text = _terminalCwd;
                await ExecuteTerminalLineAsync("neofetch");

                GeminiTempBox.Text = _settings.GeminiTemperature.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture);
                GeminiMaxTokBox.Text = _settings.GeminiMaxOutputTokens.ToString();
                GeminiSystemPromptBox.Text = _settings.GeminiSystemInstruction ?? string.Empty;
                GeminiStreamingCheck.IsChecked = _settings.GeminiStreamingEnabled;
                GitHubOAuthClientIdBox.Text = _settings.GitHubOAuthClientId ?? string.Empty;
                GitHubOwnerBox.Text = _settings.GitHubOwner ?? "aizenprivai";
                GitHubRepoBox.Text = _settings.GitHubRepo ?? "XENON-Studio";
                PortalUrlBox.Text = _settings.DevicePortalUrl ?? string.Empty;
                PortalAllowSelfSignedCheck.IsChecked = _settings.DevicePortalAllowSelfSignedCert;

                if (!string.IsNullOrEmpty(_settings.ActiveFilePath))
                {
                    await OpenFileInEditorAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, _settings.ActiveFilePath, false);
                }

                if (_autoSaveTimer == null)
                {
                    _autoSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                    _autoSaveTimer.Tick += OnAutoSaveTimerTick;
                    _autoSaveTimer.Start();
                }

                SwitchSheetTab("diff");
                UpdateComposerSummary();
                SetHorizonState("ready", Loc("Prêt", "Ready"));

                // Launch directly into minimal Chat Mode (default), honoring saved mode if Pro.
                string startMode = string.Equals(_settings.ActiveMode, "pro", StringComparison.OrdinalIgnoreCase) ? "pro" : "chat";
                SwitchMode(startMode, false);
                if (startMode == "pro")
                {
                    NavigateToSection(string.IsNullOrEmpty(_settings.ActiveSection) ? "projects" : _settings.ActiveSection, false);
                }
                else
                {
                    HomePromptBox.Focus(FocusState.Programmatic);
                }

                App.WriteBootLog("[BOOT 10] OnPageLoaded complete");
            }
            catch (Exception ex)
            {
                App.WriteBootLog("[CRASH OnPageLoaded] " + ex);
                if (HorizonStatusText != null)
                {
                    HorizonStatusText.Text = "Boot err: " + ex.Message;
                }
            }
        }

        private void OnWindowActivated(object sender, WindowActivatedEventArgs e)
        {
            if (e.WindowActivationState == CoreWindowActivationState.Deactivated)
            {
                _zenChordLatched = false;
            }
        }

        private async void OnActivityEntryRecorded(object sender, ActivityEntry e)
        {
            if (_isUnloaded || Dispatcher == null) return;
            try
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
                {
                    if (_isUnloaded) return;
                    try
                    {
                        await RefreshActivityBadgeOnlyAsync();
                    }
                    catch
                    {
                        // Non-fatal badge refresh failure.
                    }
                });
            }
            catch
            {
                // Ignore dispatch errors when page/window is tearing down.
            }
        }

        private async Task FlushBeforeSuspendAsync()
        {
            if (_autoSaveTimer != null)
            {
                _autoSaveTimer.Stop();
            }
            if (_highlightDebounceTimer != null)
            {
                _highlightDebounceTimer.Stop();
            }
            await SaveDirtyDraftsAsync();
            if (_currentSession != null && _currentSession.Turns != null && _currentSession.Turns.Count > 0)
            {
                await ConversationService.SaveSessionAsync(_currentSession);
            }
            await PersistOrchestrationAsync();
            await SettingsService.SaveAsync(_settings);
            CancelAndDisposeCts(ref _geminiCts);
            CancelAndDisposeCts(ref _githubCts);
            CancelAndDisposeCts(ref _agentCts);
        }

        private async Task<bool> EnsurePermissionAsync(string kind, string target, string actionFr, string actionEn)
        {
            PermissionEnforcementResult res = await PermissionGuardService.EnsureAllowedAsync(
                kind,
                target,
                Loc(actionFr, actionEn),
                _settings.PermissionPosture ?? "ask",
                IsEn,
                PersistOrchestrationAsync);

            if (!res.Allowed)
            {
                string msg = string.IsNullOrEmpty(res.Reason)
                    ? Loc("Action bloquée par la politique de permissions.", "Action blocked by permission policy.")
                    : res.Reason;
                SetHorizonState("warn", msg);
                if (WorkspaceStatusText != null)
                {
                    WorkspaceStatusText.Text = msg;
                }
                return false;
            }
            return true;
        }

        private async Task HydrateCachedGeminiModelsAsync()
        {
            List<GeminiModelInfo> cached = await GeminiDiscoveryService.LoadCachedModelsAsync();
            if (cached == null || cached.Count == 0)
            {
                return;
            }
            _discoveredModels = cached;
            _suppressGeminiModelChanged = true;
            try
            {
                GeminiModelsList.ItemsSource = _discoveredModels;
                if (!string.IsNullOrEmpty(_settings.SelectedGeminiModel))
                {
                    GeminiModelInfo match = _discoveredModels.FirstOrDefault(
                        m => string.Equals(m.Name, _settings.SelectedGeminiModel, StringComparison.OrdinalIgnoreCase));
                    if (match != null)
                    {
                        GeminiModelsList.SelectedItem = match;
                    }
                }
            }
            finally
            {
                _suppressGeminiModelChanged = false;
            }
        }

        private async Task SaveDirtyDraftsAsync()
        {
            for (int i = 0; i < _tabs.Count; i++)
            {
                EditorTabState t = _tabs[i];
                if (t.IsDirty)
                {
                    await WorkspaceService.SaveRecoveryDraftAsync(t.WorkspaceId, t.ProjectName, t.RelativePath, t.Content);
                }
            }
        }

        private async Task PersistOrchestrationAsync()
        {
            string snap = XenonCoreBridge.GetOrchestrationSnapshot();
            if (!string.IsNullOrEmpty(snap))
            {
                await WorkspaceService.SaveOrchestrationSnapshotAsync(snap);
            }
        }

        // ---- Horizon Synchrone & Live Agent Beacon ----

        private void BeginBusy(string label)
        {
            _busyCount++;
            GlobalBusyRing.IsActive = true;
            GlobalBusyRing.Visibility = Visibility.Visible;
            SetHorizonState("busy", label);
        }

        private void EndBusy(string label = null)
        {
            _busyCount = Math.Max(0, _busyCount - 1);
            if (_busyCount == 0)
            {
                GlobalBusyRing.IsActive = false;
                GlobalBusyRing.Visibility = Visibility.Collapsed;
                SetHorizonState("ready", label ?? Loc("Prêt", "Ready"));
            }
        }

        private void SetHorizonState(string kind, string text)
        {
            HorizonStatusText.Text = text ?? string.Empty;
            string lineKey = "RaVoltBrush";
            string washKey = "RaSolarWashBrush";
            if (kind == "ok")
            {
                lineKey = "RaSuccessBrush";
                washKey = "RaSolarWashOkBrush";
            }
            else if (kind == "warn")
            {
                lineKey = "RaWarningBrush";
                washKey = "RaSolarWashWarnBrush";
            }
            else if (kind == "error")
            {
                lineKey = "RaDangerBrush";
                washKey = "RaSolarWashErrorBrush";
            }
            else if (kind == "busy" || kind == "ai")
            {
                lineKey = "RaVoltBrush";
                washKey = "RaSolarWashBrush";
            }

            Brush lineBrush = GetResourceBrush(lineKey);
            if (lineBrush != null) HorizonRibbon.Background = lineBrush;
            Brush washBrush = GetResourceBrush(washKey);
            if (washBrush != null) HorizonAtmosphericWash.Fill = washBrush;
        }

        private void UpdateAgentBeacon(List<TaskViewModel> tasks)
        {
            TaskViewModel running = tasks != null
                ? tasks.FirstOrDefault(t => string.Equals(t.Status, "running", StringComparison.OrdinalIgnoreCase))
                : null;

            Brush volt = GetResourceBrush("RaVoltBrush");
            Brush indigo = GetResourceBrush("RaMutedIndigoBrush");
            Brush ink = GetResourceBrush("RaVoltInkBrush");
            Brush muted = GetResourceBrush("RaTextMutedBrush");

            if (running != null)
            {
                AgentBeaconDot.Fill = volt;
                AgentBeaconText.Foreground = volt;
                AgentBeaconChip.BorderBrush = GetResourceBrush("RaVoltRimBrush");
                string label = running.AssignedAgent + " · " + running.Title;
                AgentBeaconText.Text = label.Length > 28 ? label.Substring(0, 27) + "…" : label;
            }
            else
            {
                AgentBeaconDot.Fill = indigo;
                AgentBeaconText.Foreground = muted;
                AgentBeaconChip.BorderBrush = GetResourceBrush("RaBorderSubtleBrush");
                AgentBeaconText.Text = Loc("Inactif", "Idle");
            }
            if (ink == null) { /* keeps local clarity */ }
        }

        // ---- Mode Switcher (Chat <-> Pro) & Zen Layout ----

        private async void OnSwitchModeClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            string mode = btn != null ? (btn.Tag as string ?? "chat") : "chat";
            SwitchMode(mode, true);
            await SettingsService.SaveAsync(_settings);
        }

        private void SwitchMode(string mode, bool moveFocus)
        {
            _activeMode = string.Equals(mode, "pro", StringComparison.OrdinalIgnoreCase) ? "pro" : "chat";
            _settings.ActiveMode = _activeMode;

            bool isChat = _activeMode == "chat";
            ChatModeView.Visibility = isChat ? Visibility.Visible : Visibility.Collapsed;
            ProModeView.Visibility = isChat ? Visibility.Collapsed : Visibility.Visible;

            Brush volt = GetResourceBrush("RaVoltBrush");
            Brush voltInk = GetResourceBrush("RaVoltInkBrush");
            Brush secondary = GetResourceBrush("RaTextSecondaryBrush");
            Brush transparent = new SolidColorBrush(Colors.Transparent);

            ModeChatBtn.Background = isChat ? volt : transparent;
            ModeChatBtn.Foreground = isChat ? voltInk : secondary;
            ModeProBtn.Background = !isChat ? volt : transparent;
            ModeProBtn.Foreground = !isChat ? voltInk : secondary;

            ToggleSessionsBtn.Content = isChat ? Loc("Sessions", "Sessions") : Loc("Chat", "Chat");

            if (!isChat)
            {
                NavigateToSection(_activeSection, moveFocus);
            }
            else
            {
                ApplyChatChromeLayout();
                CompositionEffects.AnimateEntrance(ChatModeView, _settings.ReducedMotion, 6f, 150);
                if (moveFocus)
                {
                    HomePromptBox.Focus(FocusState.Programmatic);
                }
            }
        }

        private void ApplyChatChromeLayout()
        {
            if (_zenActive)
            {
                TopBar.Visibility = Visibility.Collapsed;
                BottomBar.Visibility = Visibility.Collapsed;
                SessionsSidebar.Visibility = Visibility.Collapsed;
                SessionsCol.Width = new GridLength(0);
                ArtifactSheet.Visibility = Visibility.Collapsed;
                ArtifactSheetCol.Width = new GridLength(0);
                ProRailCol.Width = new GridLength(0);
                ProNavRail.Visibility = Visibility.Collapsed;
                ZenExitPill.Visibility = Visibility.Visible;
                return;
            }

            TopBar.Visibility = Visibility.Visible;
            BottomBar.Visibility = Visibility.Visible;
            ZenExitPill.Visibility = Visibility.Collapsed;

            SessionsSidebar.Visibility = _sessionsSidebarOpen ? Visibility.Visible : Visibility.Collapsed;
            SessionsCol.Width = _sessionsSidebarOpen ? new GridLength(264) : new GridLength(0);

            bool showSheet = _artifactSheetOpen;
            ArtifactSheet.Visibility = showSheet ? Visibility.Visible : Visibility.Collapsed;
            ArtifactSheetCol.Width = showSheet ? new GridLength(380) : new GridLength(0);
            ToggleSheetBtn.Content = showSheet ? Loc("Masquer outils", "Hide tools") : Loc("Outils", "Tools");

            double railWidth = 208;
            if (string.Equals(_settings.Density, "Studio", StringComparison.OrdinalIgnoreCase)) railWidth = 188;
            else if (string.Equals(_settings.Density, "Compact", StringComparison.OrdinalIgnoreCase)) railWidth = 168;
            ProNavRail.Visibility = Visibility.Visible;
            ProRailCol.Width = new GridLength(railWidth);
        }

        private void OnToggleSessionsClick(object sender, RoutedEventArgs e)
        {
            if (_activeMode != "chat")
            {
                SwitchMode("chat", true);
                return;
            }
            _sessionsSidebarOpen = !_sessionsSidebarOpen;
            ApplyChatChromeLayout();
            if (_sessionsSidebarOpen)
            {
                CompositionEffects.AnimateEntrance(SessionsSidebar, _settings.ReducedMotion, 8f, 150);
                SidebarNewSessionBtn.Focus(FocusState.Programmatic);
            }
        }

        private void OnToggleArtifactSheetClick(object sender, RoutedEventArgs e)
        {
            _artifactSheetOpen = !_artifactSheetOpen;
            ApplyChatChromeLayout();
            if (_artifactSheetOpen)
            {
                CompositionEffects.AnimateEntrance(ArtifactSheet, _settings.ReducedMotion, 8f, 150);
            }
        }

        private void OnToggleZenClick(object sender, RoutedEventArgs e)
        {
            _zenActive = !_zenActive;
            ApplyChatChromeLayout();
            if (_zenActive)
            {
                ZenExitPill.Focus(FocusState.Programmatic);
            }
        }

        private void OnActiveProjectHeaderClick(object sender, RoutedEventArgs e)
        {
            SwitchMode("pro", false);
            NavigateToSection("projects", true);
        }

        private void OnQuickJumpClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            string section = btn != null ? (btn.Tag as string ?? "projects") : "projects";
            _composerPlusOpen = false;
            ComposerPlusDrawer.Visibility = Visibility.Collapsed;
            SwitchMode("pro", false);
            NavigateToSection(section, true);
        }

        // ---- Helpers ----

        private static Brush GetResourceBrush(string key)
        {
            object val;
            if (Application.Current != null && Application.Current.Resources.TryGetValue(key, out val))
            {
                Brush b = val as Brush;
                if (b != null) return b;
            }
            return new SolidColorBrush(Colors.White);
        }

        private static Color GetResourceColor(string brushKey, Color fallback)
        {
            SolidColorBrush b = GetResourceBrush(brushKey) as SolidColorBrush;
            return b != null ? b.Color : fallback;
        }
    }
}

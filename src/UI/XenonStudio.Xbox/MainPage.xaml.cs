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
        private DispatcherTimer _autoSaveTimer;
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
            CancelAndDisposeCts(ref _geminiCts);
            CancelAndDisposeCts(ref _githubCts);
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
            await SaveDirtyDraftsAsync();
            if (_currentSession != null && _currentSession.Turns != null && _currentSession.Turns.Count > 0)
            {
                await ConversationService.SaveSessionAsync(_currentSession);
            }
            await PersistOrchestrationAsync();
            await SettingsService.SaveAsync(_settings);
            CancelAndDisposeCts(ref _geminiCts);
            CancelAndDisposeCts(ref _githubCts);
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

        // ---- Persistent Conversation Sessions (ConversationService) ----

        private async Task LoadConversationSessionsAsync()
        {
            _sessions = await ConversationService.LoadSessionsAsync();
            RefreshSessionsListView();

            ConversationSession match = !string.IsNullOrEmpty(_settings.ActiveConversationId)
                ? _sessions.FirstOrDefault(s => string.Equals(s.Id, _settings.ActiveConversationId, StringComparison.Ordinal))
                : null;

            if (match != null && match.Turns != null && match.Turns.Count > 0)
            {
                LoadSessionIntoStage(match);
            }
            else
            {
                StartFreshEmptySession();
            }
        }

        private void RefreshSessionsListView()
        {
            _suppressSessionSelection = true;
            try
            {
                SessionsListView.ItemsSource = null;
                SessionsListView.ItemsSource = _sessions;
                if (_currentSession != null)
                {
                    SessionsListView.SelectedItem = _sessions.FirstOrDefault(s => string.Equals(s.Id, _currentSession.Id, StringComparison.Ordinal));
                }
            }
            finally
            {
                _suppressSessionSelection = false;
            }
        }

        private void StartFreshEmptySession()
        {
            _currentSession = ConversationService.CreateNewSession(
                _settings.ActiveProjectName,
                _settings.SelectedAgentId,
                _settings.SelectedGeminiModel);
            _settings.ActiveConversationId = _currentSession.Id;
            ConversationFeedPanel.Children.Clear();
            SessionTitleText.Text = Loc("Nouvelle session", "New session");
            SessionTokensText.Text = "0 tok";
            SessionMetaText.Text = Loc("Prêt", "Ready");
            _lastProposedCode = null;
            AiDiffReviewPanel.Visibility = Visibility.Collapsed;
            AiDiffWell.Visibility = Visibility.Collapsed;
            AiApplyProposalBtn.Visibility = Visibility.Collapsed;
            AiDiffTitleText.Text = Loc("Aucune proposition de code dans cette session.", "No code proposals in this session.");
            SetConversationActiveState(false);
        }

        private void LoadSessionIntoStage(ConversationSession session)
        {
            if (session == null) return;
            _currentSession = session;
            _settings.ActiveConversationId = session.Id;
            ConversationFeedPanel.Children.Clear();

            SessionTitleText.Text = string.IsNullOrWhiteSpace(session.Title) ? Loc("Session", "Session") : session.Title;
            SessionTokensText.Text = session.TotalTokens + " tok";
            SessionMetaText.Text = (session.Turns != null ? session.Turns.Count : 0) + " msg";

            if (session.Turns != null && session.Turns.Count > 0)
            {
                for (int i = 0; i < session.Turns.Count; i++)
                {
                    ConversationTurn t = session.Turns[i];
                    StackPanel bodyHost;
                    TextBlock bodyFallback;
                    TextBlock metaBlock;
                    AppendConversationTurn(
                        string.IsNullOrEmpty(t.Role) ? (t.IsUser ? Loc("VOUS", "YOU") : "RA") : t.Role,
                        t.MetaLine ?? t.Timestamp ?? string.Empty,
                        t.Text ?? string.Empty,
                        t.IsUser,
                        !t.IsUser,
                        out bodyHost,
                        out bodyFallback,
                        out metaBlock);
                }
                SetConversationActiveState(true);
            }
            else
            {
                SetConversationActiveState(false);
            }
        }

        private void OnSessionListSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSessionSelection) return;
            ConversationSession picked = SessionsListView.SelectedItem as ConversationSession;
            if (picked != null)
            {
                LoadSessionIntoStage(picked);
            }
        }

        private async void OnSessionItemClick(object sender, ItemClickEventArgs e)
        {
            ConversationSession picked = e.ClickedItem as ConversationSession;
            if (picked != null)
            {
                LoadSessionIntoStage(picked);
                _settings.ActiveConversationId = picked.Id;
                await SettingsService.SaveAsync(_settings);
            }
        }

        private async void OnDeleteSessionClick(object sender, RoutedEventArgs e)
        {
            ConversationSession target = (SessionsListView.SelectedItem as ConversationSession) ?? _currentSession;
            if (target == null) return;
            await ConversationService.DeleteSessionAsync(target.Id);
            _sessions = await ConversationService.LoadSessionsAsync();
            RefreshSessionsListView();
            if (_currentSession != null && string.Equals(_currentSession.Id, target.Id, StringComparison.Ordinal))
            {
                StartFreshEmptySession();
            }
        }

        private void OnNewConversationClick(object sender, RoutedEventArgs e)
        {
            if (_geminiCts != null && !_geminiCts.IsCancellationRequested)
            {
                _geminiCts.Cancel();
            }
            HomePromptBox.Text = string.Empty;
            StartFreshEmptySession();
            HomePromptBox.Focus(FocusState.Programmatic);
        }

        // ---- Chat Mode State 0 <-> State 1 & Minimal '+' Composer ----

        private void SetConversationActiveState(bool active)
        {
            HeroWelcomePanel.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
            StarterIntentsPanel.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
            SessionHeaderBar.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            HomeChatScroll.Visibility = active ? Visibility.Visible : Visibility.Collapsed;

            HeroTopSpacerRow.Height = active ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            ConversationFeedRow.Height = active ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            HeroBottomSpacerRow.Height = active ? new GridLength(0) : new GridLength(1, GridUnitType.Star);

            ComposerAnchorStack.MaxWidth = active ? 940 : 780;
            HomePromptBox.MinHeight = active ? 52 : 68;
            HomePromptBox.FontSize = active ? 15 : 16;

            if (active)
            {
                CompositionEffects.AnimateEntrance(HomeChatScroll, _settings.ReducedMotion, 8f, 150);
            }
            ApplyChatChromeLayout();
        }

        private void OnToggleComposerPlusClick(object sender, RoutedEventArgs e)
        {
            _composerPlusOpen = !_composerPlusOpen;
            ComposerPlusDrawer.Visibility = _composerPlusOpen ? Visibility.Visible : Visibility.Collapsed;
            ComposerPlusBtn.Content = _composerPlusOpen ? "×" : "+";
            if (_composerPlusOpen)
            {
                CompositionEffects.AnimateEntrance(ComposerPlusDrawer, _settings.ReducedMotion, 6f, 130);
                DrawerAttachFileBtn.Focus(FocusState.Programmatic);
            }
        }

        private void UpdateComposerSummary()
        {
            bool isLocalRax = string.Equals(_settings.ActiveAiProvider, AiProviderIds.LocalRax, StringComparison.OrdinalIgnoreCase);

            string modelShort;
            if (isLocalRax)
            {
                modelShort = string.IsNullOrEmpty(_settings.SelectedLocalModel)
                    ? Loc("RA-X Local (aucun GGUF)", "RA-X Local (no GGUF)")
                    : _settings.SelectedLocalModel.Replace("local:", string.Empty);
                ComposerModelBtn.Content = "RA-X · " + (string.IsNullOrEmpty(_settings.SelectedLocalModel)
                    ? Loc("Local", "Local")
                    : _settings.SelectedLocalModel.Replace("local:", string.Empty));
                DrawerProviderBtn.Content = Loc("IA : Local RA-X", "AI: Local RA-X");
            }
            else
            {
                modelShort = string.IsNullOrEmpty(_settings.SelectedGeminiModel)
                    ? Loc("Gemini non configuré", "Gemini not configured")
                    : _settings.SelectedGeminiModel.Replace("models/", string.Empty);
                ComposerModelBtn.Content = string.IsNullOrEmpty(_settings.SelectedGeminiModel)
                    ? Loc("Configurer Gemini →", "Configure Gemini →")
                    : modelShort;
                DrawerProviderBtn.Content = Loc("IA : Cloud Gemini", "AI: Cloud Gemini");
            }

            AgentProfileView selAgent = ComposerAgentCombo.SelectedItem as AgentProfileView;
            string agentName = selAgent != null ? selAgent.DisplayName : (_settings.SelectedAgentId ?? "Main");
            HeroContextLine.Text = (_settings.ActiveProjectName ?? "RA-Starter") + " · " + modelShort + " · " + agentName;

            string posture = _settings.PermissionPosture ?? "ask";
            if (posture == "session") DrawerPermBtn.Content = Loc("Perm. : Autonome (session)", "Perm.: Autonomous (session)");
            else if (posture == "readonly") DrawerPermBtn.Content = Loc("Perm. : Lecture seule", "Perm.: Read-only");
            else DrawerPermBtn.Content = Loc("Perm. : Demander", "Perm.: Ask");

            if (_attachContextEnabled && _activeTab != null)
            {
                int bytes = Encoding.UTF8.GetByteCount(_activeTab.Content ?? string.Empty);
                DrawerAttachFileBtn.Content = Loc("Détacher : ", "Detach: ") + _activeTab.DisplayName + " (" + bytes + " o)";
            }
            else
            {
                DrawerAttachFileBtn.Content = Loc("Attacher le fichier actif", "Attach active file");
            }

            // Dynamic active context badges — ONLY shown when non-default!
            ComposerActiveBadgesPanel.Children.Clear();
            if (isLocalRax)
            {
                ComposerActiveBadgesPanel.Children.Add(BuildMiniBadge("LOCAL · RA-X", true));
            }
            if (_attachContextEnabled && _activeTab != null)
            {
                ComposerActiveBadgesPanel.Children.Add(BuildMiniBadge("★ " + _activeTab.DisplayName, true));
            }
            if (!string.Equals(_settings.SelectedAgentId ?? "main", "main", StringComparison.OrdinalIgnoreCase))
            {
                ComposerActiveBadgesPanel.Children.Add(BuildMiniBadge(agentName, false));
            }
            if (posture != "ask")
            {
                ComposerActiveBadgesPanel.Children.Add(BuildMiniBadge(posture == "session" ? "AUTO" : "RO", posture == "session"));
            }
        }

        private Border BuildMiniBadge(string text, bool highlight)
        {
            return new Border
            {
                Background = highlight ? GetResourceBrush("RaVoltTintBrush") : GetResourceBrush("RaIndigoSurfaceBrush"),
                BorderBrush = highlight ? GetResourceBrush("RaVoltRimBrush") : GetResourceBrush("RaBorderSubtleBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(7, 2, 7, 2),
                Child = new TextBlock
                {
                    Text = text,
                    FontFamily = (FontFamily)Application.Current.Resources["RaMonoFont"],
                    FontSize = 11,
                    Foreground = highlight ? GetResourceBrush("RaVoltBrush") : GetResourceBrush("RaTextSecondaryBrush")
                }
            };
        }

        private async void OnComposerAgentSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressComposerAgentChanged) return;
            AgentProfileView agent = ComposerAgentCombo.SelectedItem as AgentProfileView;
            if (agent == null) return;
            _settings.SelectedAgentId = agent.Id;
            await SettingsService.SaveAsync(_settings);
            UpdateComposerSummary();
        }

        private async void OnComposerModelClick(object sender, RoutedEventArgs e)
        {
            if (string.Equals(_settings.ActiveAiProvider, AiProviderIds.LocalRax, StringComparison.OrdinalIgnoreCase))
            {
                _localRaxModels = await AiRouterService.ResolveProvider(AiProviderIds.LocalRax).ListModelsAsync(CancellationToken.None);
                if (_localRaxModels == null || _localRaxModels.Count == 0)
                {
                    SetHorizonState("warn", Loc("Aucun fichier .gguf dans LocalState/models/", "No .gguf files found in LocalState/models/"));
                    UpdateComposerSummary();
                    return;
                }
                int lIdx = _localRaxModels.FindIndex(m => string.Equals(m.ModelId, _settings.SelectedLocalModel, StringComparison.OrdinalIgnoreCase));
                int lNext = (lIdx + 1) % _localRaxModels.Count;
                _settings.SelectedLocalModel = _localRaxModels[lNext].ModelId;
                await SettingsService.SaveAsync(_settings);
                UpdateComposerSummary();
                return;
            }

            if (_discoveredModels == null || _discoveredModels.Count == 0)
            {
                SwitchMode("pro", false);
                NavigateToSection("ai", true);
                return;
            }
            int idx = _discoveredModels.FindIndex(m => string.Equals(m.Name, _settings.SelectedGeminiModel, StringComparison.OrdinalIgnoreCase));
            int next = (idx + 1) % _discoveredModels.Count;
            _settings.SelectedGeminiModel = _discoveredModels[next].Name;
            await SettingsService.SaveAsync(_settings);
            await RefreshGeminiStatusBadgeAsync();
            UpdateComposerSummary();
        }

        private async void OnToggleAiProviderClick(object sender, RoutedEventArgs e)
        {
            bool currentlyLocal = string.Equals(_settings.ActiveAiProvider, AiProviderIds.LocalRax, StringComparison.OrdinalIgnoreCase);
            _settings.ActiveAiProvider = currentlyLocal ? AiProviderIds.CloudGemini : AiProviderIds.LocalRax;
            if (!currentlyLocal)
            {
                _localRaxModels = await AiRouterService.ResolveProvider(AiProviderIds.LocalRax).ListModelsAsync(CancellationToken.None);
                if (_localRaxModels.Count > 0 && string.IsNullOrEmpty(_settings.SelectedLocalModel))
                {
                    _settings.SelectedLocalModel = _localRaxModels[0].ModelId;
                }
            }
            await SettingsService.SaveAsync(_settings);
            UpdateComposerSummary();
            SetHorizonState("ready", currentlyLocal
                ? Loc("Fournisseur IA : Cloud Gemini", "AI Provider: Cloud Gemini")
                : Loc("Fournisseur IA : Local RA-X", "AI Provider: Local RA-X"));
        }

        private async void OnRetryLastPromptClick(object sender, RoutedEventArgs e)
        {
            if (_geminiCts != null || _currentSession == null || _currentSession.Turns == null)
            {
                return;
            }
            ConversationTurn lastUser = _currentSession.Turns.LastOrDefault(t => t.IsUser && !string.IsNullOrWhiteSpace(t.Text));
            if (lastUser == null)
            {
                return;
            }
            HomePromptBox.Text = lastUser.Text;
            await SendGeminiPromptAsync();
        }

        private async void OnCyclePermissionPostureClick(object sender, RoutedEventArgs e)
        {
            string current = _settings.PermissionPosture ?? "ask";
            string next = current == "ask" ? "session" : (current == "session" ? "readonly" : "ask");
            _settings.PermissionPosture = next;
            XenonCoreBridge.ApplyPermissionPosture(next);
            await PersistOrchestrationAsync();
            await SettingsService.SaveAsync(_settings);
            await ActivityService.RecordAsync(
                "security",
                "info",
                Loc("Posture de permissions", "Permission posture"),
                next,
                "agents");
            UpdateComposerSummary();
        }

        private void OnToggleAttachContextClick(object sender, RoutedEventArgs e)
        {
            _attachContextEnabled = !_attachContextEnabled;
            UpdateComposerSummary();
        }

        private void OnComposerTemplateSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressTemplateChanged) return;
            PromptTemplateView tpl = ComposerTemplateCombo.SelectedItem as PromptTemplateView;
            if (tpl == null) return;
            Dictionary<string, string> vars = new Dictionary<string, string>
            {
                { "project", _settings.ActiveProjectName ?? "RA-Starter" },
                { "file", _activeTab != null ? _activeTab.RelativePath : "README.md" },
                { "language", _activeTab != null ? _activeTab.Language : "rust" }
            };
            string rendered = XenonCoreBridge.RenderPrompt(tpl.Id, vars);
            HomePromptBox.Text = string.IsNullOrEmpty(rendered) ? tpl.Template : rendered;
            _composerPlusOpen = false;
            ComposerPlusDrawer.Visibility = Visibility.Collapsed;
            ComposerPlusBtn.Content = "+";
            HomePromptBox.Focus(FocusState.Programmatic);
        }

        private void OnStarterIntentClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            string intent = btn != null ? btn.Tag as string : string.Empty;
            if (intent == "explore")
            {
                HomePromptBox.Text = Loc(
                    "Explore l'architecture du projet « " + _settings.ActiveProjectName + " » et propose les prochaines étapes concrètes.",
                    "Explore the architecture of project '" + _settings.ActiveProjectName + "' and propose concrete next steps.");
                HomePromptBox.Focus(FocusState.Programmatic);
            }
            else if (intent == "review")
            {
                if (_activeTab != null)
                {
                    _attachContextEnabled = true;
                    UpdateComposerSummary();
                    HomePromptBox.Text = Loc(
                        "Inspecte le fichier actif, relève les risques techniques et propose une amélioration propre.",
                        "Inspect the active file, flag technical risks, and propose a clean improvement.");
                    HomePromptBox.Focus(FocusState.Programmatic);
                }
                else
                {
                    SwitchMode("pro", false);
                    NavigateToSection("code", true);
                }
            }
            else if (intent == "console")
            {
                SwitchMode("pro", false);
                NavigateToSection("console", true);
            }
        }

        private async Task RefreshPromptTemplatesAsync()
        {
            _suppressTemplateChanged = true;
            try
            {
                ComposerTemplateCombo.ItemsSource = XenonCoreBridge.ListPrompts();
                ComposerTemplateCombo.SelectedIndex = -1;
            }
            finally
            {
                _suppressTemplateChanged = false;
            }
            await Task.CompletedTask;
        }

        private async void OnHomePromptKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                await SendGeminiPromptAsync();
            }
        }

        private async void OnHomeSendClick(object sender, RoutedEventArgs e)
        {
            await SendGeminiPromptAsync();
        }

        private void OnHomeCancelClick(object sender, RoutedEventArgs e)
        {
            if (_geminiCts != null && !_geminiCts.IsCancellationRequested)
            {
                _geminiCts.Cancel();
            }
        }

        private void AppendConversationTurn(
            string roleLabel,
            string meta,
            string text,
            bool isUser,
            bool renderMarkdown,
            out StackPanel bodyHostOut,
            out TextBlock bodyFallbackOut,
            out TextBlock metaOut)
        {
            Brush volt = GetResourceBrush("RaVoltBrush");
            Brush indigo = GetResourceBrush("RaIndigoTextBrush");
            Brush primary = GetResourceBrush("RaTextPrimaryBrush");
            Brush muted = GetResourceBrush("RaTextMutedBrush");
            Brush userWash = new SolidColorBrush(Color.FromArgb(46, 69, 70, 95));

            Border block = new Border
            {
                Background = isUser ? userWash : new SolidColorBrush(Colors.Transparent),
                BorderBrush = isUser ? volt : GetResourceBrush("RaBorderSubtleBrush"),
                BorderThickness = isUser ? new Thickness(3, 0, 0, 0) : new Thickness(0, 0, 0, 1),
                CornerRadius = isUser ? new CornerRadius(0, 4, 4, 0) : new CornerRadius(0),
                Padding = isUser ? new Thickness(16, 12, 16, 12) : new Thickness(4, 6, 4, 16)
            };

            StackPanel outer = new StackPanel { Spacing = 8 };
            Grid header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock who = new TextBlock
            {
                Text = roleLabel,
                FontFamily = (FontFamily)Application.Current.Resources["RaMonoFont"],
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = isUser ? volt : indigo
            };
            Grid.SetColumn(who, 0);

            TextBlock metaBlock = new TextBlock
            {
                Text = meta ?? string.Empty,
                FontFamily = (FontFamily)Application.Current.Resources["RaMonoFont"],
                FontSize = 11,
                Foreground = muted
            };
            Grid.SetColumn(metaBlock, 1);

            header.Children.Add(who);
            header.Children.Add(metaBlock);
            outer.Children.Add(header);

            StackPanel bodyHost = new StackPanel { Spacing = 8 };
            TextBlock bodyFallback = new TextBlock
            {
                Text = text ?? string.Empty,
                FontFamily = (FontFamily)Application.Current.Resources["RaBodyFont"],
                FontSize = 15.5,
                LineHeight = 24,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Foreground = primary
            };

            if (renderMarkdown && !string.IsNullOrEmpty(text))
            {
                DiffCodeExtractor.RenderMessageContent(bodyHost, text, CopySnippetToClipboard, OpenSnippetInDiffSheet);
            }
            else
            {
                bodyHost.Children.Add(bodyFallback);
            }

            outer.Children.Add(bodyHost);
            block.Child = outer;

            ConversationFeedPanel.Children.Add(block);
            HomeChatScroll.UpdateLayout();
            HomeChatScroll.ChangeView(null, HomeChatScroll.ScrollableHeight, null);

            bodyHostOut = bodyHost;
            bodyFallbackOut = bodyFallback;
            metaOut = metaBlock;
        }

        private void CopySnippetToClipboard(string code)
        {
            if (string.IsNullOrEmpty(code)) return;
            DataPackage pkg = new DataPackage();
            pkg.SetText(code);
            Clipboard.SetContent(pkg);
            SetHorizonState("ok", Loc("Extrait copié", "Snippet copied"));
        }

        private void OpenSnippetInDiffSheet(string code)
        {
            if (string.IsNullOrEmpty(code)) return;
            _lastProposedCode = code;
            AiDiffTitleText.Text = _activeTab != null
                ? Loc("Proposition → ", "Proposal → ") + _activeTab.RelativePath
                : Loc("Ouvrez un fichier dans Code pour comparer.", "Open a file in Code to compare.");
            AiDiffReviewPanel.Visibility = Visibility.Visible;
            _artifactSheetOpen = true;
            ApplyChatChromeLayout();
            SwitchSheetTab("diff");
            OnAiCompareDiffClick(null, null);
        }

        private async Task SendGeminiPromptAsync()
        {
            string prompt = HomePromptBox.Text;
            if (string.IsNullOrWhiteSpace(prompt)) return;

            _composerPlusOpen = false;
            ComposerPlusDrawer.Visibility = Visibility.Collapsed;
            ComposerPlusBtn.Content = "+";

            if (_currentSession == null)
            {
                StartFreshEmptySession();
            }

            string providerId = string.IsNullOrWhiteSpace(_settings.ActiveAiProvider)
                ? AiProviderIds.CloudGemini
                : _settings.ActiveAiProvider;
            IAiProvider provider = AiRouterService.ResolveProvider(providerId);
            string model = provider.IsLocal ? (_settings.SelectedLocalModel ?? string.Empty) : (_settings.SelectedGeminiModel ?? string.Empty);

            if (!provider.IsLocal && string.IsNullOrWhiteSpace(model))
            {
                SetConversationActiveState(true);
                StackPanel hErr;
                TextBlock bErr, mErr;
                AppendConversationTurn("RA", Loc("Configuration requise", "Setup required"),
                    Loc("Aucune clé ou modèle Gemini configuré. Ouvrez le Mode Pro → Fournisseurs IA (ou cliquez la pastille modèle) pour découvrir les modèles disponibles.",
                        "No Gemini key or model configured yet. Open Pro Mode → AI Providers (or click the model pill) to discover available models."),
                    false, false, out hErr, out bErr, out mErr);
                SetHorizonState("warn", Loc("Modèle requis", "Model required"));
                return;
            }

            AgentProfileView selAgent = ComposerAgentCombo.SelectedItem as AgentProfileView;
            string agentId = selAgent != null ? selAgent.Id : (_settings.SelectedAgentId ?? "main");
            string agentLabel = selAgent != null ? selAgent.DisplayName : agentId;

            string sysInstruction = _settings.GeminiSystemInstruction ?? string.Empty;
            if (selAgent != null && !string.IsNullOrWhiteSpace(selAgent.Role))
            {
                sysInstruction = "[Agent: " + selAgent.DisplayName + " — " + selAgent.Role + "]\n" + sysInstruction;
            }

            // Capture bounded multi-turn history BEFORE appending the new user turn.
            List<AiMessageTurn> historyTurns = AiRouterService.BuildHistoryTurns(_currentSession, 12, 24000);

            AiGenerationRequest req = new AiGenerationRequest
            {
                ProviderId = provider.ProviderId,
                Model = model,
                Prompt = prompt,
                SystemInstruction = sysInstruction,
                AgentId = agentId,
                Temperature = _settings.GeminiTemperature,
                MaxOutputTokens = _settings.GeminiMaxOutputTokens,
                StreamingEnabled = _settings.GeminiStreamingEnabled,
                UserApprovedContextDisclosure = provider.IsLocal,
                HistoryTurns = historyTurns
            };

            if (_attachContextEnabled && _activeTab != null)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(_activeTab.Content ?? string.Empty);
                req.AttachedFiles.Add(new AiFileAttachment
                {
                    RelativePath = _activeTab.RelativePath,
                    Content = _activeTab.Content ?? string.Empty,
                    ByteSize = bytes.Length
                });

                if (!provider.IsLocal)
                {
                    List<GeminiFileContextItem> disclosureItems = new List<GeminiFileContextItem>
                    {
                        new GeminiFileContextItem
                        {
                            RelativePath = _activeTab.RelativePath,
                            Content = _activeTab.Content ?? string.Empty,
                            ByteSize = bytes.Length
                        }
                    };
                    string summary = GeminiChatService.BuildDisclosureSummary(model, disclosureItems);
                    ContentDialog dlg = new ContentDialog
                    {
                        Title = Loc("Autoriser l'envoi du fichier ?", "Authorize file transmission?"),
                        Content = Loc(
                            "Les données suivantes vont être transmises à Google Gemini :\n\n" + summary,
                            "The following data will be sent to Google Gemini:\n\n" + summary),
                        PrimaryButtonText = Loc("Autoriser et envoyer", "Authorize & send"),
                        CloseButtonText = Loc("Annuler", "Cancel")
                    };
                    if (await dlg.ShowAsync() != ContentDialogResult.Primary)
                    {
                        SetHorizonState("warn", Loc("Envoi annulé (confidentialité)", "Send cancelled (privacy)"));
                        return;
                    }
                    req.UserApprovedContextDisclosure = true;
                }
            }

            SetConversationActiveState(true);
            HomePromptBox.Text = string.Empty;

            string displayModelLabel = provider.IsLocal
                ? (string.IsNullOrEmpty(model) ? "RA-X Local" : "RA-X · " + model.Replace("local:", string.Empty))
                : model.Replace("models/", string.Empty);

            string timeLabel = DateTime.Now.ToString("HH:mm");
            StackPanel userHost;
            TextBlock userBody, userMeta;
            AppendConversationTurn(Loc("VOUS", "YOU"), timeLabel, prompt, true, false, out userHost, out userBody, out userMeta);
            AppendConversationTurn(
                agentLabel + " · " + displayModelLabel,
                Loc("en cours…", "running…"),
                string.Empty,
                false,
                false,
                out _activeStreamContainer,
                out _activeStreamTextBlock,
                out _activeStreamMetaBlock);

            _currentSession.Turns.Add(new ConversationTurn
            {
                Role = Loc("VOUS", "YOU"),
                Text = prompt,
                MetaLine = timeLabel,
                Timestamp = DateTimeOffset.UtcNow.ToString("O"),
                IsUser = true
            });
            if (_currentSession.Turns.Count == 1)
            {
                string compact = prompt.Replace("\r", " ").Replace("\n", " ").Trim();
                _currentSession.Title = compact.Length > 48 ? compact.Substring(0, 48) + "…" : compact;
                SessionTitleText.Text = _currentSession.Title;
            }
            _currentSession.Model = model;
            _currentSession.AgentId = agentId;

            // Persist user turn immediately so cancellation, crashes, or errors never lose the conversation.
            await ConversationService.SaveSessionAsync(_currentSession);
            _sessions = await ConversationService.LoadSessionsAsync();
            RefreshSessionsListView();
            await SettingsService.SaveAsync(_settings);

            string taskTitle = prompt.Length > 42 ? prompt.Substring(0, 41) + "…" : prompt;
            CoreCallResult createRes = XenonCoreBridge.CreateTask(taskTitle, prompt, agentId, null, 2);
            string createdTaskId = ExtractCreatedTaskId(createRes.RawJson);
            if (!string.IsNullOrEmpty(createdTaskId))
            {
                XenonCoreBridge.TransitionTask(createdTaskId, "running");
            }
            SessionMetaText.Text = Loc("Agent actif : ", "Active agent: ") + agentLabel;
            UpdateAgentBeacon(XenonCoreBridge.ListTasks());

            CancelAndDisposeCts(ref _geminiCts);
            CancellationTokenSource runCts = new CancellationTokenSource();
            _geminiCts = runCts;
            HomeSendBtn.IsEnabled = false;
            HomeSendBtn.Visibility = Visibility.Collapsed;
            HomeCancelBtn.Visibility = Visibility.Visible;
            _lastProposedCode = null;
            BeginBusy(provider.IsLocal ? Loc("RA-X en cours…", "RA-X running…") : Loc("Gemini en cours…", "Gemini running…"));

            try
            {
                StringBuilder streamBuf = new StringBuilder();
                Action<string> onDelta = _settings.GeminiStreamingEnabled
                    ? (Action<string>)(delta =>
                    {
                        if (_isUnloaded || Dispatcher == null) return;
                        var _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                        {
                            streamBuf.Append(delta);
                            if (_activeStreamTextBlock != null)
                            {
                                _activeStreamTextBlock.Text = streamBuf.ToString();
                                HomeChatScroll.ChangeView(null, HomeChatScroll.ScrollableHeight, null);
                            }
                        });
                    })
                    : null;

                AiGenerationResult result = await AiRouterService.ExecuteAsync(req, onDelta, runCts.Token);

                if (result.Ok)
                {
                    string tpsSuffix = result.TokensPerSecond > 0.0
                        ? string.Format(System.Globalization.CultureInfo.InvariantCulture, " · {0:0.1} tok/s", result.TokensPerSecond)
                        : string.Empty;
                    string metaLine = string.Format("OK · {0} ms · {1} tok{2}", result.ElapsedMs, result.TotalTokenCount, tpsSuffix);
                    _currentSession.TotalTokens += result.TotalTokenCount;
                    _currentSession.Model = model;
                    _currentSession.AgentId = agentId;
                    SessionTokensText.Text = _currentSession.TotalTokens + " tok";
                    SessionMetaText.Text = Loc("Terminé · ", "Done · ") + result.ElapsedMs + " ms" + tpsSuffix;

                    if (_activeStreamMetaBlock != null) _activeStreamMetaBlock.Text = metaLine;
                    if (_activeStreamContainer != null)
                    {
                        DiffCodeExtractor.RenderMessageContent(
                            _activeStreamContainer,
                            result.ResponseText ?? string.Empty,
                            CopySnippetToClipboard,
                            OpenSnippetInDiffSheet);
                    }

                    string proposed = DiffCodeExtractor.ExtractFirstCodeBlock(result.ResponseText);
                    _currentSession.Turns.Add(new ConversationTurn
                    {
                        Role = agentLabel + " · " + displayModelLabel,
                        AgentLabel = agentLabel,
                        Model = model,
                        Text = result.ResponseText ?? string.Empty,
                        MetaLine = metaLine,
                        Timestamp = DateTimeOffset.UtcNow.ToString("O"),
                        IsUser = false,
                        HasCodeProposal = !string.IsNullOrEmpty(proposed)
                    });

                    await ConversationService.SaveSessionAsync(_currentSession);
                    _sessions = await ConversationService.LoadSessionsAsync();
                    RefreshSessionsListView();
                    await SettingsService.SaveAsync(_settings);

                    if (!string.IsNullOrEmpty(createdTaskId))
                    {
                        XenonCoreBridge.TransitionTask(createdTaskId, "completed", null, result.TotalTokenCount + " tok");
                    }
                    await ActivityService.RecordAsync("ai", "ok", provider.DisplayName + " OK", displayModelLabel + " (" + result.TotalTokenCount + " tok)", "console");

                    if (!string.IsNullOrEmpty(proposed))
                    {
                        _lastProposedCode = proposed;
                        AiDiffTitleText.Text = _activeTab != null
                            ? Loc("Code proposé → ", "Proposed code → ") + _activeTab.RelativePath
                            : Loc("Code proposé (ouvrez un fichier pour comparer)", "Proposed code (open a file to diff)");
                        AiDiffReviewPanel.Visibility = Visibility.Visible;
                        _artifactSheetOpen = true;
                        ApplyChatChromeLayout();
                        SwitchSheetTab("diff");
                    }
                }
                else if (result.Cancelled)
                {
                    string partial = result.ResponseText ?? string.Empty;
                    string cancelMeta = string.Format(Loc("Annulé · {0} ms", "Cancelled · {0} ms"), result.ElapsedMs);
                    SessionMetaText.Text = Loc("Annulé", "Cancelled");
                    if (_activeStreamMetaBlock != null) _activeStreamMetaBlock.Text = cancelMeta;
                    string persistedText = string.IsNullOrWhiteSpace(partial)
                        ? Loc("[Génération annulée par l'utilisateur]", "[Generation cancelled by user]")
                        : partial + "\n\n" + Loc("[Génération annulée]", "[Generation cancelled]");
                    if (_activeStreamTextBlock != null)
                    {
                        _activeStreamTextBlock.Text = persistedText;
                    }
                    _currentSession.Turns.Add(new ConversationTurn
                    {
                        Role = agentLabel + " · " + displayModelLabel,
                        AgentLabel = agentLabel,
                        Model = model,
                        Text = persistedText,
                        MetaLine = cancelMeta,
                        Timestamp = DateTimeOffset.UtcNow.ToString("O"),
                        IsUser = false,
                        HasCodeProposal = false
                    });
                    await ConversationService.SaveSessionAsync(_currentSession);
                    _sessions = await ConversationService.LoadSessionsAsync();
                    RefreshSessionsListView();
                    await SettingsService.SaveAsync(_settings);

                    if (!string.IsNullOrEmpty(createdTaskId))
                    {
                        XenonCoreBridge.TransitionTask(createdTaskId, "cancelled");
                    }
                    await ActivityService.RecordAsync("ai", "warn", provider.DisplayName + " annulé", displayModelLabel, "console");
                }
                else
                {
                    string errMeta = string.Format(Loc("Erreur · {0} ms", "Error · {0} ms"), result.ElapsedMs);
                    SessionMetaText.Text = Loc("Erreur", "Error");
                    if (_activeStreamMetaBlock != null) _activeStreamMetaBlock.Text = errMeta;
                    string partial = result.ResponseText ?? string.Empty;
                    string errDetail = string.IsNullOrWhiteSpace(result.ErrorMessage)
                        ? Loc("Erreur inconnue.", "Unknown error.")
                        : result.ErrorMessage;
                    string persistedText = string.IsNullOrWhiteSpace(partial)
                        ? "[Erreur] " + errDetail
                        : partial + "\n\n[Erreur] " + errDetail;
                    if (_activeStreamTextBlock != null)
                    {
                        _activeStreamTextBlock.Text = persistedText;
                    }
                    _currentSession.Turns.Add(new ConversationTurn
                    {
                        Role = agentLabel + " · " + displayModelLabel,
                        AgentLabel = agentLabel,
                        Model = model,
                        Text = persistedText,
                        MetaLine = errMeta,
                        Timestamp = DateTimeOffset.UtcNow.ToString("O"),
                        IsUser = false,
                        HasCodeProposal = false
                    });
                    await ConversationService.SaveSessionAsync(_currentSession);
                    _sessions = await ConversationService.LoadSessionsAsync();
                    RefreshSessionsListView();
                    await SettingsService.SaveAsync(_settings);

                    if (!string.IsNullOrEmpty(createdTaskId))
                    {
                        XenonCoreBridge.TransitionTask(createdTaskId, "failed", result.ErrorMessage);
                    }
                    await ActivityService.RecordAsync("ai", "error", "Erreur " + provider.DisplayName, result.ErrorMessage, "ai");
                }
                await RefreshAgentsViewAsync();
                await RefreshGeminiHistoryAsync();
            }
            finally
            {
                HomeSendBtn.IsEnabled = true;
                HomeSendBtn.Visibility = Visibility.Visible;
                HomeCancelBtn.Visibility = Visibility.Collapsed;
                _activeStreamContainer = null;
                _activeStreamTextBlock = null;
                _activeStreamMetaBlock = null;
                EndBusy();
                if (ReferenceEquals(_geminiCts, runCts))
                {
                    _geminiCts = null;
                }
                runCts.Dispose();
            }
        }

        private string ExtractCreatedTaskId(string rawJson)
        {
            Windows.Data.Json.JsonObject root;
            Windows.Data.Json.JsonObject taskObj;
            if (Windows.Data.Json.JsonObject.TryParse(rawJson ?? string.Empty, out root) &&
                JsonHelpers.TryGetObject(root, "task", out taskObj))
            {
                return JsonHelpers.GetString(taskObj, "id", string.Empty);
            }
            return string.Empty;
        }

        // ---- Artifact Sheet Tabs ----

        private void OnSheetTabClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            if (btn != null && btn.Tag is string)
            {
                SwitchSheetTab((string)btn.Tag);
            }
        }

        private void SwitchSheetTab(string tab)
        {
            SheetDiffPanel.Visibility = tab == "diff" ? Visibility.Visible : Visibility.Collapsed;
            SheetFilesList.Visibility = tab == "files" ? Visibility.Visible : Visibility.Collapsed;
            SheetTermPanel.Visibility = tab == "terminal" ? Visibility.Visible : Visibility.Collapsed;
            SheetTaskPanel.Visibility = tab == "task" ? Visibility.Visible : Visibility.Collapsed;

            Brush volt = GetResourceBrush("RaVoltBrush");
            Brush primary = GetResourceBrush("RaTextPrimaryBrush");
            Brush muted = GetResourceBrush("RaTextMutedBrush");
            Brush transparent = new SolidColorBrush(Colors.Transparent);

            Button[] tabs = { SheetTabDiffBtn, SheetTabFilesBtn, SheetTabTermBtn, SheetTabTaskBtn };
            for (int i = 0; i < tabs.Length; i++)
            {
                Button b = tabs[i];
                bool on = string.Equals(b.Tag as string, tab, StringComparison.OrdinalIgnoreCase);
                b.BorderBrush = on ? volt : transparent;
                b.Foreground = on ? primary : muted;
            }
        }

        private async void OnSheetFileItemClick(object sender, ItemClickEventArgs e)
        {
            WorkspaceFileEntry entry = e.ClickedItem as WorkspaceFileEntry;
            if (entry == null || entry.IsDirectory) return;
            await OpenFileInEditorAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, entry.RelativePath, true);
        }

        private async void OnSheetTerminalKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                await RunSheetTerminalAsync();
            }
        }

        private async void OnSheetTerminalRunClick(object sender, RoutedEventArgs e)
        {
            await RunSheetTerminalAsync();
        }

        private async Task RunSheetTerminalAsync()
        {
            string cmd = SheetTerminalInput.Text;
            if (string.IsNullOrWhiteSpace(cmd)) return;
            SheetTerminalInput.Text = string.Empty;

            List<TaskViewModel> tasks = XenonCoreBridge.ListTasks();
            string stateJson = await WorkspaceService.BuildTerminalStateJsonAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, _terminalCwd, tasks);
            TerminalExecResult res = XenonCoreBridge.ExecuteTerminalWithState(cmd, stateJson);

            if (res.Action == "clear")
            {
                SheetTerminalOutput.Text = string.Empty;
                return;
            }
            if (res.Action == "mkdir" && !string.IsNullOrEmpty(res.TargetPath))
            {
                if (await EnsurePermissionAsync("create_file", res.TargetPath, "Créer le dossier via le terminal ?", "Create folder via terminal?"))
                {
                    await WorkspaceService.CreateFolderAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, res.TargetPath);
                    await RefreshFilesListAsync();
                }
                else
                {
                    res.Output = Loc("[Permission refusée] mkdir bloqué.", "[Permission denied] mkdir blocked.");
                }
            }
            else if (res.Action == "touch" && !string.IsNullOrEmpty(res.TargetPath))
            {
                if (await EnsurePermissionAsync("create_file", res.TargetPath, "Créer le fichier via le terminal ?", "Create file via terminal?"))
                {
                    await WorkspaceService.WriteFileAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, res.TargetPath, string.Empty, false);
                    await RefreshFilesListAsync();
                }
                else
                {
                    res.Output = Loc("[Permission refusée] touch bloqué.", "[Permission denied] touch blocked.");
                }
            }
            else if (res.Action == "cd" && !string.IsNullOrEmpty(res.TargetPath))
            {
                _terminalCwd = res.TargetPath;
                TerminalCwdText.Text = _terminalCwd;
            }
            string formatted = "$ " + cmd + "\n" + (string.IsNullOrEmpty(res.Output) ? "OK" : res.Output);
            SheetTerminalOutput.Text = string.IsNullOrEmpty(SheetTerminalOutput.Text) || SheetTerminalOutput.Text.StartsWith("ls, pwd", StringComparison.Ordinal)
                ? formatted
                : SheetTerminalOutput.Text + "\n\n" + formatted;
        }

        private void OnAiCompareDiffClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_lastProposedCode)) return;
            if (_activeTab == null)
            {
                AiDiffTitleText.Text = Loc("Ouvrez d'abord un fichier dans Code Studio.", "Open a file in Code Studio first.");
                return;
            }

            DiffComputeResult diff = XenonCoreBridge.ComputeDiff(_activeTab.Content ?? string.Empty, _lastProposedCode, 3);
            if (diff.Ok)
            {
                AiDiffTitleText.Text = string.Format("{0}  (+{1} -{2})", _activeTab.RelativePath, diff.Added, diff.Removed);
                DiffCodeExtractor.RenderColorizedUnifiedDiff(AiDiffRichOutput, diff.Unified);
                AiDiffWell.Visibility = Visibility.Visible;
                AiApplyProposalBtn.Visibility = Visibility.Visible;
            }
        }

        private async void OnAiApplyProposalClick(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null || _lastProposedCode == null) return;
            if (!await EnsurePermissionAsync(
                "modify_file",
                _activeTab.RelativePath,
                "Appliquer la proposition de code IA au fichier actif ?",
                "Apply AI code proposal to the active file?"))
            {
                return;
            }
            bool ok = await WorkspaceService.WriteFileAsync(
                _activeTab.WorkspaceId,
                _activeTab.ProjectName,
                _activeTab.RelativePath,
                _lastProposedCode,
                true);
            if (ok)
            {
                _activeTab.Content = _lastProposedCode;
                _activeTab.IsDirty = false;
                await WorkspaceService.ClearRecoveryDraftAsync(_activeTab.WorkspaceId, _activeTab.ProjectName, _activeTab.RelativePath);
                LoadActiveTabIntoEditor();
                await RefreshCheckpointsListAsync();
                await RefreshTelemetryStripAsync();
                await ActivityService.RecordAsync("ai", "ok", "Diff IA appliqué", _activeTab.RelativePath + " (checkpoint SHA-256)", "code");
                AiDiffReviewPanel.Visibility = Visibility.Collapsed;
                AiDiffWell.Visibility = Visibility.Collapsed;
                AiApplyProposalBtn.Visibility = Visibility.Collapsed;
                AiDiffTitleText.Text = Loc("Modification appliquée (checkpoint SHA-256).", "Change applied (SHA-256 checkpoint).");
                _lastProposedCode = null;
                SetHorizonState("ok", Loc("Proposition appliquée (checkpoint SHA-256)", "Proposal applied (SHA-256 checkpoint)"));
            }
        }

        private void OnAiRejectProposalClick(object sender, RoutedEventArgs e)
        {
            AiDiffReviewPanel.Visibility = Visibility.Collapsed;
            AiDiffWell.Visibility = Visibility.Collapsed;
            AiApplyProposalBtn.Visibility = Visibility.Collapsed;
            AiDiffTitleText.Text = Loc("Proposition rejetée.", "Proposal rejected.");
            _lastProposedCode = null;
        }

        // ---- Pro Mode Navigation ----

        private void OnNavClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            if (btn != null && btn.Tag is string)
            {
                NavigateToSection((string)btn.Tag, true);
            }
        }

        private FrameworkElement GetProViewElement(string section)
        {
            switch (section)
            {
                case "projects": return ProjectsView;
                case "code": return CodeView;
                case "terminal": return TerminalView;
                case "agents": return AgentsView;
                case "github": return GitHubView;
                case "ai": return AIView;
                case "console": return ConsoleView;
                case "settings": return SettingsView;
                default: return ProjectsView;
            }
        }

        private Button GetNavButton(string section)
        {
            switch (section)
            {
                case "projects": return NavProjectsBtn;
                case "code": return NavCodeBtn;
                case "terminal": return NavTerminalBtn;
                case "agents": return NavAgentsBtn;
                case "github": return NavGitHubBtn;
                case "ai": return NavAIBtn;
                case "console": return NavConsoleBtn;
                case "settings": return NavSettingsBtn;
                default: return NavProjectsBtn;
            }
        }

        private void NavigateToSection(string section, bool moveFocus)
        {
            if (!ProSectionOrder.Contains(section)) section = "projects";
            _activeSection = section;
            _settings.ActiveSection = section;

            for (int i = 0; i < ProSectionOrder.Length; i++)
            {
                FrameworkElement view = GetProViewElement(ProSectionOrder[i]);
                if (view != null)
                {
                    view.Visibility = ProSectionOrder[i] == section ? Visibility.Visible : Visibility.Collapsed;
                }
            }

            CompositionEffects.AnimateEntrance(GetProViewElement(section), _settings.ReducedMotion, 8f, 150);

            Brush volt = GetResourceBrush("RaVoltBrush");
            Brush voltTint = GetResourceBrush("RaVoltTintBrush");
            Brush primary = GetResourceBrush("RaTextPrimaryBrush");
            Brush secondary = GetResourceBrush("RaTextSecondaryBrush");
            Brush transparent = new SolidColorBrush(Colors.Transparent);

            for (int i = 0; i < ProSectionOrder.Length; i++)
            {
                Button b = GetNavButton(ProSectionOrder[i]);
                bool active = ProSectionOrder[i] == section;
                b.Background = active ? voltTint : transparent;
                b.BorderBrush = active ? volt : transparent;
                b.Foreground = active ? primary : secondary;
            }

            if (moveFocus)
            {
                Button target = GetNavButton(section);
                if (target != null) target.Focus(FocusState.Programmatic);
            }
        }

        // ---- Command Palette, Radial & Xbox Controller ----

        private async void OnOpenPaletteClick(object sender, RoutedEventArgs e)
        {
            await OpenPaletteAsync();
        }

        private void OnOpenRadialClick(object sender, RoutedEventArgs e)
        {
            OpenOverlay(RadialOverlay, RadialTopBtn, RadialCard);
        }

        private async Task OpenPaletteAsync()
        {
            _overlayReturnFocus = FocusManager.GetFocusedElement() as Control;
            RadialOverlay.Visibility = Visibility.Collapsed;
            PaletteOverlay.Visibility = Visibility.Visible;
            await RebuildPaletteIndexAsync();
            PaletteSearchBox.Text = string.Empty;
            PaletteResultsList.ItemsSource = _paletteIndex;
            CompositionEffects.AnimateEntrance(PaletteCard, _settings.ReducedMotion, 12f, 150);
            PaletteSearchBox.Focus(FocusState.Programmatic);
        }

        private async Task RebuildPaletteIndexAsync()
        {
            List<PaletteCommandItem> items = new List<PaletteCommandItem>
            {
                new PaletteCommandItem { Id = "mode-chat", Category = "Mode", Title = Loc("Passer en Mode Chat", "Switch to Chat Mode"), Shortcut = "", Tag = "mode:chat" },
                new PaletteCommandItem { Id = "mode-pro", Category = "Mode", Title = Loc("Passer en Mode Pro", "Switch to Pro Mode"), Shortcut = "", Tag = "mode:pro" },
                new PaletteCommandItem { Id = "nav-proj", Category = "Pro", Title = Loc("Projets & Fichiers", "Projects & Files"), Shortcut = "", Tag = "nav:projects" },
                new PaletteCommandItem { Id = "nav-code", Category = "Pro", Title = "Code Studio", Shortcut = "", Tag = "nav:code" },
                new PaletteCommandItem { Id = "nav-term", Category = "Pro", Title = "Terminal", Shortcut = "", Tag = "nav:terminal" },
                new PaletteCommandItem { Id = "nav-agents", Category = "Pro", Title = Loc("Agents & Graphe DAG", "Agents & DAG Graph"), Shortcut = "", Tag = "nav:agents" },
                new PaletteCommandItem { Id = "nav-gh", Category = "Pro", Title = "GitHub & CI/CD", Shortcut = "", Tag = "nav:github" },
                new PaletteCommandItem { Id = "nav-ai", Category = "Pro", Title = Loc("Fournisseurs IA (Gemini)", "AI Providers (Gemini)"), Shortcut = "", Tag = "nav:ai" },
                new PaletteCommandItem { Id = "nav-con", Category = "Pro", Title = Loc("Console, Device Portal & Diagnostics", "Console, Device Portal & Diagnostics"), Shortcut = "", Tag = "nav:console" },
                new PaletteCommandItem { Id = "nav-set", Category = "Pro", Title = Loc("Paramètres & Guide", "Settings & Guide"), Shortcut = "", Tag = "nav:settings" },
                new PaletteCommandItem { Id = "act-new", Category = "Session", Title = Loc("Nouvelle conversation RA", "New RA conversation"), Shortcut = "", Tag = "action:newchat" },
                new PaletteCommandItem { Id = "act-zen", Category = "Action", Title = Loc("Basculer mode Zen", "Toggle Zen mode"), Shortcut = "LT+RT", Tag = "action:zen" },
                new PaletteCommandItem { Id = "act-save", Category = "Action", Title = Loc("Enregistrer le fichier actif", "Save active file"), Shortcut = "Ctrl+S", Tag = "action:save" },
                new PaletteCommandItem { Id = "act-fmt", Category = "Action", Title = Loc("Formater le code actif", "Format active code"), Shortcut = "", Tag = "action:format" },
                new PaletteCommandItem { Id = "act-zip", Category = "Action", Title = Loc("Exporter projet en ZIP", "Export project as ZIP"), Shortcut = "", Tag = "action:export" },
                new PaletteCommandItem { Id = "act-diag", Category = "Action", Title = Loc("Relancer les diagnostics Rust", "Run Rust diagnostics"), Shortcut = "", Tag = "action:diag" },
                new PaletteCommandItem { Id = "cmd-neo", Category = "Terminal", Title = "neofetch (RA · Ultraviolet Voltage)", Shortcut = "", Tag = "cmd:neofetch" }
            };

            List<WorkspaceFileEntry> files = await WorkspaceService.ListProjectFilesAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
            for (int i = 0; i < files.Count; i++)
            {
                if (files[i].IsDirectory) continue;
                items.Add(new PaletteCommandItem
                {
                    Id = "file-" + i,
                    Category = Loc("Fichier", "File"),
                    Title = files[i].RelativePath,
                    Shortcut = files[i].IsFavorite ? "★" : string.Empty,
                    Tag = "file:" + files[i].RelativePath
                });
            }
            _paletteIndex = items;
        }

        private void OnPaletteSearchChanged(object sender, TextChangedEventArgs e)
        {
            string q = (PaletteSearchBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(q))
            {
                PaletteResultsList.ItemsSource = _paletteIndex;
                return;
            }
            PaletteResultsList.ItemsSource = _paletteIndex
                .Where(item =>
                    item.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    item.Category.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
        }

        private async void OnPaletteSearchKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                List<PaletteCommandItem> list = PaletteResultsList.ItemsSource as List<PaletteCommandItem>;
                PaletteCommandItem pick = (PaletteResultsList.SelectedItem as PaletteCommandItem) ?? (list != null ? list.FirstOrDefault() : null);
                if (pick != null) await ExecutePaletteTagAsync(pick.Tag);
            }
        }

        private async void OnPaletteItemClick(object sender, ItemClickEventArgs e)
        {
            PaletteCommandItem item = e.ClickedItem as PaletteCommandItem;
            if (item != null) await ExecutePaletteTagAsync(item.Tag);
        }

        private void OpenOverlay(Grid overlay, Control firstFocus, UIElement animatedCard)
        {
            _overlayReturnFocus = FocusManager.GetFocusedElement() as Control;
            PaletteOverlay.Visibility = Visibility.Collapsed;
            RadialOverlay.Visibility = Visibility.Collapsed;
            overlay.Visibility = Visibility.Visible;
            if (animatedCard != null) CompositionEffects.AnimateEntrance(animatedCard, _settings.ReducedMotion, 12f, 150);
            if (firstFocus != null) firstFocus.Focus(FocusState.Programmatic);
        }

        private void CloseOverlays()
        {
            bool wasOpen = PaletteOverlay.Visibility == Visibility.Visible || RadialOverlay.Visibility == Visibility.Visible;
            PaletteOverlay.Visibility = Visibility.Collapsed;
            RadialOverlay.Visibility = Visibility.Collapsed;
            if (wasOpen && _overlayReturnFocus != null)
            {
                _overlayReturnFocus.Focus(FocusState.Programmatic);
                _overlayReturnFocus = null;
            }
        }

        private async void OnPaletteActionClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            await ExecutePaletteTagAsync(btn != null ? btn.Tag as string : "close");
        }

        private async Task ExecutePaletteTagAsync(string tag)
        {
            CloseOverlays();
            if (string.IsNullOrEmpty(tag) || tag == "close") return;

            if (tag.StartsWith("mode:", StringComparison.Ordinal))
            {
                SwitchMode(tag.Substring(5), true);
            }
            else if (tag.StartsWith("nav:", StringComparison.Ordinal))
            {
                SwitchMode("pro", false);
                NavigateToSection(tag.Substring(4), true);
            }
            else if (tag.StartsWith("file:", StringComparison.Ordinal))
            {
                await OpenFileInEditorAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, tag.Substring(5), true);
            }
            else if (tag == "cmd:neofetch")
            {
                SwitchMode("pro", false);
                NavigateToSection("terminal", true);
                await ExecuteTerminalLineAsync("neofetch");
            }
            else if (tag == "action:newchat")
            {
                SwitchMode("chat", false);
                OnNewConversationClick(null, null);
            }
            else if (tag == "action:zen")
            {
                _zenActive = !_zenActive;
                ApplyChatChromeLayout();
            }
            else if (tag == "action:save")
            {
                await SaveActiveTabAsync();
            }
            else if (tag == "action:format")
            {
                SwitchMode("pro", false);
                NavigateToSection("code", false);
                OnFormatCodeClick(null, null);
            }
            else if (tag == "action:export")
            {
                OnExportZipClick(null, null);
            }
            else if (tag == "action:diag")
            {
                SwitchMode("pro", false);
                NavigateToSection("console", true);
                await RunDiagnosticsAsync();
            }
        }

        private async void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
        {
            bool ctrl = (Window.Current.CoreWindow.GetKeyState(VirtualKey.Control) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
            bool shift = (Window.Current.CoreWindow.GetKeyState(VirtualKey.Shift) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
            bool alt = (Window.Current.CoreWindow.GetKeyState(VirtualKey.Menu) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

            bool lt = (Window.Current.CoreWindow.GetKeyState(VirtualKey.GamepadLeftTrigger) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
            bool rt = (Window.Current.CoreWindow.GetKeyState(VirtualKey.GamepadRightTrigger) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
            if (lt && rt && !_zenChordLatched)
            {
                _zenChordLatched = true;
                _zenActive = !_zenActive;
                ApplyChatChromeLayout();
                e.Handled = true;
                return;
            }

            if (e.Key == VirtualKey.GamepadB || e.Key == VirtualKey.Escape)
            {
                if (PaletteOverlay.Visibility == Visibility.Visible || RadialOverlay.Visibility == Visibility.Visible)
                {
                    CloseOverlays();
                    e.Handled = true;
                    return;
                }
                if (_composerPlusOpen)
                {
                    _composerPlusOpen = false;
                    ComposerPlusDrawer.Visibility = Visibility.Collapsed;
                    ComposerPlusBtn.Content = "+";
                    e.Handled = true;
                    return;
                }
                if (FindReplaceBar.Visibility == Visibility.Visible)
                {
                    FindReplaceBar.Visibility = Visibility.Collapsed;
                    e.Handled = true;
                    return;
                }
                if (_zenActive)
                {
                    _zenActive = false;
                    ApplyChatChromeLayout();
                    e.Handled = true;
                    return;
                }
            }

            bool inTextInput = FocusManager.GetFocusedElement() is TextBox ||
                               FocusManager.GetFocusedElement() is PasswordBox ||
                               FocusManager.GetFocusedElement() is RichEditBox;

            if ((e.Key == VirtualKey.GamepadY && !inTextInput) || (ctrl && e.Key == VirtualKey.K))
            {
                e.Handled = true;
                await OpenPaletteAsync();
                return;
            }
            if ((e.Key == VirtualKey.GamepadMenu && !inTextInput) || (alt && e.Key == VirtualKey.R))
            {
                OpenOverlay(RadialOverlay, RadialTopBtn, RadialCard);
                e.Handled = true;
                return;
            }
            if (ctrl && shift && e.Key == VirtualKey.Z)
            {
                _zenActive = !_zenActive;
                ApplyChatChromeLayout();
                e.Handled = true;
                return;
            }
            if ((ctrl && e.Key == VirtualKey.B) || (e.Key == VirtualKey.GamepadView && !inTextInput))
            {
                OnToggleSessionsClick(null, null);
                e.Handled = true;
                return;
            }
            if (ctrl && e.Key == VirtualKey.S)
            {
                e.Handled = true;
                await SaveActiveTabAsync();
                return;
            }
            if (e.Key == VirtualKey.GamepadLeftShoulder || e.Key == VirtualKey.GamepadRightShoulder)
            {
                if (_activeMode == "chat")
                {
                    SwitchMode("pro", true);
                }
                else
                {
                    int idx = Array.IndexOf(ProSectionOrder, _activeSection);
                    if (idx < 0) idx = 0;
                    int next = e.Key == VirtualKey.GamepadRightShoulder
                        ? (idx + 1) % ProSectionOrder.Length
                        : (idx - 1 + ProSectionOrder.Length) % ProSectionOrder.Length;
                    NavigateToSection(ProSectionOrder[next], true);
                }
                e.Handled = true;
            }
        }

        private void OnPageKeyUp(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.GamepadLeftTrigger || e.Key == VirtualKey.GamepadRightTrigger)
            {
                _zenChordLatched = false;
            }
        }

        private void OnActivityBadgeClick(object sender, RoutedEventArgs e)
        {
            SwitchMode("pro", false);
            NavigateToSection("console", true);
        }

        // ---- Telemetry & Projects ----

        private async Task RefreshTelemetryStripAsync()
        {
            int ckCount = await WorkspaceService.CountCheckpointsAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
            MeterCheckpointsLabel.Text = ckCount + " / 50";
            MeterCheckpointsBar.Value = Math.Min(50, ckCount);
            SheetCheckpointsText.Text = Loc("Checkpoints : ", "Checkpoints: ") + ckCount + " / 50";

            List<TaskViewModel> tasks = XenonCoreBridge.ListTasks();
            SheetTasksList.ItemsSource = tasks;
            UpdateAgentBeacon(tasks);
            int readyCount = tasks.Count(t => t.IsReady);
            int blockedCount = tasks.Count(t => t.IsBlocked);

            List<GeminiHistoryEntry> hist = await GeminiChatService.LoadHistoryAsync();
            long totalTok = hist.Sum(x => x.TotalTokenCount);
            MeterGeminiLabel.Text = totalTok + " tok · " + hist.Count + " req";
            MeterGeminiBar.Value = Math.Min(100000, totalTok);

            string rustLabel = _lastRustTotal > 0 ? (_lastRustPassed + "/" + _lastRustTotal) : _lastRustSummary;
            string netLabel = _lastNetworkOk ? Loc("En ligne", "Online") : Loc("Hors ligne", "Offline");
            SheetMetaText.Text = string.Format("Rust : {0} · DAG : {1} prêt/{2} blq · {3}", rustLabel, readyCount, blockedCount, netLabel);
            UpdateComposerSummary();
        }

        private void ApplyActiveWorkspaceHeader()
        {
            ActiveProjectHeader.Text = _settings.ActiveWorkspaceId + " / " + _settings.ActiveProjectName;
            _terminalCwd = "/workspaces/" + _settings.ActiveWorkspaceId + "/" + _settings.ActiveProjectName;
            TerminalCwdText.Text = _terminalCwd;
            UpdateComposerSummary();
        }

        private async Task RefreshWorkspaceListsAsync()
        {
            _suppressWorkspaceChanged = true;
            try
            {
                List<WorkspaceInfo> wsList = await WorkspaceService.ListWorkspacesAsync();
                WorkspaceCombo.ItemsSource = wsList.Select(w => w.Id).ToList();
                WorkspaceCombo.SelectedItem = _settings.ActiveWorkspaceId;
            }
            finally
            {
                _suppressWorkspaceChanged = false;
            }

            TemplateCombo.ItemsSource = XenonCoreBridge.ListTemplates();
            if (TemplateCombo.Items.Count > 0 && TemplateCombo.SelectedIndex < 0)
            {
                TemplateCombo.SelectedIndex = 0;
            }

            await RefreshProjectsListAsync();
            await RefreshFilesListAsync();
            await RefreshCheckpointsListAsync();
        }

        private async Task RefreshProjectsListAsync()
        {
            _suppressProjectChanged = true;
            try
            {
                List<ProjectInfo> projects = await WorkspaceService.ListProjectsAsync(_settings.ActiveWorkspaceId);
                ProjectListView.ItemsSource = projects;
                ProjectInfo active = projects.FirstOrDefault(p => string.Equals(p.Name, _settings.ActiveProjectName, StringComparison.OrdinalIgnoreCase));
                ProjectListView.SelectedItem = active ?? projects.FirstOrDefault();
            }
            finally
            {
                _suppressProjectChanged = false;
            }
        }

        private async Task RefreshFilesListAsync()
        {
            List<WorkspaceFileEntry> files = await WorkspaceService.ListProjectFilesAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
            FileExplorerList.ItemsSource = files;
            SheetFilesList.ItemsSource = files;
        }

        private async Task RefreshCheckpointsListAsync()
        {
            CheckpointListView.ItemsSource = await WorkspaceService.ListCheckpointsAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
        }

        private async void OnRefreshWorkspaceClick(object sender, RoutedEventArgs e)
        {
            await RefreshWorkspaceListsAsync();
            await RefreshTelemetryStripAsync();
        }

        private async void OnWorkspaceSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressWorkspaceChanged || WorkspaceCombo.SelectedItem == null) return;
            _settings.ActiveWorkspaceId = WorkspaceCombo.SelectedItem.ToString();
            await SettingsService.SaveAsync(_settings);
            await RefreshProjectsListAsync();
            ProjectInfo first = ProjectListView.SelectedItem as ProjectInfo;
            _settings.ActiveProjectName = first != null ? first.Name : string.Empty;
            ApplyActiveWorkspaceHeader();
            await RefreshFilesListAsync();
            await RefreshCheckpointsListAsync();
            await RefreshTelemetryStripAsync();
        }

        private async void OnCreateWorkspaceClick(object sender, RoutedEventArgs e)
        {
            string name = NewWorkspaceBox.Text;
            if (await WorkspaceService.CreateWorkspaceAsync(name))
            {
                NewWorkspaceBox.Text = string.Empty;
                _settings.ActiveWorkspaceId = WorkspaceService.SanitizeSegment(name);
                await RefreshWorkspaceListsAsync();
                ApplyActiveWorkspaceHeader();
                WorkspaceStatusText.Text = Loc("Workspace créé.", "Workspace created.");
            }
        }

        private async void OnProjectSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressProjectChanged) return;
            ProjectInfo proj = ProjectListView.SelectedItem as ProjectInfo;
            if (proj == null) return;
            _settings.ActiveProjectName = proj.Name;
            await SettingsService.SaveAsync(_settings);
            ApplyActiveWorkspaceHeader();
            await RefreshFilesListAsync();
            await RefreshCheckpointsListAsync();
            await RefreshTelemetryStripAsync();
        }

        private async void OnCreateProjectClick(object sender, RoutedEventArgs e)
        {
            string projName = NewProjectNameBox.Text;
            TemplateInfoView tpl = TemplateCombo.SelectedItem as TemplateInfoView;
            string tid = tpl != null ? tpl.Id : "rust-crate";
            if (await WorkspaceService.CreateProjectFromTemplateAsync(_settings.ActiveWorkspaceId, projName, tid))
            {
                _settings.ActiveProjectName = WorkspaceService.SanitizeSegment(projName);
                NewProjectNameBox.Text = string.Empty;
                await RefreshWorkspaceListsAsync();
                ApplyActiveWorkspaceHeader();
                await ActivityService.RecordAsync("workspace", "ok", "Projet créé", _settings.ActiveProjectName, "projects");
                await RefreshTelemetryStripAsync();
                WorkspaceStatusText.Text = Loc("Projet créé : ", "Project created: ") + _settings.ActiveProjectName;
            }
        }

        private async void OnDeleteProjectClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_settings.ActiveProjectName)) return;
            if (!await EnsurePermissionAsync(
                "delete_file",
                _settings.ActiveWorkspaceId + "/" + _settings.ActiveProjectName,
                "Supprimer définitivement le projet actif ?",
                "Permanently delete the active project?"))
            {
                return;
            }
            if (await WorkspaceService.DeleteProjectAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName))
            {
                await RefreshWorkspaceListsAsync();
                await RefreshTelemetryStripAsync();
                WorkspaceStatusText.Text = Loc("Projet supprimé.", "Project deleted.");
            }
        }

        private async void OnCreateFileClick(object sender, RoutedEventArgs e)
        {
            string rel = NewEntryPathBox.Text;
            if (string.IsNullOrWhiteSpace(rel)) return;
            if (!await EnsurePermissionAsync(
                "create_file",
                rel,
                "Créer un nouveau fichier dans le projet actif ?",
                "Create a new file in the active project?"))
            {
                return;
            }
            if (await WorkspaceService.WriteFileAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, rel, string.Empty, false))
            {
                NewEntryPathBox.Text = string.Empty;
                await RefreshFilesListAsync();
                WorkspaceStatusText.Text = Loc("Fichier créé : ", "File created: ") + rel;
            }
        }

        private async void OnCreateFolderClick(object sender, RoutedEventArgs e)
        {
            string rel = NewEntryPathBox.Text;
            if (string.IsNullOrWhiteSpace(rel)) return;
            if (!await EnsurePermissionAsync(
                "create_file",
                rel,
                "Créer un nouveau dossier dans le projet actif ?",
                "Create a new folder in the active project?"))
            {
                return;
            }
            if (await WorkspaceService.CreateFolderAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, rel))
            {
                NewEntryPathBox.Text = string.Empty;
                await RefreshFilesListAsync();
                WorkspaceStatusText.Text = Loc("Dossier créé : ", "Folder created: ") + rel;
            }
        }

        private async void OnOpenSelectedFileClick(object sender, RoutedEventArgs e)
        {
            WorkspaceFileEntry entry = FileExplorerList.SelectedItem as WorkspaceFileEntry;
            if (entry == null || entry.IsDirectory) return;
            await OpenFileInEditorAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, entry.RelativePath, true);
        }

        private async void OnFileExplorerDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            WorkspaceFileEntry entry = FileExplorerList.SelectedItem as WorkspaceFileEntry;
            if (entry == null || entry.IsDirectory) return;
            await OpenFileInEditorAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, entry.RelativePath, true);
        }

        private async void OnToggleFavoriteClick(object sender, RoutedEventArgs e)
        {
            WorkspaceFileEntry entry = FileExplorerList.SelectedItem as WorkspaceFileEntry;
            if (entry == null) return;
            bool fav = await WorkspaceService.ToggleFavoriteAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, entry.RelativePath);
            await RefreshFilesListAsync();
            WorkspaceStatusText.Text = fav ? "★ Favori ajouté" : "Favori retiré";
        }

        private async void OnRenameMoveEntryClick(object sender, RoutedEventArgs e)
        {
            WorkspaceFileEntry entry = FileExplorerList.SelectedItem as WorkspaceFileEntry;
            string dest = NewEntryPathBox.Text;
            if (entry == null || string.IsNullOrWhiteSpace(dest))
            {
                WorkspaceStatusText.Text = Loc("Sélectionnez un élément et indiquez le nouveau chemin.", "Select an item and type the new path.");
                return;
            }
            if (!await EnsurePermissionAsync(
                "modify_file",
                entry.RelativePath + " -> " + dest,
                "Renommer ou déplacer cet élément ?",
                "Rename or move this item?"))
            {
                return;
            }
            WorkspaceOpResult res = await WorkspaceService.MoveOrRenameEntryAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, entry.RelativePath, dest);
            WorkspaceStatusText.Text = res.Message;
            if (res.Ok)
            {
                NewEntryPathBox.Text = string.Empty;
                await RefreshFilesListAsync();
                await RefreshCheckpointsListAsync();
            }
        }

        private async void OnDeleteSelectedEntryClick(object sender, RoutedEventArgs e)
        {
            WorkspaceFileEntry entry = FileExplorerList.SelectedItem as WorkspaceFileEntry;
            if (entry == null) return;
            if (!await EnsurePermissionAsync(
                "delete_file",
                entry.RelativePath,
                "Supprimer cet élément ? (un checkpoint SHA-256 sera créé pour les fichiers)",
                "Delete this item? (a SHA-256 checkpoint will be created for files)"))
            {
                return;
            }
            if (await WorkspaceService.DeleteEntryAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, entry.RelativePath))
            {
                await RefreshFilesListAsync();
                await RefreshCheckpointsListAsync();
                await RefreshTelemetryStripAsync();
                WorkspaceStatusText.Text = Loc("Supprimé : ", "Deleted: ") + entry.RelativePath;
            }
        }

        private async void OnSearchProjectClick(object sender, RoutedEventArgs e)
        {
            List<string> hits = await WorkspaceService.SearchProjectAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, SearchQueryBox.Text);
            SearchResultText.Text = hits.Count == 0
                ? Loc("Aucun résultat.", "No matches.")
                : string.Join("\n", hits.Take(12));
        }

        private async void OnExportZipClick(object sender, RoutedEventArgs e)
        {
            BeginBusy("Export ZIP…");
            try
            {
                string msg = await PortabilityService.ExportProjectAsZipAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
                WorkspaceStatusText.Text = msg;
                await ActivityService.RecordAsync("backup", "ok", "Export ZIP", msg, "projects");
            }
            finally
            {
                EndBusy();
            }
        }

        private async void OnImportZipClick(object sender, RoutedEventArgs e)
        {
            BeginBusy("Import ZIP…");
            try
            {
                string msg = await PortabilityService.ImportLatestExportOrUsbZipAsync(_settings.ActiveWorkspaceId);
                WorkspaceStatusText.Text = msg;
                await RefreshWorkspaceListsAsync();
                await RefreshTelemetryStripAsync();
                await ActivityService.RecordAsync("backup", "info", "Import ZIP", msg, "projects");
            }
            finally
            {
                EndBusy();
            }
        }

        private async void OnDiffCheckpointClick(object sender, RoutedEventArgs e)
        {
            CheckpointInfo ck = CheckpointListView.SelectedItem as CheckpointInfo;
            if (ck == null) return;
            string oldText = await WorkspaceService.ReadCheckpointContentAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, ck.Id);
            if (oldText == null)
            {
                DiffCodeExtractor.RenderColorizedUnifiedDiff(DiffViewerRich, "- Erreur : intégrité SHA-256 invalide ou blob absent.");
                return;
            }
            string currentText = (await WorkspaceService.ReadFileAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, ck.RelativePath)) ?? string.Empty;
            DiffComputeResult diff = XenonCoreBridge.ComputeDiff(oldText, currentText, 3);
            if (diff.Ok)
            {
                string header = string.Format("@@ +{0} -{1} (={2}) @@\n", diff.Added, diff.Removed, diff.Unchanged);
                DiffCodeExtractor.RenderColorizedUnifiedDiff(DiffViewerRich, header + diff.Unified);
            }
        }

        private async void OnRestoreCheckpointClick(object sender, RoutedEventArgs e)
        {
            CheckpointInfo ck = CheckpointListView.SelectedItem as CheckpointInfo;
            if (ck == null) return;
            WorkspaceOpResult res = await WorkspaceService.RestoreCheckpointAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, ck.Id);
            WorkspaceStatusText.Text = res.Message;
            if (res.Ok)
            {
                await RefreshCheckpointsListAsync();
                await RefreshTelemetryStripAsync();
                await ActivityService.RecordAsync("backup", "ok", "Checkpoint restauré", res.Message, "projects");
                if (_activeTab != null && string.Equals(_activeTab.RelativePath, ck.RelativePath, StringComparison.OrdinalIgnoreCase))
                {
                    await OpenFileInEditorAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, ck.RelativePath, false);
                }
            }
        }

        // ---- Code Studio ----

        private async Task OpenFileInEditorAsync(string wsId, string projName, string relPath, bool switchView)
        {
            string content = await WorkspaceService.ReadFileAsync(wsId, projName, relPath);
            if (content == null) return;

            EditorTabState existing = _tabs.FirstOrDefault(t =>
                string.Equals(t.WorkspaceId, wsId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(t.ProjectName, projName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(t.RelativePath, relPath, StringComparison.OrdinalIgnoreCase));

            if (existing == null)
            {
                existing = new EditorTabState
                {
                    WorkspaceId = wsId,
                    ProjectName = projName,
                    RelativePath = relPath,
                    DisplayName = relPath.Contains('/') ? relPath.Substring(relPath.LastIndexOf('/') + 1) : relPath,
                    Language = XenonCoreBridge.DetectLanguage(relPath),
                    Content = content,
                    IsDirty = false
                };
                _tabs.Add(existing);
            }
            else
            {
                existing.Content = content;
                existing.IsDirty = false;
            }

            _activeTab = existing;
            _settings.ActiveFilePath = relPath;
            await WorkspaceService.RecordRecentFileAsync(wsId, projName, relPath);
            await SettingsService.SaveAsync(_settings);

            LoadActiveTabIntoEditor();
            RebuildEditorTabsStrip();
            UpdateComposerSummary();
            if (switchView)
            {
                SwitchMode("pro", false);
                NavigateToSection("code", true);
            }
        }

        private void LoadActiveTabIntoEditor()
        {
            _suppressEditorChanged = true;
            try
            {
                string text = _activeTab != null ? _activeTab.Content : string.Empty;
                CodeEditorBox.Document.SetText(TextSetOptions.None, text);
                UpdateLineNumbers(text);
                ApplySyntaxHighlighting();
                UpdateEditorStatus();
            }
            finally
            {
                _suppressEditorChanged = false;
            }
        }

        private void RebuildEditorTabsStrip()
        {
            EditorTabsPanel.Children.Clear();
            Brush volt = GetResourceBrush("RaVoltBrush");
            Brush subtle = GetResourceBrush("RaBorderSubtleBrush");
            Brush primary = GetResourceBrush("RaTextPrimaryBrush");
            Brush secondary = GetResourceBrush("RaTextSecondaryBrush");

            for (int i = 0; i < _tabs.Count; i++)
            {
                EditorTabState tab = _tabs[i];
                bool isActive = tab == _activeTab;
                StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0 };
                Button selectBtn = new Button
                {
                    Content = (tab.IsDirty ? "● " : string.Empty) + tab.DisplayName,
                    Style = (Style)Application.Current.Resources["RaTabButtonStyle"],
                    BorderBrush = isActive ? volt : subtle,
                    Foreground = isActive ? primary : secondary,
                    Tag = tab
                };
                selectBtn.Click += (s, args) =>
                {
                    _activeTab = (EditorTabState)((Button)s).Tag;
                    LoadActiveTabIntoEditor();
                    RebuildEditorTabsStrip();
                    UpdateComposerSummary();
                };

                Button closeBtn = new Button
                {
                    Content = "×",
                    Style = (Style)Application.Current.Resources["RaTabButtonStyle"],
                    Padding = new Thickness(8, 7, 8, 7),
                    MinWidth = 34,
                    BorderBrush = isActive ? volt : subtle,
                    Foreground = secondary,
                    Tag = tab
                };
                closeBtn.Click += async (s, args) => await CloseTabAsync((EditorTabState)((Button)s).Tag);

                row.Children.Add(selectBtn);
                row.Children.Add(closeBtn);
                EditorTabsPanel.Children.Add(row);
            }
        }

        private async Task CloseTabAsync(EditorTabState tab)
        {
            if (tab == null) return;
            if (tab.IsDirty)
            {
                ContentDialog dlg = new ContentDialog
                {
                    Title = Loc("Modifications non enregistrées", "Unsaved changes"),
                    Content = tab.RelativePath,
                    PrimaryButtonText = Loc("Enregistrer", "Save"),
                    SecondaryButtonText = Loc("Fermer sans sauver", "Discard"),
                    CloseButtonText = Loc("Annuler", "Cancel")
                };
                ContentDialogResult res = await dlg.ShowAsync();
                if (res == ContentDialogResult.None) return;
                if (res == ContentDialogResult.Primary)
                {
                    _activeTab = tab;
                    await SaveActiveTabAsync();
                }
            }
            _tabs.Remove(tab);
            _activeTab = _tabs.LastOrDefault();
            LoadActiveTabIntoEditor();
            RebuildEditorTabsStrip();
            UpdateComposerSummary();
        }

        private void OnCodeEditorTextChanged(object sender, RoutedEventArgs e)
        {
            if (_suppressEditorChanged || _activeTab == null) return;
            string current;
            CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out current);
            _activeTab.Content = current;
            _activeTab.IsDirty = true;
            UpdateLineNumbers(current);
            UpdateEditorStatus();
            RebuildEditorTabsStrip();
        }

        private void UpdateLineNumbers(string text)
        {
            int count = 1;
            if (!string.IsNullOrEmpty(text))
            {
                for (int i = 0; i < text.Length; i++)
                {
                    if (text[i] == '\n') count++;
                }
            }
            StringBuilder sb = new StringBuilder();
            for (int i = 1; i <= Math.Min(count, 2000); i++)
            {
                if (i > 1) sb.Append('\n');
                sb.Append(i);
            }
            LineNumbersBlock.Text = sb.ToString();
        }

        private void UpdateEditorStatus()
        {
            if (_activeTab == null)
            {
                EditorStatusText.Text = Loc("Aucun fichier ouvert", "No file open");
                return;
            }
            EditorStatusText.Text = string.Format(
                "{0} | {1} | {2} | UTF-8",
                _activeTab.RelativePath,
                _activeTab.Language,
                _activeTab.IsDirty ? Loc("Modifié", "Modified") : Loc("Enregistré", "Saved"));
        }

        private void ApplySyntaxHighlighting()
        {
            if (_activeTab == null) return;
            string text;
            CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out text);
            if (string.IsNullOrEmpty(text) || text.Length > 40000) return;

            ITextRange all = CodeEditorBox.Document.GetRange(0, text.Length);
            all.CharacterFormat.ForegroundColor = GetResourceColor("RaTextPrimaryBrush", Colors.White);

            List<SyntaxTokenInfo> tokens = XenonCoreBridge.TokenizeSource(_activeTab.Language, text);
            for (int i = 0; i < tokens.Count; i++)
            {
                SyntaxTokenInfo t = tokens[i];
                if (t.Utf16Len <= 0 || t.Utf16Start < 0 || t.Utf16Start + t.Utf16Len > text.Length) continue;
                ITextRange range = CodeEditorBox.Document.GetRange(t.Utf16Start, t.Utf16Start + t.Utf16Len);
                range.CharacterFormat.ForegroundColor = ResolveTokenColor(t.Kind);
            }
        }

        private Color ResolveTokenColor(string kind)
        {
            switch (kind)
            {
                case "keyword": return GetResourceColor("RaSyntaxKeywordBrush", Color.FromArgb(255, 181, 255, 0));
                case "type": return GetResourceColor("RaSyntaxTypeBrush", Color.FromArgb(255, 142, 197, 255));
                case "string_literal": return GetResourceColor("RaSyntaxStringBrush", Color.FromArgb(255, 232, 226, 184));
                case "comment": return GetResourceColor("RaSyntaxCommentBrush", Color.FromArgb(255, 109, 115, 145));
                case "number": return GetResourceColor("RaSyntaxNumberBrush", Colors.White);
                case "punctuation": return GetResourceColor("RaSyntaxPunctBrush", Color.FromArgb(255, 168, 174, 196));
                default: return GetResourceColor("RaTextPrimaryBrush", Color.FromArgb(255, 242, 244, 248));
            }
        }

        private async void OnSaveFileClick(object sender, RoutedEventArgs e)
        {
            await SaveActiveTabAsync();
        }

        private async Task SaveActiveTabAsync()
        {
            if (_activeTab == null) return;
            if (string.Equals(_settings.PermissionPosture, "readonly", StringComparison.OrdinalIgnoreCase))
            {
                bool allowed = await EnsurePermissionAsync(
                    "modify_file",
                    _activeTab.RelativePath,
                    "Enregistrer les modifications dans le fichier actif ?",
                    "Save changes to the active file?");
                if (!allowed) return;
            }
            string text;
            CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out text);
            _activeTab.Content = text;
            bool ok = await WorkspaceService.WriteFileAsync(
                _activeTab.WorkspaceId,
                _activeTab.ProjectName,
                _activeTab.RelativePath,
                text,
                true);
            if (ok)
            {
                _activeTab.IsDirty = false;
                await WorkspaceService.ClearRecoveryDraftAsync(_activeTab.WorkspaceId, _activeTab.ProjectName, _activeTab.RelativePath);
                UpdateEditorStatus();
                RebuildEditorTabsStrip();
                await RefreshCheckpointsListAsync();
                await RefreshTelemetryStripAsync();
                SetHorizonState("ok", Loc("Enregistré (checkpoint SHA-256)", "Saved (SHA-256 checkpoint)"));
            }
        }

        private void OnUndoClick(object sender, RoutedEventArgs e)
        {
            if (CodeEditorBox.Document.CanUndo()) CodeEditorBox.Document.Undo();
        }

        private void OnRedoClick(object sender, RoutedEventArgs e)
        {
            if (CodeEditorBox.Document.CanRedo()) CodeEditorBox.Document.Redo();
        }

        private void OnHighlightNowClick(object sender, RoutedEventArgs e)
        {
            ApplySyntaxHighlighting();
        }

        private void OnToggleFindBarClick(object sender, RoutedEventArgs e)
        {
            bool show = FindReplaceBar.Visibility != Visibility.Visible;
            FindReplaceBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) FindBox.Focus(FocusState.Programmatic);
        }

        private void OnFindNextClick(object sender, RoutedEventArgs e)
        {
            string q = FindBox.Text;
            if (string.IsNullOrEmpty(q)) return;
            string text;
            CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out text);
            int start = Math.Min(CodeEditorBox.Document.Selection.EndPosition, text.Length);
            int idx = text.IndexOf(q, start, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) idx = text.IndexOf(q, 0, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                CodeEditorBox.Document.Selection.SetRange(idx, idx + q.Length);
                CodeEditorBox.Document.Selection.ScrollIntoView(PointOptions.Start);
            }
        }

        private void OnReplaceAllClick(object sender, RoutedEventArgs e)
        {
            string q = FindBox.Text;
            string r = ReplaceBox.Text ?? string.Empty;
            if (string.IsNullOrEmpty(q) || _activeTab == null) return;
            string text;
            CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out text);
            string updated = text.Replace(q, r);
            CodeEditorBox.Document.SetText(TextSetOptions.None, updated);
            _activeTab.Content = updated;
            _activeTab.IsDirty = true;
            ApplySyntaxHighlighting();
            UpdateLineNumbers(updated);
        }

        private void OnFormatCodeClick(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null) return;
            string text;
            CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out text);
            FormatCodeResult res = XenonCoreBridge.FormatCode(_activeTab.Language, text, 4, false);
            if (res.Ok && res.Changed)
            {
                CodeEditorBox.Document.SetText(TextSetOptions.None, res.Formatted);
                _activeTab.Content = res.Formatted;
                _activeTab.IsDirty = true;
                ApplySyntaxHighlighting();
                UpdateLineNumbers(res.Formatted);
                EditorStatusText.Text = string.Format(Loc("Formaté ({0} ligne(s) modifiée(s)).", "Formatted ({0} line(s) changed)."), res.LinesModified);
            }
            else
            {
                EditorStatusText.Text = Loc("Code déjà proprement formaté.", "Code already cleanly formatted.");
            }
        }

        private void OnToggleSymbolsClick(object sender, RoutedEventArgs e)
        {
            _symbolsVisible = !_symbolsVisible;
            SymbolsPane.Visibility = _symbolsVisible ? Visibility.Visible : Visibility.Collapsed;
            SymbolsPaneCol.Width = _symbolsVisible ? new GridLength(250) : new GridLength(0);
            if (_symbolsVisible && _activeTab != null)
            {
                string text;
                CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out text);
                SymbolsListView.ItemsSource = XenonCoreBridge.ExtractSymbols(_activeTab.Language, text);
            }
        }

        private void OnSymbolItemClick(object sender, ItemClickEventArgs e)
        {
            SymbolInfoView sym = e.ClickedItem as SymbolInfoView;
            if (sym == null) return;
            CodeEditorBox.Document.Selection.SetRange(sym.Utf16Start, sym.Utf16Start + sym.Name.Length);
            CodeEditorBox.Document.Selection.ScrollIntoView(PointOptions.Start);
        }

        private void OnMatchBracketClick(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null) return;
            string text;
            CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out text);
            int cursor = CodeEditorBox.Document.Selection.StartPosition;
            BracketMatchView m = XenonCoreBridge.MatchBracket(_activeTab.Language, text, cursor, false);
            if (m.Matched)
            {
                int target = Math.Abs(cursor - m.OpenUtf16) <= 1 ? m.CloseUtf16 : m.OpenUtf16;
                CodeEditorBox.Document.Selection.SetRange(target, target + 1);
                CodeEditorBox.Document.Selection.ScrollIntoView(PointOptions.Start);
                EditorStatusText.Text = string.Format("Parenthèse '{0}' : L{1} ↔ L{2}", m.Bracket, m.OpenLine, m.CloseLine);
            }
            else
            {
                EditorStatusText.Text = m.Unbalanced
                    ? Loc("Parenthèse non équilibrée !", "Unbalanced bracket!")
                    : Loc("Placez le curseur sur (, [, ou {.", "Place cursor on (, [, or {.");
            }
        }

        private async void OnRestoreRecoveryClick(object sender, RoutedEventArgs e)
        {
            if (_pendingRecovery == null) return;
            await OpenFileInEditorAsync(_pendingRecovery.WorkspaceId, _pendingRecovery.ProjectName, _pendingRecovery.RelativePath, true);
            CodeEditorBox.Document.SetText(TextSetOptions.None, _pendingRecovery.Content);
            if (_activeTab != null)
            {
                _activeTab.Content = _pendingRecovery.Content;
                _activeTab.IsDirty = true;
            }
            RecoveryBanner.Visibility = Visibility.Collapsed;
            _pendingRecovery = null;
        }

        private async void OnDismissRecoveryClick(object sender, RoutedEventArgs e)
        {
            await WorkspaceService.ClearAllRecoveryDraftsAsync();
            RecoveryBanner.Visibility = Visibility.Collapsed;
            _pendingRecovery = null;
        }

        // ---- Agents & Panoramic DAG Canvas ----

        private async Task RefreshAgentsViewAsync()
        {
            List<AgentProfileView> agents = XenonCoreBridge.ListAgents();
            AgentsListView.ItemsSource = agents;

            _suppressComposerAgentChanged = true;
            try
            {
                ComposerAgentCombo.ItemsSource = agents;
                AgentProfileView match = agents.FirstOrDefault(a => string.Equals(a.Id, _settings.SelectedAgentId, StringComparison.OrdinalIgnoreCase));
                ComposerAgentCombo.SelectedItem = match ?? agents.FirstOrDefault();
            }
            finally
            {
                _suppressComposerAgentChanged = false;
            }
            UpdateComposerSummary();

            List<TaskViewModel> tasks = XenonCoreBridge.ListTasks();
            TasksListView.ItemsSource = tasks;
            RebuildTaskGraphCanvas(tasks);
            UpdateAgentBeacon(tasks);

            CoreCallResult graph = XenonCoreBridge.GetTaskGraph();
            TaskGraphText.Text = graph.Ok ? graph.RawJson : string.Empty;

            CommsListView.ItemsSource = XenonCoreBridge.GetCommsSummary(null, 25);
            await PersistOrchestrationAsync();
            await RefreshTelemetryStripAsync();
        }

        private void RebuildTaskGraphCanvas(List<TaskViewModel> tasks)
        {
            TaskGraphCanvas.Children.Clear();
            if (tasks == null || tasks.Count == 0)
            {
                TaskGraphMetaText.Text = Loc("0 nœud — créez une tâche pour voir le graphe", "0 nodes — create a task to render the DAG");
                TextBlock empty = new TextBlock
                {
                    Text = Loc("Aucune tâche dans le graphe. Utilisez « Ajouter » ci-dessous.", "No tasks in the graph yet. Use 'Add' below."),
                    FontFamily = (FontFamily)Application.Current.Resources["RaMonoFont"],
                    FontSize = 12,
                    Foreground = GetResourceBrush("RaTextMutedBrush")
                };
                Canvas.SetLeft(empty, 20);
                Canvas.SetTop(empty, 72);
                TaskGraphCanvas.Children.Add(empty);
                TaskGraphCanvas.Width = 600;
                TaskGraphCanvas.Height = 180;
                return;
            }

            Dictionary<string, TaskViewModel> byId = new Dictionary<string, TaskViewModel>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tasks.Count; i++) byId[tasks[i].Id] = tasks[i];

            Dictionary<string, int> layerMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tasks.Count; i++)
            {
                ComputeTaskLayer(tasks[i].Id, byId, layerMap, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            }

            const double nodeW = 196;
            const double nodeH = 60;
            const double colStep = 240;
            const double rowStep = 76;

            Dictionary<int, int> rowCounts = new Dictionary<int, int>();
            Dictionary<string, Windows.Foundation.Point> nodePositions = new Dictionary<string, Windows.Foundation.Point>(StringComparer.OrdinalIgnoreCase);
            int maxLayer = 0;
            int maxRow = 0;

            for (int i = 0; i < tasks.Count; i++)
            {
                TaskViewModel t = tasks[i];
                int layer = layerMap.ContainsKey(t.Id) ? layerMap[t.Id] : 0;
                int row = rowCounts.ContainsKey(layer) ? rowCounts[layer] : 0;
                rowCounts[layer] = row + 1;
                if (layer > maxLayer) maxLayer = layer;
                if (row > maxRow) maxRow = row;
                nodePositions[t.Id] = new Windows.Foundation.Point(20 + layer * colStep, 16 + row * rowStep);
            }

            TaskGraphCanvas.Width = Math.Max(700, 60 + (maxLayer + 1) * colStep);
            TaskGraphCanvas.Height = Math.Max(184, 36 + (maxRow + 1) * rowStep);

            Brush volt = GetResourceBrush("RaVoltBrush");
            Brush green = GetResourceBrush("RaSuccessBrush");
            Brush amber = GetResourceBrush("RaWarningBrush");
            Brush red = GetResourceBrush("RaDangerBrush");
            Brush indigo = GetResourceBrush("RaMutedIndigoBrush");
            Brush panelBg = GetResourceBrush("RaAnodizedSurfaceBrush");
            Brush rimBrush = GetResourceBrush("RaBorderStrongBrush");
            Brush textPrimary = GetResourceBrush("RaTextPrimaryBrush");
            Brush textSecondary = GetResourceBrush("RaTextSecondaryBrush");

            for (int i = 0; i < tasks.Count; i++)
            {
                TaskViewModel dst = tasks[i];
                Windows.Foundation.Point dstPos;
                if (!nodePositions.TryGetValue(dst.Id, out dstPos)) continue;
                for (int d = 0; d < dst.DependsOn.Count; d++)
                {
                    string depId = dst.DependsOn[d];
                    TaskViewModel src;
                    Windows.Foundation.Point srcPos;
                    if (!byId.TryGetValue(depId, out src) || !nodePositions.TryGetValue(depId, out srcPos)) continue;

                    double x1 = srcPos.X + nodeW;
                    double y1 = srcPos.Y + nodeH / 2;
                    double x2 = dstPos.X;
                    double y2 = dstPos.Y + nodeH / 2;
                    double midX = (x1 + x2) / 2;

                    Brush wireColor = indigo;
                    if (string.Equals(src.Status, "completed", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(dst.Status, "running", StringComparison.OrdinalIgnoreCase))
                    {
                        wireColor = volt;
                    }
                    else if (dst.IsBlocked)
                    {
                        wireColor = amber;
                    }

                    Polyline wire = new Polyline { Stroke = wireColor, StrokeThickness = 2, Opacity = 0.9 };
                    wire.Points.Add(new Windows.Foundation.Point(x1, y1));
                    wire.Points.Add(new Windows.Foundation.Point(midX, y1));
                    wire.Points.Add(new Windows.Foundation.Point(midX, y2));
                    wire.Points.Add(new Windows.Foundation.Point(x2, y2));
                    TaskGraphCanvas.Children.Add(wire);

                    Ellipse outPort = new Ellipse { Width = 7, Height = 7, Fill = wireColor };
                    Canvas.SetLeft(outPort, x1 - 3.5);
                    Canvas.SetTop(outPort, y1 - 3.5);
                    TaskGraphCanvas.Children.Add(outPort);

                    Ellipse inPort = new Ellipse { Width = 7, Height = 7, Fill = wireColor };
                    Canvas.SetLeft(inPort, x2 - 3.5);
                    Canvas.SetTop(inPort, y2 - 3.5);
                    TaskGraphCanvas.Children.Add(inPort);
                }
            }

            for (int i = 0; i < tasks.Count; i++)
            {
                TaskViewModel t = tasks[i];
                Windows.Foundation.Point pos = nodePositions[t.Id];

                Brush led = indigo;
                if (string.Equals(t.Status, "completed", StringComparison.OrdinalIgnoreCase)) led = green;
                else if (string.Equals(t.Status, "running", StringComparison.OrdinalIgnoreCase)) led = volt;
                else if (string.Equals(t.Status, "failed", StringComparison.OrdinalIgnoreCase)) led = red;
                else if (t.IsBlocked) led = amber;

                StackPanel content = new StackPanel { Spacing = 3 };
                StackPanel topRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                topRow.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = led, VerticalAlignment = VerticalAlignment.Center });
                topRow.Children.Add(new TextBlock
                {
                    Text = t.Id + " · " + t.AssignedAgent,
                    FontFamily = (FontFamily)Application.Current.Resources["RaMonoFont"],
                    FontSize = 11,
                    Foreground = textSecondary
                });
                content.Children.Add(topRow);
                content.Children.Add(new TextBlock
                {
                    Text = t.Title.Length > 22 ? t.Title.Substring(0, 21) + "…" : t.Title,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = textPrimary
                });

                Button nodeBtn = new Button
                {
                    Width = nodeW,
                    Height = nodeH,
                    Padding = new Thickness(10, 6, 10, 6),
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = panelBg,
                    BorderBrush = t.IsBlocked ? amber : (string.Equals(t.Status, "running", StringComparison.OrdinalIgnoreCase) ? volt : rimBrush),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Content = content,
                    Tag = t
                };
                nodeBtn.Click += (s, args) =>
                {
                    TaskViewModel clicked = ((Button)s).Tag as TaskViewModel;
                    if (clicked != null) TasksListView.SelectedItem = clicked;
                };
                Canvas.SetLeft(nodeBtn, pos.X);
                Canvas.SetTop(nodeBtn, pos.Y);
                TaskGraphCanvas.Children.Add(nodeBtn);
            }

            TaskGraphMetaText.Text = string.Format(
                "{0} nœud(s) · {1} prêt · {2} bloqué",
                tasks.Count,
                tasks.Count(x => x.IsReady),
                tasks.Count(x => x.IsBlocked));
        }

        private int ComputeTaskLayer(
            string id,
            Dictionary<string, TaskViewModel> byId,
            Dictionary<string, int> memo,
            HashSet<string> visiting)
        {
            int cached;
            if (memo.TryGetValue(id, out cached)) return cached;
            if (!visiting.Add(id)) return 0;

            TaskViewModel t;
            int maxDep = -1;
            if (byId.TryGetValue(id, out t) && t.DependsOn != null)
            {
                for (int i = 0; i < t.DependsOn.Count; i++)
                {
                    int depLayer = ComputeTaskLayer(t.DependsOn[i], byId, memo, visiting);
                    if (depLayer > maxDep) maxDep = depLayer;
                }
            }
            visiting.Remove(id);
            int layer = maxDep + 1;
            memo[id] = layer;
            return layer;
        }

        private async void OnCreateCustomAgentClick(object sender, RoutedEventArgs e)
        {
            CoreCallResult res = XenonCoreBridge.CreateCustomAgent(
                CustomAgentIdBox.Text,
                CustomAgentNameBox.Text,
                CustomAgentIdBox.Text,
                CustomAgentRoleBox.Text,
                CustomAgentPromptBox.Text);
            AgentsStatusText.Text = res.Ok ? Loc("Agent personnalisé créé.", "Custom agent created.") : (res.Error ?? res.RawJson);
            if (res.Ok)
            {
                CustomAgentIdBox.Text = string.Empty;
                CustomAgentNameBox.Text = string.Empty;
                CustomAgentRoleBox.Text = string.Empty;
                CustomAgentPromptBox.Text = string.Empty;
                await RefreshAgentsViewAsync();
            }
        }

        private async void OnDeleteCustomAgentClick(object sender, RoutedEventArgs e)
        {
            AgentProfileView a = AgentsListView.SelectedItem as AgentProfileView;
            if (a == null || !a.Custom) return;
            CoreCallResult res = XenonCoreBridge.DeleteCustomAgent(a.Id);
            AgentsStatusText.Text = res.Ok ? Loc("Agent supprimé.", "Agent deleted.") : (res.Error ?? res.RawJson);
            await RefreshAgentsViewAsync();
        }

        private async void OnCreateTaskClick(object sender, RoutedEventArgs e)
        {
            string depsRaw = NewTaskDepsBox.Text ?? string.Empty;
            List<string> deps = depsRaw.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(d => d.Trim())
                .Where(d => d.Length > 0)
                .ToList();
            CoreCallResult res = XenonCoreBridge.CreateTask(NewTaskTitleBox.Text, string.Empty, NewTaskAgentBox.Text, deps, 2);
            AgentsStatusText.Text = res.Ok ? Loc("Tâche ajoutée au DAG.", "Task added to DAG.") : (res.Error ?? res.RawJson);
            if (res.Ok)
            {
                NewTaskTitleBox.Text = string.Empty;
                NewTaskDepsBox.Text = string.Empty;
                await RefreshAgentsViewAsync();
            }
        }

        private async Task TransitionSelectedTaskAsync(string status)
        {
            TaskViewModel t = TasksListView.SelectedItem as TaskViewModel;
            if (t == null) return;
            CoreCallResult res = XenonCoreBridge.TransitionTask(t.Id, status);
            AgentsStatusText.Text = res.Ok ? t.Id + " → " + status : (res.Error ?? res.RawJson);
            await RefreshAgentsViewAsync();
        }

        private async void OnTaskStartClick(object sender, RoutedEventArgs e) { await TransitionSelectedTaskAsync("running"); }
        private async void OnTaskCompleteClick(object sender, RoutedEventArgs e) { await TransitionSelectedTaskAsync("completed"); }
        private async void OnTaskFailClick(object sender, RoutedEventArgs e) { await TransitionSelectedTaskAsync("failed"); }
        private async void OnTaskCancelClick(object sender, RoutedEventArgs e) { await TransitionSelectedTaskAsync("cancelled"); }

        private string SelectedPermKind()
        {
            ComboBoxItem item = PermKindCombo.SelectedItem as ComboBoxItem;
            return item != null ? item.Content.ToString() : "read_file";
        }

        private async void OnPermitSessionClick(object sender, RoutedEventArgs e)
        {
            CoreCallResult res = XenonCoreBridge.DecidePermission(SelectedPermKind(), "allow_session");
            PermissionAuditText.Text = res.RawJson;
            await PersistOrchestrationAsync();
        }

        private async void OnDenyPermissionClick(object sender, RoutedEventArgs e)
        {
            CoreCallResult res = XenonCoreBridge.DecidePermission(SelectedPermKind(), "deny");
            PermissionAuditText.Text = res.RawJson;
            await PersistOrchestrationAsync();
        }

        private void OnRefreshAuditClick(object sender, RoutedEventArgs e)
        {
            PermissionAuditText.Text = XenonCoreBridge.GetPermissionAudit(20).RawJson;
        }

        private async void OnValidatePluginClick(object sender, RoutedEventArgs e)
        {
            CoreCallResult res = XenonCoreBridge.ValidatePluginManifest(PluginManifestBox.Text);
            PluginValidationOutput.Text = res.RawJson;
            await PersistOrchestrationAsync();
        }

        // ---- Terminal ----

        private async void OnQuickTerminalCmdClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            if (btn != null && btn.Tag is string)
            {
                await ExecuteTerminalLineAsync((string)btn.Tag);
            }
        }

        private async void OnTerminalRunClick(object sender, RoutedEventArgs e)
        {
            string line = TerminalInputBox.Text;
            TerminalInputBox.Text = string.Empty;
            await ExecuteTerminalLineAsync(line);
        }

        private async void OnTerminalInputKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                string line = TerminalInputBox.Text;
                TerminalInputBox.Text = string.Empty;
                await ExecuteTerminalLineAsync(line);
            }
            else if (e.Key == VirtualKey.Up && _terminalHistory.Count > 0)
            {
                e.Handled = true;
                if (_terminalHistoryIdx < _terminalHistory.Count - 1) _terminalHistoryIdx++;
                TerminalInputBox.Text = _terminalHistory[_terminalHistory.Count - 1 - _terminalHistoryIdx];
            }
            else if (e.Key == VirtualKey.Down && _terminalHistory.Count > 0)
            {
                e.Handled = true;
                if (_terminalHistoryIdx > 0)
                {
                    _terminalHistoryIdx--;
                    TerminalInputBox.Text = _terminalHistory[_terminalHistory.Count - 1 - _terminalHistoryIdx];
                }
                else
                {
                    _terminalHistoryIdx = -1;
                    TerminalInputBox.Text = string.Empty;
                }
            }
        }

        private async void OnTerminalInputChanged(object sender, TextChangedEventArgs e)
        {
            string prefix = TerminalInputBox.Text ?? string.Empty;
            if (prefix.Length == 0)
            {
                TerminalSuggestionsPanel.Children.Clear();
                return;
            }
            List<TaskViewModel> tasks = XenonCoreBridge.ListTasks();
            string stateJson = await WorkspaceService.BuildTerminalStateJsonAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, _terminalCwd, tasks);
            List<TerminalSuggestionView> suggestions = XenonCoreBridge.SuggestTerminalCommands(prefix, stateJson, 8);
            TerminalSuggestionsPanel.Children.Clear();
            for (int i = 0; i < suggestions.Count; i++)
            {
                TerminalSuggestionView sg = suggestions[i];
                Button chip = new Button
                {
                    Content = sg.Display,
                    Style = (Style)Application.Current.Resources["RaSubtleChipButtonStyle"],
                    Tag = sg.Text
                };
                chip.Click += (s, args) =>
                {
                    TerminalInputBox.Text = (string)((Button)s).Tag;
                    TerminalInputBox.SelectionStart = TerminalInputBox.Text.Length;
                };
                TerminalSuggestionsPanel.Children.Add(chip);
            }
        }

        private async Task ExecuteTerminalLineAsync(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            _terminalHistory.Add(line.Trim());
            _terminalHistoryIdx = -1;

            List<TaskViewModel> tasks = XenonCoreBridge.ListTasks();
            string stateJson = await WorkspaceService.BuildTerminalStateJsonAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, _terminalCwd, tasks);
            TerminalExecResult res = XenonCoreBridge.ExecuteTerminalWithState(line, stateJson);

            if (res.Action == "clear")
            {
                TerminalOutputRich.Blocks.Clear();
                _terminalPlainText.Clear();
                return;
            }

            AppendTerminalPlainLine("ra:" + _terminalCwd + "$ " + line, "volt");

            if (res.Action == "mkdir" && !string.IsNullOrEmpty(res.TargetPath))
            {
                if (await EnsurePermissionAsync(
                    "create_file",
                    res.TargetPath,
                    "Créer le dossier via le terminal ?",
                    "Create folder via terminal?"))
                {
                    await WorkspaceService.CreateFolderAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, res.TargetPath);
                    await RefreshFilesListAsync();
                }
                else
                {
                    AppendTerminalPlainLine(Loc("[Permission refusée] mkdir bloqué.", "[Permission denied] mkdir blocked."), "warning");
                    TerminalScroll.UpdateLayout();
                    TerminalScroll.ChangeView(null, TerminalScroll.ScrollableHeight, null);
                    return;
                }
            }
            else if (res.Action == "touch" && !string.IsNullOrEmpty(res.TargetPath))
            {
                if (await EnsurePermissionAsync(
                    "create_file",
                    res.TargetPath,
                    "Créer le fichier via le terminal ?",
                    "Create file via terminal?"))
                {
                    await WorkspaceService.WriteFileAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, res.TargetPath, string.Empty, false);
                    await RefreshFilesListAsync();
                }
                else
                {
                    AppendTerminalPlainLine(Loc("[Permission refusée] touch bloqué.", "[Permission denied] touch blocked."), "warning");
                    TerminalScroll.UpdateLayout();
                    TerminalScroll.ChangeView(null, TerminalScroll.ScrollableHeight, null);
                    return;
                }
            }
            else if (res.Action == "cd" && !string.IsNullOrEmpty(res.TargetPath))
            {
                _terminalCwd = res.TargetPath;
                TerminalCwdText.Text = _terminalCwd;
            }

            if (res.StyledLines != null && res.StyledLines.Count > 0)
            {
                for (int i = 0; i < res.StyledLines.Count; i++)
                {
                    AppendTerminalStyledRow(res.StyledLines[i]);
                }
            }
            else if (!string.IsNullOrEmpty(res.Output))
            {
                AppendTerminalPlainLine(res.Output, res.Ok ? "primary" : "danger");
            }

            TerminalScroll.UpdateLayout();
            TerminalScroll.ChangeView(null, TerminalScroll.ScrollableHeight, null);
        }

        private void AppendTerminalPlainLine(string text, string tone)
        {
            Paragraph p = new Paragraph();
            p.Inlines.Add(new Run { Text = text, Foreground = ResolveTerminalToneBrush(tone) });
            TerminalOutputRich.Blocks.Add(p);
            _terminalPlainText.AppendLine(text);
        }

        private void AppendTerminalStyledRow(List<StyledTerminalSpan> row)
        {
            Paragraph p = new Paragraph();
            StringBuilder lineBuf = new StringBuilder();
            for (int i = 0; i < row.Count; i++)
            {
                StyledTerminalSpan sp = row[i];
                p.Inlines.Add(new Run { Text = sp.Text, Foreground = ResolveTerminalToneBrush(sp.Tone) });
                lineBuf.Append(sp.Text);
            }
            TerminalOutputRich.Blocks.Add(p);
            _terminalPlainText.AppendLine(lineBuf.ToString());
        }

        private Brush ResolveTerminalToneBrush(string tone)
        {
            switch (tone)
            {
                case "volt":
                case "accent":
                case "blue": return GetResourceBrush("RaVoltBrush");
                case "indigo": return GetResourceBrush("RaIndigoTextBrush");
                case "muted": return GetResourceBrush("RaTextMutedBrush");
                case "secondary": return GetResourceBrush("RaTextSecondaryBrush");
                case "danger": return GetResourceBrush("RaDangerBrush");
                case "warning": return GetResourceBrush("RaWarningBrush");
                case "success": return GetResourceBrush("RaSuccessBrush");
                default: return GetResourceBrush("RaTextPrimaryBrush");
            }
        }

        private void OnClearTerminalClick(object sender, RoutedEventArgs e)
        {
            TerminalOutputRich.Blocks.Clear();
            _terminalPlainText.Clear();
        }

        private void OnCopyTerminalOutputClick(object sender, RoutedEventArgs e)
        {
            DataPackage pkg = new DataPackage();
            pkg.SetText(_terminalPlainText.ToString());
            Clipboard.SetContent(pkg);
            SetHorizonState("ok", Loc("Sortie copiée", "Output copied"));
        }

        private void OnTerminalScrollUpClick(object sender, RoutedEventArgs e)
        {
            TerminalScroll.ChangeView(null, Math.Max(0, TerminalScroll.VerticalOffset - 160), null);
        }

        private void OnTerminalScrollDownClick(object sender, RoutedEventArgs e)
        {
            TerminalScroll.ChangeView(null, Math.Min(TerminalScroll.ScrollableHeight, TerminalScroll.VerticalOffset + 160), null);
        }

        // ---- AI Providers (Gemini) ----

        private async Task RefreshGeminiStatusBadgeAsync()
        {
            bool hasKey = SecretsService.HasSecret(SecretsService.ResourceGemini);
            if (!hasKey) GeminiStatusText.Text = Loc("Gemini · Sans clé", "Gemini · No key");
            else if (string.IsNullOrEmpty(_settings.SelectedGeminiModel)) GeminiStatusText.Text = Loc("Gemini · Clé prête", "Gemini · Key ready");
            else GeminiStatusText.Text = _settings.SelectedGeminiModel.Replace("models/", string.Empty);
            await Task.CompletedTask;
        }

        private async void OnSaveGeminiKeyClick(object sender, RoutedEventArgs e)
        {
            if (SecretsService.SaveSecret(SecretsService.ResourceGemini, "gemini", GeminiKeyBox.Password))
            {
                GeminiKeyBox.Password = string.Empty;
                GeminiDiscoveryStatus.Text = Loc("Clé API enregistrée dans PasswordVault.", "API key saved in PasswordVault.");
                await RefreshGeminiStatusBadgeAsync();
            }
        }

        private async void OnDeleteGeminiKeyClick(object sender, RoutedEventArgs e)
        {
            SecretsService.DeleteSecret(SecretsService.ResourceGemini);
            GeminiDiscoveryStatus.Text = Loc("Clé API supprimée.", "API key deleted.");
            await RefreshGeminiStatusBadgeAsync();
        }

        private async void OnDiscoverGeminiModelsClick(object sender, RoutedEventArgs e)
        {
            DiscoverModelsBtn.IsEnabled = false;
            BeginBusy("Découverte modèles Gemini…");
            try
            {
                GeminiDiscoveryResult res = await GeminiDiscoveryService.FetchAvailableModelsAsync();
                GeminiDiscoveryStatus.Text = res.StatusMessage;
                _discoveredModels = res.Models ?? new List<GeminiModelInfo>();
                GeminiModelsList.ItemsSource = _discoveredModels;
                if (res.Ok && _discoveredModels.Count > 0 && string.IsNullOrEmpty(_settings.SelectedGeminiModel))
                {
                    GeminiModelsList.SelectedIndex = 0;
                }
                UpdateComposerSummary();
            }
            finally
            {
                DiscoverModelsBtn.IsEnabled = true;
                EndBusy();
            }
        }

        private async void OnGeminiModelSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressGeminiModelChanged) return;
            GeminiModelInfo info = GeminiModelsList.SelectedItem as GeminiModelInfo;
            if (info == null) return;
            _settings.SelectedGeminiModel = info.Name;
            await SettingsService.SaveAsync(_settings);
            await RefreshGeminiStatusBadgeAsync();
            UpdateComposerSummary();
        }

        private async void OnSaveGeminiConfigClick(object sender, RoutedEventArgs e)
        {
            double temp;
            if (double.TryParse(GeminiTempBox.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out temp))
            {
                _settings.GeminiTemperature = Math.Max(0.0, Math.Min(2.0, temp));
            }
            int maxTok;
            if (int.TryParse(GeminiMaxTokBox.Text, out maxTok))
            {
                _settings.GeminiMaxOutputTokens = Math.Max(64, Math.Min(8192, maxTok));
            }
            _settings.GeminiSystemInstruction = GeminiSystemPromptBox.Text ?? string.Empty;
            _settings.GeminiStreamingEnabled = GeminiStreamingCheck.IsChecked == true;
            await SettingsService.SaveAsync(_settings);
            GeminiDiscoveryStatus.Text = Loc("Paramètres Gemini enregistrés.", "Gemini settings saved.");
        }

        private async Task RefreshGeminiHistoryAsync()
        {
            List<GeminiHistoryEntry> entries = await GeminiChatService.LoadHistoryAsync();
            entries.Reverse();
            GeminiHistoryList.ItemsSource = entries;
            long totalTok = entries.Sum(x => x.TotalTokenCount);
            GeminiTotalsText.Text = string.Format(
                Loc("{0} requête(s) · {1} tokens cumulés (valeurs réelles API)", "{0} request(s) · {1} total tokens (real API values)"),
                entries.Count,
                totalTok);
        }

        private async void OnRefreshGeminiHistoryClick(object sender, RoutedEventArgs e) { await RefreshGeminiHistoryAsync(); }

        private async void OnClearGeminiHistoryClick(object sender, RoutedEventArgs e)
        {
            await GeminiChatService.ClearHistoryAsync();
            await RefreshGeminiHistoryAsync();
            await RefreshTelemetryStripAsync();
        }

        // ---- GitHub ----

        private void OnSaveGitHubTokenClick(object sender, RoutedEventArgs e)
        {
            if (SecretsService.SaveSecret(SecretsService.ResourceGitHub, "github-pat", GitHubTokenBox.Password))
            {
                GitHubTokenBox.Password = string.Empty;
                GitHubStatusText.Text = Loc("Token PAT enregistré dans PasswordVault.", "PAT saved in PasswordVault.");
            }
        }

        private void OnDeleteGitHubTokenClick(object sender, RoutedEventArgs e)
        {
            SecretsService.DeleteSecret(SecretsService.ResourceGitHub);
            GitHubStatusText.Text = Loc("Token GitHub supprimé.", "GitHub token deleted.");
        }

        private async void OnVerifyGitHubClick(object sender, RoutedEventArgs e)
        {
            BeginBusy("GitHub auth…");
            try
            {
                CancellationToken ct = _githubCts != null ? _githubCts.Token : CancellationToken.None;
                GitHubApiResult<GitHubUserInfo> res = await GitHubService.VerifyAuthAsync(ct);
                GitHubStatusText.Text = res.Ok && res.Data != null
                    ? Loc("Connecté : ", "Connected: ") + res.Data.Login + " (quota: " + res.RateLimitRemaining + ")"
                    : res.ErrorMessage;
            }
            finally
            {
                EndBusy();
            }
        }

        private async void OnStartGitHubDeviceFlowClick(object sender, RoutedEventArgs e)
        {
            string clientId = GitHubOAuthClientIdBox.Text;
            _settings.GitHubOAuthClientId = clientId ?? string.Empty;
            await SettingsService.SaveAsync(_settings);
            CancelAndDisposeCts(ref _githubCts);
            CancellationTokenSource flowCts = new CancellationTokenSource();
            _githubCts = flowCts;
            try
            {
                GitHubApiResult<GitHubDeviceCodeInfo> code = await GitHubService.StartDeviceFlowAsync(clientId, "repo workflow read:user", flowCts.Token);
                if (!code.Ok || code.Data == null)
                {
                    GitHubDeviceCodeText.Text = code.ErrorMessage;
                    return;
                }
                GitHubDeviceCodeText.Text = Loc("Ouvrez ", "Open ") + code.Data.VerificationUri + "\nCode : " + code.Data.UserCode;
                GitHubApiResult<bool> poll = await GitHubService.PollDeviceFlowTokenAsync(
                    clientId,
                    code.Data,
                    msg => { if (!_isUnloaded && Dispatcher != null) { var _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => GitHubStatusText.Text = msg); } },
                    flowCts.Token);
                GitHubStatusText.Text = poll.Ok ? Loc("OAuth Device Flow réussi !", "OAuth Device Flow succeeded!") : poll.ErrorMessage;
            }
            finally
            {
                if (ReferenceEquals(_githubCts, flowCts))
                {
                    _githubCts = null;
                }
                flowCts.Dispose();
            }
        }

        private async void OnLoadGitHubRepoDataClick(object sender, RoutedEventArgs e)
        {
            string owner = GitHubOwnerBox.Text;
            string repo = GitHubRepoBox.Text;
            _settings.GitHubOwner = owner;
            _settings.GitHubRepo = repo;
            await SettingsService.SaveAsync(_settings);

            BeginBusy("Chargement GitHub…");
            try
            {
                GitHubApiResult<List<GitHubWorkflowRunInfo>> runs = await GitHubService.ListWorkflowRunsAsync(owner, repo, CancellationToken.None);
                GitHubApiResult<List<GitHubCommitInfo>> commits = await GitHubService.ListCommitsAsync(owner, repo, "main", CancellationToken.None);
                GitHubApiResult<List<GitHubIssueInfo>> issues = await GitHubService.ListIssuesAsync(owner, repo, CancellationToken.None);
                GitHubApiResult<List<GitHubPullRequestInfo>> prs = await GitHubService.ListPullRequestsAsync(owner, repo, CancellationToken.None);

                GitHubRunsList.ItemsSource = runs.Data;
                GitHubCommitsList.ItemsSource = commits.Data;
                GitHubIssuesList.ItemsSource = issues.Data;
                GitHubPrsList.ItemsSource = prs.Data;
                GitHubStatusText.Text = runs.Ok
                    ? Loc("Données chargées pour ", "Loaded data for ") + owner + "/" + repo
                    : (runs.ErrorMessage ?? commits.ErrorMessage);
            }
            finally
            {
                EndBusy();
            }
        }

        private async void OnCreateGitHubIssueClick(object sender, RoutedEventArgs e)
        {
            string targetRepo = (GitHubOwnerBox.Text ?? string.Empty) + "/" + (GitHubRepoBox.Text ?? string.Empty);
            if (!await EnsurePermissionAsync(
                "git_operation",
                targetRepo + " · issue",
                "Créer une issue GitHub sur le dépôt distant ?",
                "Create a GitHub issue on the remote repository?"))
            {
                return;
            }
            GitHubApiResult<GitHubIssueInfo> res = await GitHubService.CreateIssueAsync(
                GitHubOwnerBox.Text,
                GitHubRepoBox.Text,
                GitHubIssueTitleBox.Text,
                GitHubIssueBodyBox.Text,
                CancellationToken.None);
            GitHubStatusText.Text = res.Ok && res.Data != null
                ? Loc("Issue créée #", "Issue created #") + res.Data.Number
                : res.ErrorMessage;
            if (res.Ok)
            {
                GitHubIssueTitleBox.Text = string.Empty;
                GitHubIssueBodyBox.Text = string.Empty;
            }
        }

        // ---- Console & Build (Device Portal + Diagnostics + boot_log.txt) ----

        private async void OnSavePortalConfigClick(object sender, RoutedEventArgs e)
        {
            _settings.DevicePortalUrl = PortalUrlBox.Text;
            _settings.DevicePortalAllowSelfSignedCert = PortalAllowSelfSignedCheck.IsChecked == true;
            await SettingsService.SaveAsync(_settings);
            if (!string.IsNullOrEmpty(PortalPassBox.Password) || !string.IsNullOrEmpty(PortalUserBox.Text))
            {
                SecretsService.SaveSecret(SecretsService.ResourceDevicePortal, PortalUserBox.Text, PortalPassBox.Password);
                PortalPassBox.Password = string.Empty;
            }
            PortalStatusText.Text = Loc("Configuration Device Portal enregistrée.", "Device Portal config saved.");
        }

        private async void OnTestPortalClick(object sender, RoutedEventArgs e)
        {
            BeginBusy("Device Portal…");
            try
            {
                DevicePortalOpResult<string> res = await DevicePortalService.GetMachineNameAsync(
                    PortalUrlBox.Text,
                    PortalAllowSelfSignedCheck.IsChecked == true,
                    CancellationToken.None);
                PortalStatusText.Text = res.Message;
                await RefreshPortalHistoryAsync();
            }
            finally
            {
                EndBusy();
            }
        }

        private async void OnListPortalAppsClick(object sender, RoutedEventArgs e)
        {
            BeginBusy("Liste apps…");
            try
            {
                DevicePortalOpResult<List<DevicePortalPackageInfo>> res = await DevicePortalService.ListPackagesAsync(
                    PortalUrlBox.Text,
                    PortalAllowSelfSignedCheck.IsChecked == true,
                    CancellationToken.None);
                PortalStatusText.Text = res.Message;
                PortalAppsList.ItemsSource = res.Data;
                await RefreshPortalHistoryAsync();
            }
            finally
            {
                EndBusy();
            }
        }

        private async void OnLaunchPortalAppClick(object sender, RoutedEventArgs e)
        {
            DevicePortalPackageInfo pkg = PortalAppsList.SelectedItem as DevicePortalPackageInfo;
            if (pkg == null) return;
            if (!await EnsurePermissionAsync(
                "deploy_operation",
                "launch · " + pkg.PackageFullName,
                "Lancer cette application sur Xbox via Device Portal ?",
                "Launch this app on Xbox via Device Portal?"))
            {
                return;
            }
            DevicePortalOpResult<bool> res = await DevicePortalService.LaunchOrStopAppAsync(
                PortalUrlBox.Text, PortalAllowSelfSignedCheck.IsChecked == true, true, pkg.PackageFullName, pkg.PackageRelativeId, CancellationToken.None);
            PortalStatusText.Text = res.Message;
            await RefreshPortalHistoryAsync();
        }

        private async void OnStopPortalAppClick(object sender, RoutedEventArgs e)
        {
            DevicePortalPackageInfo pkg = PortalAppsList.SelectedItem as DevicePortalPackageInfo;
            if (pkg == null) return;
            if (!await EnsurePermissionAsync(
                "deploy_operation",
                "stop · " + pkg.PackageFullName,
                "Arrêter cette application sur Xbox via Device Portal ?",
                "Stop this app on Xbox via Device Portal?"))
            {
                return;
            }
            DevicePortalOpResult<bool> res = await DevicePortalService.LaunchOrStopAppAsync(
                PortalUrlBox.Text, PortalAllowSelfSignedCheck.IsChecked == true, false, pkg.PackageFullName, pkg.PackageRelativeId, CancellationToken.None);
            PortalStatusText.Text = res.Message;
            await RefreshPortalHistoryAsync();
        }

        private async Task RefreshPortalHistoryAsync()
        {
            List<DevicePortalHistoryEntry> hist = await DevicePortalService.LoadHistoryAsync();
            hist.Reverse();
            PortalHistoryList.ItemsSource = hist;
        }

        private async void OnRunDiagnosticsClick(object sender, RoutedEventArgs e)
        {
            await RunDiagnosticsAsync();
        }

        private async Task RunDiagnosticsAsync()
        {
            DiagnosticsSnapshot snap = await LocalDiagnosticsService.CollectAsync();
            CoreCallResult rust = XenonCoreBridge.RunHealthCheck();

            _lastNetworkOk = snap.NetworkConnected;
            _lastRustSummary = rust.Summary ?? "—";
            ParseRustPassTotal(rust.Summary);

            CardDeviceValue.Text = snap.DeviceFamily ?? "Unknown";
            CardDeviceSub.Text = snap.NetworkConnected ? Loc("Réseau connecté", "Network connected") : snap.NetworkDetail;

            CardStorageValue.Text = snap.LocalStorageOk ? "OK" : Loc("Erreur", "Error");
            CardStorageSub.Text = snap.LocalStorageDetail;

            CardVaultValue.Text = snap.PasswordVaultOk ? "OK" : Loc("Erreur", "Error");
            CardVaultSub.Text = snap.PasswordVaultDetail;

            CardRustValue.Text = rust.Ok ? "OK" : Loc("Erreur", "Error");
            CardRustSub.Text = rust.Summary;

            MeterRustLabel.Text = _lastRustPassed + " / " + _lastRustTotal;
            MeterRustBar.Maximum = Math.Max(1, _lastRustTotal);
            MeterRustBar.Value = _lastRustPassed;

            string logText = await LocalDiagnosticsService.ReadDiagnosticsLogAsync();
            string bootTail = ReadBootLogTail();
            RaxProbeReport raxProbe = RaxEngineBridge.RunHardwareProbe();
            string raxDetail = raxProbe.Ok
                ? raxProbe.RawJson
                : ("unavailable: " + (raxProbe.Error ?? "not staged"));
            DiagnosticsLogOutput.Text =
                "--- xenon_core.dll ---\n" + rust.RawJson +
                "\n\n--- rax_probe.dll (RA-X-0) ---\n" + raxDetail +
                "\n\n--- boot_log.txt ---\n" + bootTail +
                "\n\n--- diagnostics.log ---\n" + logText;

            SetHorizonState(rust.Ok && snap.LocalStorageOk ? "ok" : "warn", rust.Summary);
            await RefreshTelemetryStripAsync();
        }

        private string ReadBootLogTail()
        {
            try
            {
                string logPath = System.IO.Path.Combine(ApplicationData.Current.LocalFolder.Path, "boot_log.txt");
                if (!File.Exists(logPath)) return "(absent)";
                string[] lines = File.ReadAllLines(logPath);
                int start = Math.Max(0, lines.Length - 24);
                return string.Join("\n", lines.Skip(start));
            }
            catch (Exception ex)
            {
                return "(lecture impossible: " + ex.Message + ")";
            }
        }

        private void ParseRustPassTotal(string summary)
        {
            if (string.IsNullOrEmpty(summary)) return;
            int slash = summary.IndexOf('/');
            if (slash <= 0) return;
            int start = slash - 1;
            while (start > 0 && char.IsDigit(summary[start - 1])) start--;
            int end = slash + 1;
            while (end < summary.Length && char.IsDigit(summary[end])) end++;
            int p, t;
            if (int.TryParse(summary.Substring(start, slash - start), out p) &&
                int.TryParse(summary.Substring(slash + 1, end - slash - 1), out t))
            {
                _lastRustPassed = p;
                _lastRustTotal = t;
            }
        }

        private async Task RefreshActivityAsync()
        {
            _allActivityEntries = await ActivityService.LoadAsync();
            _allActivityEntries.Reverse();
            ApplyActivityFilter();
            await RefreshActivityBadgeOnlyAsync();
        }

        private void ApplyActivityFilter()
        {
            if (string.IsNullOrEmpty(_activityFilter) || _activityFilter == "all")
            {
                ActivityListView.ItemsSource = _allActivityEntries;
            }
            else
            {
                ActivityListView.ItemsSource = _allActivityEntries
                    .Where(a => string.Equals(a.Category, _activityFilter, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
        }

        private void OnActivityFilterClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            _activityFilter = btn != null ? (btn.Tag as string ?? "all") : "all";
            ApplyActivityFilter();
        }

        private async Task RefreshActivityBadgeOnlyAsync()
        {
            int unread = await ActivityService.GetUnreadCountAsync();
            ActivityBadgeBtn.Content = unread.ToString();
        }

        private async void OnMarkActivityReadClick(object sender, RoutedEventArgs e)
        {
            await ActivityService.MarkAllReadAsync();
            await RefreshActivityAsync();
        }

        private async void OnClearActivityClick(object sender, RoutedEventArgs e)
        {
            await ActivityService.ClearAsync();
            await RefreshActivityAsync();
        }

        private async void OnClearDiagnosticsLogClick(object sender, RoutedEventArgs e)
        {
            await LocalDiagnosticsService.ClearDiagnosticsLogAsync();
            await RunDiagnosticsAsync();
        }

        // ---- Settings ----

        private void ApplySettingsVisuals()
        {
            Brush volt = GetResourceBrush("RaVoltBrush");
            Brush subtle = GetResourceBrush("RaBorderSubtleBrush");
            bool en = IsEn;
            LangFrBtn.BorderBrush = !en ? volt : subtle;
            LangEnBtn.BorderBrush = en ? volt : subtle;

            string density = _settings.Density ?? "TV";
            DensityTvBtn.BorderBrush = string.Equals(density, "TV", StringComparison.OrdinalIgnoreCase) ? volt : subtle;
            DensityStudioBtn.BorderBrush = string.Equals(density, "Studio", StringComparison.OrdinalIgnoreCase) ? volt : subtle;
            DensityCompactBtn.BorderBrush = string.Equals(density, "Compact", StringComparison.OrdinalIgnoreCase) ? volt : subtle;

            // Genuine density adjustment on editor/terminal readability & rail width
            double monoSize = 14;
            if (string.Equals(density, "Studio", StringComparison.OrdinalIgnoreCase)) monoSize = 13;
            else if (string.Equals(density, "Compact", StringComparison.OrdinalIgnoreCase)) monoSize = 12;
            CodeEditorBox.FontSize = monoSize;
            LineNumbersBlock.FontSize = monoSize;
            TerminalOutputRich.FontSize = monoSize;

            AcrylicToggle.IsChecked = _settings.AcrylicEnabled;
            ReducedMotionToggle.IsChecked = _settings.ReducedMotion;

            Brush railBg = _settings.AcrylicEnabled ? GetResourceBrush("RaRailAcrylicBrush") : GetResourceBrush("RaVoidBrush");
            TopBar.Background = railBg;
            ProNavRail.Background = railBg;
            SessionsSidebar.Background = railBg;
            ArtifactSheet.Background = railBg;

            ApplyLocalizedLabels();
            ApplyChatChromeLayout();
        }

        private void ApplyLocalizedLabels()
        {
            ModeChatBtn.Content = Loc("Chat", "Chat");
            ModeProBtn.Content = Loc("Pro", "Pro");
            NavProjectsBtn.Content = Loc("Projets", "Projects");
            NavCodeBtn.Content = Loc("Code", "Code");
            NavTerminalBtn.Content = Loc("Terminal", "Terminal");
            NavAgentsBtn.Content = Loc("Agents", "Agents");
            NavGitHubBtn.Content = Loc("GitHub", "GitHub");
            NavAIBtn.Content = Loc("Fournisseurs IA", "AI Providers");
            NavConsoleBtn.Content = Loc("Console & Build", "Console & Build");
            NavSettingsBtn.Content = Loc("Paramètres", "Settings");

            HomeTitleText.Text = Loc("Que construisons-nous ?", "What are we building?");
            HomePromptBox.PlaceholderText = Loc(
                "Décrivez une idée, posez une question ou déléguez une tâche…",
                "Describe an idea, ask a question, or delegate a task…");
            StarterExploreBtn.Content = Loc("Explorer le projet", "Explore project");
            StarterReviewBtn.Content = Loc("Inspecter le code actif", "Inspect active code");
            StarterDiagBtn.Content = Loc("Diagnostic & Console", "Diagnostics & Console");
            HomeSendBtn.Content = Loc("Lancer ↵", "Run ↵");
            HomeCancelBtn.Content = Loc("Annuler", "Cancel");
            HeaderRetryBtn.Content = Loc("Réessayer", "Retry");
            SidebarNewSessionBtn.Content = Loc("+ Nouvelle session", "+ New session");
            ZenToggleBtn.Content = Loc("Zen", "Zen");
            ZenExitPill.Content = Loc("Quitter Zen [B]", "Exit Zen [B]");
            UpdateComposerSummary();
        }

        private async void OnSetFrenchClick(object sender, RoutedEventArgs e)
        {
            _settings.Language = "fr-FR";
            SettingsService.ApplyLanguage("fr-FR");
            await SettingsService.SaveAsync(_settings);
            ApplySettingsVisuals();
            SettingsStatusText.Text = "Langue enregistrée : Français (fr-FR).";
        }

        private async void OnSetEnglishClick(object sender, RoutedEventArgs e)
        {
            _settings.Language = "en-US";
            SettingsService.ApplyLanguage("en-US");
            await SettingsService.SaveAsync(_settings);
            ApplySettingsVisuals();
            SettingsStatusText.Text = "Language saved: English (en-US).";
        }

        private async void OnSetDensityTvClick(object sender, RoutedEventArgs e)
        {
            _settings.Density = "TV";
            await SettingsService.SaveAsync(_settings);
            ApplySettingsVisuals();
        }

        private async void OnSetDensityStudioClick(object sender, RoutedEventArgs e)
        {
            _settings.Density = "Studio";
            await SettingsService.SaveAsync(_settings);
            ApplySettingsVisuals();
        }

        private async void OnSetDensityCompactClick(object sender, RoutedEventArgs e)
        {
            _settings.Density = "Compact";
            await SettingsService.SaveAsync(_settings);
            ApplySettingsVisuals();
        }

        private async void OnAcrylicToggleChanged(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            _settings.AcrylicEnabled = AcrylicToggle.IsChecked == true;
            await SettingsService.SaveAsync(_settings);
            ApplySettingsVisuals();
        }

        private async void OnReducedMotionToggleChanged(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            _settings.ReducedMotion = ReducedMotionToggle.IsChecked == true;
            await SettingsService.SaveAsync(_settings);
            SettingsStatusText.Text = _settings.ReducedMotion
                ? Loc("Animations GPU réduites.", "GPU animations reduced.")
                : Loc("Animations GPU actives.", "GPU animations enabled.");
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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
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

namespace XenonStudio.Xbox
{
    public sealed partial class MainPage : Page
    {
        private static readonly string[] SectionOrder =
        {
            "home", "workspace", "code", "agents", "terminal",
            "ai", "github", "portal", "diagnostics", "settings", "help"
        };

        private const string DefaultPluginManifest =
            "{\n  \"id\": \"xenon-sample-skill\",\n  \"name\": \"Sample Skill\",\n  \"version\": \"0.1.0\",\n  \"author\": \"swa17448\",\n  \"description\": \"Modèle de skill validé par xenon_core.dll\",\n  \"permissions\": [\"read_file\"]\n}";

        private AppSettings _settings = new AppSettings();
        private readonly List<EditorTabState> _tabs = new List<EditorTabState>();
        private EditorTabState _activeTab;
        private RecoveryDraftInfo _pendingRecovery;
        private bool _suppressEditorChanged;
        private bool _suppressWorkspaceChanged;
        private bool _suppressProjectChanged;
        private bool _contextVisible;
        private bool _navRailVisible;
        private bool _conversationActive;
        private bool _toolsDrawerOpen = true;
        private bool _attachContextEnabled;
        private bool _zenActive;
        private bool _zenChordLatched;
        private bool _symbolsVisible;
        private bool _sandboxNoteExpanded;
        private bool _suppressComposerAgentChanged;
        private bool _suppressTemplateChanged;
        private bool _isLoaded;
        private string _activeSection = "home";
        private string _activeDrawerTab = "diff";
        private string _activityFilter = "all";
        private string _terminalCwd = "/workspaces/default/XENON-Starter";
        private string _lastProposedCode;
        private string _lastRustSummary = "—";
        private int _lastRustPassed;
        private int _lastRustTotal = 10;
        private bool _lastNetworkOk;
        private long _sessionTokensTotal;
        private TextBlock _activeStreamTextBlock;
        private TextBlock _activeStreamMetaBlock;
        private List<GeminiModelInfo> _discoveredModels = new List<GeminiModelInfo>();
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
            if (Window.Current != null)
            {
                Window.Current.Activated += OnWindowActivated;
            }
            ActivityService.EntryRecorded += OnActivityEntryRecorded;
            App.FlushBeforeSuspendAsync = FlushBeforeSuspendAsync;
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
                // Wire radial XYFocus navigation in code-behind (avoids XAML forward ElementName bindings on Xbox).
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

                // Explicit TV overscan safe-area on Xbox (App disables automatic layout scaling).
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

                await WorkspaceService.EnsureDefaultWorkspaceAsync();
                ApplyActiveWorkspaceHeader();
                await RefreshWorkspaceListsAsync();
                await RefreshQuickAccessListsAsync();
                await RefreshPromptTemplatesAsync();
                await RefreshAgentsViewAsync();
                await RefreshGeminiStatusBadgeAsync();
                await RefreshGeminiHistoryAsync();
                await RefreshPortalHistoryAsync();
                await RefreshActivityAsync();
                App.WriteBootLog("[BOOT 8] Workspace & Rust ready");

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
                PortalUrlBox.Text = _settings.DevicePortalUrl ?? "https://192.168.1.16:11443";
                PortalAllowSelfSignedCheck.IsChecked = _settings.DevicePortalAllowSelfSignedCert;

                if (!string.IsNullOrEmpty(_settings.ActiveFilePath))
                {
                    await OpenFileInEditorAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, _settings.ActiveFilePath, false);
                }

                _autoSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                _autoSaveTimer.Tick += async (s, args) => await SaveDirtyDraftsAsync();
                _autoSaveTimer.Start();

                HighlightPresetButtons(_settings.WorkspacePreset ?? "Mission");
                _navRailVisible = false;
                _contextVisible = false;
                SetConversationActiveState(false);
                UpdateComposerChips();
                NavigateToSection("home", false);
                SwitchDrawerTab("diff");
                SetHorizonState("ready", Loc("Prêt", "Ready"));
                HomePromptBox.Focus(FocusState.Programmatic);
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
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                await RefreshActivityBadgeOnlyAsync();
            });
        }

        private async Task FlushBeforeSuspendAsync()
        {
            await SaveDirtyDraftsAsync();
            await PersistOrchestrationAsync();
            await SettingsService.SaveAsync(_settings);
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

        // ---- Horizon Synchrone & Atmospheric Wash ----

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
            string lineKey = "XenonAccentBlueBrush";
            string washKey = "XenonHorizonGlowBrush";
            if (kind == "ok")
            {
                lineKey = "XenonSuccessBrush";
                washKey = "XenonHorizonGlowEmeraldBrush";
            }
            else if (kind == "warn")
            {
                lineKey = "XenonWarningBrush";
                washKey = "XenonHorizonGlowAmberBrush";
            }
            else if (kind == "error")
            {
                lineKey = "XenonDangerBrush";
                washKey = "XenonHorizonGlowRedBrush";
            }
            else if (kind == "ai")
            {
                lineKey = "XenonAccentVioletBrush";
                washKey = "XenonHorizonGlowVioletBrush";
            }

            object lineBrush;
            if (Application.Current.Resources.TryGetValue(lineKey, out lineBrush))
            {
                HorizonRibbon.Background = (Brush)lineBrush;
            }
            object washBrush;
            if (Application.Current.Resources.TryGetValue(washKey, out washBrush))
            {
                HorizonAtmosphericWash.Background = (Brush)washBrush;
            }
        }

        // ---- Mission Control Telemetry Strip ----

        private async Task RefreshTelemetryStripAsync()
        {
            int ckCount = await WorkspaceService.CountCheckpointsAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
            MeterCheckpointsLabel.Text = ckCount + " / 50";
            MeterCheckpointsBar.Value = Math.Min(50, ckCount);
            DrawerCheckpointsText.Text = Loc("Checkpoints : ", "Checkpoints: ") + ckCount + " / 50";

            List<TaskViewModel> tasks = XenonCoreBridge.ListTasks();
            DrawerTasksList.ItemsSource = tasks;
            int readyCount = tasks.Count(t => t.IsReady);
            int blockedCount = tasks.Count(t => t.IsBlocked);

            List<GeminiHistoryEntry> hist = await GeminiChatService.LoadHistoryAsync();
            long totalTok = hist.Sum(x => x.TotalTokenCount);
            MeterGeminiLabel.Text = totalTok + " tok · " + hist.Count + " req";
            MeterGeminiBar.Value = Math.Min(100000, totalTok);

            string rustLabel = _lastRustTotal > 0 ? (_lastRustPassed + "/" + _lastRustTotal) : _lastRustSummary;
            string netLabel = _lastNetworkOk ? Loc("En ligne", "Online") : Loc("Hors ligne", "Offline");
            DrawerMetaText.Text = string.Format("Rust : {0} · DAG : {1} prêt/{2} blq · {3}", rustLabel, readyCount, blockedCount, netLabel);
            UpdateComposerChips();
        }

        private void OnTelemetryJumpClick(object sender, RoutedEventArgs e)
        {
            Button b = sender as Button;
            if (b != null && b.Tag is string)
            {
                NavigateToSection((string)b.Tag, true);
            }
        }

        // ---- Adaptive 4-Preset Workspace Switcher ----

        private async void OnWorkspacePresetClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            string preset = btn != null ? btn.Tag as string : "Mission";
            await ApplyWorkspacePresetAsync(preset, true);
        }

        private async Task ApplyWorkspacePresetAsync(string preset, bool persist)
        {
            if (string.IsNullOrEmpty(preset)) preset = "Mission";
            _settings.WorkspacePreset = preset;
            HighlightPresetButtons(preset);

            if (preset == "Mission")
            {
                _contextVisible = true;
                NavigateToSection("home", true);
            }
            else if (preset == "Code")
            {
                _contextVisible = false;
                NavigateToSection("code", true);
            }
            else if (preset == "Orchestrate")
            {
                _contextVisible = true;
                NavigateToSection("agents", true);
            }
            else if (preset == "Terminal")
            {
                _contextVisible = false;
                NavigateToSection("terminal", true);
            }

            if (persist)
            {
                await SettingsService.SaveAsync(_settings);
            }
        }

        private void HighlightPresetButtons(string activePreset)
        {
            Brush accent = (Brush)Application.Current.Resources["XenonAccentBlueBrush"];
            Brush primary = (Brush)Application.Current.Resources["XenonTextPrimaryBrush"];
            Brush secondary = (Brush)Application.Current.Resources["XenonTextSecondaryBrush"];
            Brush elevated = (Brush)Application.Current.Resources["XenonBgElevatedBrush"];
            Brush transparent = new SolidColorBrush(Colors.Transparent);

            Button[] buttons = { PresetMissionBtn, PresetCodeBtn, PresetOrchestrateBtn, PresetTerminalBtn };
            for (int i = 0; i < buttons.Length; i++)
            {
                Button b = buttons[i];
                bool active = string.Equals(b.Tag as string, activePreset, StringComparison.OrdinalIgnoreCase);
                b.Background = active ? elevated : transparent;
                b.BorderBrush = active ? accent : transparent;
                b.Foreground = active ? primary : secondary;
            }
        }

        // ---- Navigation, Zen Mode & Xbox Controller ----

        private void OnNavClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            if (btn != null && btn.Tag is string)
            {
                NavigateToSection((string)btn.Tag, true);
            }
        }

        private FrameworkElement GetViewElement(string section)
        {
            switch (section)
            {
                case "home": return HomeView;
                case "workspace": return WorkspaceView;
                case "code": return CodeView;
                case "agents": return AgentsView;
                case "terminal": return TerminalView;
                case "ai": return AIView;
                case "github": return GitHubView;
                case "portal": return PortalView;
                case "diagnostics": return DiagnosticsView;
                case "settings": return SettingsView;
                case "help": return HelpView;
                default: return HomeView;
            }
        }

        private void NavigateToSection(string section, bool moveFocus)
        {
            if (!SectionOrder.Contains(section)) section = "home";
            _activeSection = section;
            _settings.ActiveSection = section;

            for (int i = 0; i < SectionOrder.Length; i++)
            {
                FrameworkElement view = GetViewElement(SectionOrder[i]);
                if (view != null)
                {
                    view.Visibility = SectionOrder[i] == section ? Visibility.Visible : Visibility.Collapsed;
                }
            }

            CompositionEffects.AnimateEntrance(GetViewElement(section), _settings.ReducedMotion, 8f, 160);

            bool compactStage = section == "code" || section == "terminal";
            if (section != "home")
            {
                _navRailVisible = true;
            }
            UpdateLayoutColumns(compactStage ? false : _contextVisible);
            PresetBezel.Visibility = (section != "home" || _conversationActive || _navRailVisible) ? Visibility.Visible : Visibility.Collapsed;
            HighlightActiveNavButton(section);
            UpdateContextualInspector();

            if (moveFocus)
            {
                Button target = GetNavButton(section);
                if (target != null)
                {
                    target.Focus(FocusState.Programmatic);
                }
            }
        }

        private Button GetNavButton(string section)
        {
            switch (section)
            {
                case "home": return NavHomeBtn;
                case "workspace": return NavWorkspaceBtn;
                case "code": return NavCodeBtn;
                case "agents": return NavAgentsBtn;
                case "terminal": return NavTerminalBtn;
                case "ai": return NavAIBtn;
                case "github": return NavGitHubBtn;
                case "portal": return NavPortalBtn;
                case "diagnostics": return NavDiagnosticsBtn;
                case "settings": return NavSettingsBtn;
                case "help": return NavHelpBtn;
                default: return NavHomeBtn;
            }
        }

        private void HighlightActiveNavButton(string section)
        {
            Brush accent = (Brush)Application.Current.Resources["XenonAccentBlueBrush"];
            Brush primary = (Brush)Application.Current.Resources["XenonTextPrimaryBrush"];
            Brush secondary = (Brush)Application.Current.Resources["XenonTextSecondaryBrush"];
            Brush elevated = (Brush)Application.Current.Resources["XenonBgElevatedBrush"];
            Brush transparent = new SolidColorBrush(Colors.Transparent);

            for (int i = 0; i < SectionOrder.Length; i++)
            {
                Button b = GetNavButton(SectionOrder[i]);
                if (b == null) continue;
                bool active = SectionOrder[i] == section;
                b.Background = active ? elevated : transparent;
                b.BorderBrush = active ? accent : transparent;
                b.Foreground = active ? primary : secondary;
            }
        }

        private void UpdateLayoutColumns(bool showContext)
        {
            if (_zenActive)
            {
                NavRailCol.Width = new GridLength(0);
                ContextCol.Width = new GridLength(0);
                NavRail.Visibility = Visibility.Collapsed;
                ContextPanel.Visibility = Visibility.Collapsed;
                TopBar.Visibility = Visibility.Collapsed;
                BottomBar.Visibility = Visibility.Collapsed;
                ZenExitPill.Visibility = Visibility.Visible;
                return;
            }

            TopBar.Visibility = Visibility.Visible;
            BottomBar.Visibility = Visibility.Visible;

            bool showRail = _navRailVisible || _activeSection != "home";
            NavRail.Visibility = showRail ? Visibility.Visible : Visibility.Collapsed;
            double railWidth = 192;
            if (string.Equals(_settings.Density, "Studio", StringComparison.OrdinalIgnoreCase)) railWidth = 176;
            else if (string.Equals(_settings.Density, "Compact", StringComparison.OrdinalIgnoreCase)) railWidth = 160;
            NavRailCol.Width = showRail ? new GridLength(railWidth) : new GridLength(0);

            PresetBezel.Visibility = (_activeSection != "home" || _conversationActive || _navRailVisible) ? Visibility.Visible : Visibility.Collapsed;

            ContextPanel.Visibility = showContext ? Visibility.Visible : Visibility.Collapsed;
            ContextCol.Width = showContext ? new GridLength(284) : new GridLength(0);
            ZenExitPill.Visibility = Visibility.Collapsed;
        }

        private void OnToggleNavRailClick(object sender, RoutedEventArgs e)
        {
            _navRailVisible = !_navRailVisible;
            UpdateLayoutColumns(_contextVisible);
            if (_navRailVisible)
            {
                Button target = GetNavButton(_activeSection);
                if (target != null) target.Focus(FocusState.Programmatic);
            }
        }

        private void OnActiveProjectHeaderClick(object sender, RoutedEventArgs e)
        {
            NavigateToSection("workspace", true);
        }

        private void OnToggleContextClick(object sender, RoutedEventArgs e)
        {
            _contextVisible = !_contextVisible;
            UpdateLayoutColumns(_contextVisible);
        }

        private void OnToggleZenClick(object sender, RoutedEventArgs e)
        {
            _zenActive = !_zenActive;
            UpdateLayoutColumns(_contextVisible);
            if (_zenActive)
            {
                ZenExitPill.Focus(FocusState.Programmatic);
            }
        }

        // ---- True Contextual Inspector (Figma / Blender Properties) ----

        private void UpdateContextualInspector()
        {
            if (_activeSection == "home")
            {
                InspectorTitleText.Text = Loc("Mission Control · IA", "Mission Control · AI");
                InspectorDetailsText.Text =
                    Loc("Modèle : ", "Model: ") + (string.IsNullOrEmpty(_settings.SelectedGeminiModel) ? Loc("aucun", "none") : _settings.SelectedGeminiModel.Replace("models/", string.Empty)) + "\n" +
                    "Temp : " + _settings.GeminiTemperature.ToString("0.0#") + "\n" +
                    "Max tokens : " + _settings.GeminiMaxOutputTokens + "\n" +
                    "Streaming SSE : " + (_settings.GeminiStreamingEnabled ? "ON" : "OFF") + "\n" +
                    Loc("Fichier actif : ", "Active file: ") + (_activeTab != null ? _activeTab.RelativePath : Loc("aucun", "none"));
                InspectorAction1Btn.Content = Loc("Fournisseurs IA", "AI Providers");
                InspectorAction2Btn.Content = Loc("Ouvrir Code Studio", "Open Code Studio");
                InspectorAction3Btn.Content = Loc("Exporter ZIP", "Export ZIP");
            }
            else if (_activeSection == "code")
            {
                int lines = 0;
                int chars = 0;
                if (_activeTab != null && _activeTab.Content != null)
                {
                    chars = _activeTab.Content.Length;
                    lines = _activeTab.Content.Count(c => c == '\n') + 1;
                }
                InspectorTitleText.Text = Loc("Propriétés éditeur", "Editor Properties");
                InspectorDetailsText.Text =
                    Loc("Fichier : ", "File: ") + (_activeTab != null ? _activeTab.RelativePath : Loc("aucun", "none")) + "\n" +
                    Loc("Langage : ", "Language: ") + (_activeTab != null ? _activeTab.Language : "—") + "\n" +
                    Loc("Lignes : ", "Lines: ") + lines + " (" + chars + " car.)\n" +
                    Loc("État : ", "State: ") + (_activeTab != null && _activeTab.IsDirty ? Loc("Modifié", "Dirty") : Loc("Propre", "Clean")) + "\n" +
                    Loc("Onglets : ", "Tabs: ") + _tabs.Count;
                InspectorAction1Btn.Content = Loc("Enregistrer (checkpoint)", "Save (checkpoint)");
                InspectorAction2Btn.Content = Loc("Formater le code", "Format code");
                InspectorAction3Btn.Content = Loc("Afficher symboles", "Toggle symbols");
            }
            else if (_activeSection == "workspace")
            {
                WorkspaceFileEntry sel = FileExplorerList.SelectedItem as WorkspaceFileEntry;
                InspectorTitleText.Text = Loc("Inspecteur fichier", "File Inspector");
                InspectorDetailsText.Text =
                    "Workspace : " + _settings.ActiveWorkspaceId + "\n" +
                    Loc("Projet : ", "Project: ") + _settings.ActiveProjectName + "\n" +
                    (sel != null
                        ? (sel.IsDirectory ? "[DIR] " : "[FILE] ") + sel.RelativePath + "\n" +
                          Loc("Taille : ", "Size: ") + sel.SizeBytes + " o\n" +
                          Loc("Favori : ", "Favorite: ") + (sel.IsFavorite ? "★" : "—")
                        : Loc("Sélectionnez un élément.", "Select an item."));
                InspectorAction1Btn.Content = Loc("Ouvrir dans Studio", "Open in Studio");
                InspectorAction2Btn.Content = Loc("Basculer favori ★", "Toggle favorite ★");
                InspectorAction3Btn.Content = Loc("Exporter ZIP", "Export ZIP");
            }
            else if (_activeSection == "agents")
            {
                TaskViewModel t = TasksListView.SelectedItem as TaskViewModel;
                InspectorTitleText.Text = Loc("Inspecteur DAG", "DAG Inspector");
                InspectorDetailsText.Text = t != null
                    ? "ID : " + t.Id + "\n" +
                      Loc("Titre : ", "Title: ") + t.Title + "\n" +
                      "Agent : " + t.AssignedAgent + "\n" +
                      Loc("Statut : ", "Status: ") + t.Status + "\n" +
                      Loc("Bloqué par : ", "Blocked by: ") + (t.BlockedBy.Count > 0 ? string.Join(", ", t.BlockedBy) : "—")
                    : Loc("Cliquez un nœud du graphe DAG pour l'inspecter.", "Click a DAG node to inspect it.");
                InspectorAction1Btn.Content = Loc("Démarrer tâche", "Start task");
                InspectorAction2Btn.Content = Loc("Actualiser graphe", "Refresh graph");
                InspectorAction3Btn.Content = Loc("Audit permissions", "Permission audit");
            }
            else if (_activeSection == "terminal")
            {
                InspectorTitleText.Text = Loc("Session terminal", "Terminal Session");
                InspectorDetailsText.Text =
                    "CWD : " + _terminalCwd + "\n" +
                    Loc("Historique : ", "History: ") + _terminalHistory.Count + " cmd\n" +
                    Loc("Mode : Interne Xbox (pas de shell OS)", "Mode: Internal Xbox (no OS shell)");
                InspectorAction1Btn.Content = "neofetch";
                InspectorAction2Btn.Content = "checkpoints";
                InspectorAction3Btn.Content = "tasks";
            }
            else
            {
                InspectorTitleText.Text = Loc("Contexte actif", "Active Context");
                InspectorDetailsText.Text =
                    "Workspace : " + _settings.ActiveWorkspaceId + "\n" +
                    Loc("Projet : ", "Project: ") + _settings.ActiveProjectName + "\n" +
                    Loc("Fichier : ", "File: ") + (_activeTab != null ? _activeTab.RelativePath : Loc("aucun", "none")) + "\n" +
                    "Preset : " + _settings.WorkspacePreset + "\n" +
                    "Rust core : v0.3.0 (" + _lastRustPassed + "/" + _lastRustTotal + ")";
                InspectorAction1Btn.Content = Loc("Diagnostics", "Diagnostics");
                InspectorAction2Btn.Content = Loc("Palette [Y]", "Palette [Y]");
                InspectorAction3Btn.Content = Loc("Aide", "Help");
            }
        }

        private async void OnInspectorAction1Click(object sender, RoutedEventArgs e)
        {
            if (_activeSection == "home") NavigateToSection("ai", true);
            else if (_activeSection == "code") await SaveActiveTabAsync();
            else if (_activeSection == "workspace") OnOpenSelectedFileClick(sender, e);
            else if (_activeSection == "agents") await TransitionSelectedTaskAsync("running");
            else if (_activeSection == "terminal") await ExecuteTerminalLineAsync("neofetch");
            else NavigateToSection("diagnostics", true);
        }

        private async void OnInspectorAction2Click(object sender, RoutedEventArgs e)
        {
            if (_activeSection == "home") NavigateToSection("code", true);
            else if (_activeSection == "code") OnFormatCodeClick(sender, e);
            else if (_activeSection == "workspace") OnToggleFavoriteClick(sender, e);
            else if (_activeSection == "agents") await RefreshAgentsViewAsync();
            else if (_activeSection == "terminal") await ExecuteTerminalLineAsync("checkpoints");
            else await OpenPaletteAsync();
        }

        private async void OnInspectorAction3Click(object sender, RoutedEventArgs e)
        {
            if (_activeSection == "home" || _activeSection == "workspace") OnExportZipClick(sender, e);
            else if (_activeSection == "code") OnToggleSymbolsClick(sender, e);
            else if (_activeSection == "agents") OnRefreshAuditClick(sender, e);
            else if (_activeSection == "terminal") await ExecuteTerminalLineAsync("tasks");
            else NavigateToSection("help", true);
        }

        private void OnToggleSandboxNoteClick(object sender, RoutedEventArgs e)
        {
            _sandboxNoteExpanded = !_sandboxNoteExpanded;
            SandboxNoticePanel.Visibility = _sandboxNoteExpanded ? Visibility.Visible : Visibility.Collapsed;
            SandboxDisclosureBtn.Content = (_sandboxNoteExpanded ? "▾ " : "▸ ") + Loc("Limites sandbox Xbox", "Xbox sandbox limits");
        }

        // ---- Universal Searchable Command Palette (VS Code / JetBrains / Linear) ----

        private async void OnOpenPaletteClick(object sender, RoutedEventArgs e)
        {
            await OpenPaletteAsync();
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
                new PaletteCommandItem { Id = "nav-home", Category = "Vue", Title = Loc("01 / Centre IA — Mission Control", "01 / AI Center — Mission Control"), Shortcut = "LB/RB", Tag = "nav:home" },
                new PaletteCommandItem { Id = "nav-ws", Category = "Vue", Title = Loc("02 / Workspaces & Portabilité", "02 / Workspaces & Portability"), Shortcut = "", Tag = "nav:workspace" },
                new PaletteCommandItem { Id = "nav-code", Category = "Vue", Title = Loc("03 / Code Studio", "03 / Code Studio"), Shortcut = "", Tag = "nav:code" },
                new PaletteCommandItem { Id = "nav-agents", Category = "Vue", Title = Loc("04 / Agents & Graphe DAG", "04 / Agents & DAG Graph"), Shortcut = "", Tag = "nav:agents" },
                new PaletteCommandItem { Id = "nav-term", Category = "Vue", Title = Loc("05 / Terminal interne", "05 / Internal Terminal"), Shortcut = "", Tag = "nav:terminal" },
                new PaletteCommandItem { Id = "nav-ai", Category = "Vue", Title = Loc("06 / Fournisseurs IA (Gemini)", "06 / AI Providers (Gemini)"), Shortcut = "", Tag = "nav:ai" },
                new PaletteCommandItem { Id = "nav-gh", Category = "Vue", Title = Loc("07 / GitHub", "07 / GitHub"), Shortcut = "", Tag = "nav:github" },
                new PaletteCommandItem { Id = "nav-portal", Category = "Vue", Title = Loc("08 / Device Portal", "08 / Device Portal"), Shortcut = "", Tag = "nav:portal" },
                new PaletteCommandItem { Id = "nav-diag", Category = "Vue", Title = Loc("09 / Diagnostics & Observabilité", "09 / Diagnostics & Observability"), Shortcut = "", Tag = "nav:diagnostics" },
                new PaletteCommandItem { Id = "nav-set", Category = "Vue", Title = Loc("10 / Paramètres", "10 / Settings"), Shortcut = "", Tag = "nav:settings" },
                new PaletteCommandItem { Id = "nav-help", Category = "Vue", Title = Loc("11 / Aide & Documentation", "11 / Help & Documentation"), Shortcut = "", Tag = "nav:help" },

                new PaletteCommandItem { Id = "pre-mission", Category = "Preset", Title = "Workspace → Mission", Shortcut = "", Tag = "preset:Mission" },
                new PaletteCommandItem { Id = "pre-code", Category = "Preset", Title = "Workspace → Code", Shortcut = "", Tag = "preset:Code" },
                new PaletteCommandItem { Id = "pre-orch", Category = "Preset", Title = "Workspace → Orchestrate", Shortcut = "", Tag = "preset:Orchestrate" },
                new PaletteCommandItem { Id = "pre-term", Category = "Preset", Title = "Workspace → Terminal", Shortcut = "", Tag = "preset:Terminal" },

                new PaletteCommandItem { Id = "act-zen", Category = "Action", Title = Loc("Basculer Cockpit Zen", "Toggle Cockpit Zen"), Shortcut = "LT+RT", Tag = "action:zen" },
                new PaletteCommandItem { Id = "act-insp", Category = "Action", Title = Loc("Afficher / masquer Inspecteur", "Toggle Inspector"), Shortcut = "", Tag = "action:inspector" },
                new PaletteCommandItem { Id = "act-save", Category = "Action", Title = Loc("Enregistrer le fichier actif", "Save active file"), Shortcut = "Ctrl+S", Tag = "action:save" },
                new PaletteCommandItem { Id = "act-fmt", Category = "Action", Title = Loc("Formater le code actif", "Format active code"), Shortcut = "", Tag = "action:format" },
                new PaletteCommandItem { Id = "act-sym", Category = "Action", Title = Loc("Basculer panneau Symboles", "Toggle Symbols outline"), Shortcut = "", Tag = "action:symbols" },
                new PaletteCommandItem { Id = "act-zip", Category = "Action", Title = Loc("Exporter projet en ZIP", "Export project as ZIP"), Shortcut = "", Tag = "action:export" },
                new PaletteCommandItem { Id = "act-diag", Category = "Action", Title = Loc("Relancer les diagnostics Rust", "Run Rust diagnostics"), Shortcut = "", Tag = "action:diag" },
                new PaletteCommandItem { Id = "cmd-neo", Category = "Terminal", Title = "neofetch (bannière XENON)", Shortcut = "", Tag = "cmd:neofetch" }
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
                if (pick != null)
                {
                    await ExecutePaletteTagAsync(pick.Tag);
                }
            }
        }

        private async void OnPaletteItemClick(object sender, ItemClickEventArgs e)
        {
            PaletteCommandItem item = e.ClickedItem as PaletteCommandItem;
            if (item != null)
            {
                await ExecutePaletteTagAsync(item.Tag);
            }
        }

        private void OpenOverlay(Grid overlay, Control firstFocus, UIElement animatedCard)
        {
            _overlayReturnFocus = FocusManager.GetFocusedElement() as Control;
            PaletteOverlay.Visibility = Visibility.Collapsed;
            RadialOverlay.Visibility = Visibility.Collapsed;
            overlay.Visibility = Visibility.Visible;
            if (animatedCard != null)
            {
                CompositionEffects.AnimateEntrance(animatedCard, _settings.ReducedMotion, 12f, 150);
            }
            if (firstFocus != null)
            {
                firstFocus.Focus(FocusState.Programmatic);
            }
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
            string tag = btn != null ? btn.Tag as string : "close";
            await ExecutePaletteTagAsync(tag);
        }

        private async Task ExecutePaletteTagAsync(string tag)
        {
            CloseOverlays();
            if (string.IsNullOrEmpty(tag) || tag == "close") return;

            if (tag.StartsWith("nav:", StringComparison.Ordinal))
            {
                NavigateToSection(tag.Substring(4), true);
            }
            else if (tag.StartsWith("preset:", StringComparison.Ordinal))
            {
                await ApplyWorkspacePresetAsync(tag.Substring(7), true);
            }
            else if (tag.StartsWith("file:", StringComparison.Ordinal))
            {
                await OpenFileInEditorAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, tag.Substring(5), true);
            }
            else if (tag == "cmd:neofetch")
            {
                NavigateToSection("terminal", true);
                await ExecuteTerminalLineAsync("neofetch");
            }
            else if (tag == "action:zen")
            {
                _zenActive = !_zenActive;
                UpdateLayoutColumns(_contextVisible);
            }
            else if (tag == "action:inspector")
            {
                _contextVisible = !_contextVisible;
                UpdateLayoutColumns(_contextVisible);
            }
            else if (tag == "action:diag")
            {
                NavigateToSection("diagnostics", true);
                await RunDiagnosticsAsync();
            }
            else if (tag == "action:save")
            {
                await SaveActiveTabAsync();
            }
            else if (tag == "action:format")
            {
                NavigateToSection("code", false);
                OnFormatCodeClick(null, null);
            }
            else if (tag == "action:symbols")
            {
                NavigateToSection("code", false);
                OnToggleSymbolsClick(null, null);
            }
            else if (tag == "action:export")
            {
                OnExportZipClick(null, null);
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
                UpdateLayoutColumns(_contextVisible);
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
                if (FindReplaceBar.Visibility == Visibility.Visible)
                {
                    FindReplaceBar.Visibility = Visibility.Collapsed;
                    e.Handled = true;
                    return;
                }
                if (_zenActive)
                {
                    _zenActive = false;
                    UpdateLayoutColumns(_contextVisible);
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
                UpdateLayoutColumns(_contextVisible);
                e.Handled = true;
                return;
            }
            if ((ctrl && e.Key == VirtualKey.B) || (e.Key == VirtualKey.GamepadView && !inTextInput))
            {
                _navRailVisible = !_navRailVisible;
                UpdateLayoutColumns(_contextVisible);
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
                int idx = Array.IndexOf(SectionOrder, _activeSection);
                if (idx < 0) idx = 0;
                int next = e.Key == VirtualKey.GamepadRightShoulder
                    ? (idx + 1) % SectionOrder.Length
                    : (idx - 1 + SectionOrder.Length) % SectionOrder.Length;
                NavigateToSection(SectionOrder[next], true);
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
            NavigateToSection("diagnostics", true);
        }

        // ---- 01. AI-FIRST CONVERSATIONAL WORKSPACE & PROGRESSIVE DRAWER ----

        private void SetConversationActiveState(bool active)
        {
            _conversationActive = active;

            HeroWelcomePanel.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
            StarterIntentsPanel.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
            SessionHeaderBar.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            ConversationWell.Visibility = active ? Visibility.Visible : Visibility.Collapsed;

            HeroTopSpacerRow.Height = active ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            ConversationFeedRow.Height = active ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            HeroBottomSpacerRow.Height = active ? new GridLength(0) : new GridLength(1, GridUnitType.Star);

            ComposerAnchorStack.HorizontalAlignment = active ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
            ComposerAnchorStack.Width = active ? double.NaN : 820;
            HomePromptBox.MinHeight = active ? 58 : 88;
            HomePromptBox.FontSize = active ? 15 : 16;

            bool showDrawer = active && _toolsDrawerOpen;
            ProgressiveDrawer.Visibility = showDrawer ? Visibility.Visible : Visibility.Collapsed;
            ProgressiveDrawerCol.Width = showDrawer ? new GridLength(368) : new GridLength(0);
            ToggleToolsDrawerBtn.Content = showDrawer ? Loc("Masquer outils", "Hide tools") : Loc("Outils ▸", "Tools ▸");

            PresetBezel.Visibility = (_activeSection != "home" || active || _navRailVisible) ? Visibility.Visible : Visibility.Collapsed;

            if (active)
            {
                CompositionEffects.AnimateEntrance(ConversationWell, _settings.ReducedMotion, 8f, 150);
                if (showDrawer)
                {
                    CompositionEffects.AnimateEntrance(ProgressiveDrawer, _settings.ReducedMotion, 10f, 170);
                }
            }
        }

        private void OnToggleToolsDrawerClick(object sender, RoutedEventArgs e)
        {
            _toolsDrawerOpen = !_toolsDrawerOpen;
            SetConversationActiveState(_conversationActive);
        }

        private void OnNewConversationClick(object sender, RoutedEventArgs e)
        {
            if (_geminiCts != null && !_geminiCts.IsCancellationRequested)
            {
                _geminiCts.Cancel();
            }
            ConversationFeedPanel.Children.Clear();
            _sessionTokensTotal = 0;
            SessionTokensText.Text = "0 tok";
            SessionTaskMetaText.Text = Loc("Prêt", "Ready");
            _lastProposedCode = null;
            AiDiffReviewPanel.Visibility = Visibility.Collapsed;
            AiDiffWell.Visibility = Visibility.Collapsed;
            AiApplyProposalBtn.Visibility = Visibility.Collapsed;
            AiDiffTitleText.Text = Loc("Aucune proposition de code dans cette session.", "No code proposals in this session.");
            HomePromptBox.Text = string.Empty;
            SetConversationActiveState(false);
            HomePromptBox.Focus(FocusState.Programmatic);
        }

        private void OnDrawerTabClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            if (btn != null && btn.Tag is string)
            {
                SwitchDrawerTab((string)btn.Tag);
            }
        }

        private void SwitchDrawerTab(string tab)
        {
            _activeDrawerTab = tab;
            DrawerDiffPanel.Visibility = tab == "diff" ? Visibility.Visible : Visibility.Collapsed;
            DrawerProjectPanel.Visibility = tab == "project" ? Visibility.Visible : Visibility.Collapsed;
            DrawerTermPanel.Visibility = tab == "terminal" ? Visibility.Visible : Visibility.Collapsed;
            DrawerActivityPanel.Visibility = tab == "activity" ? Visibility.Visible : Visibility.Collapsed;

            Brush accent = (Brush)Application.Current.Resources["XenonAccentBlueBrush"];
            Brush primary = (Brush)Application.Current.Resources["XenonTextPrimaryBrush"];
            Brush secondary = (Brush)Application.Current.Resources["XenonTextSecondaryBrush"];
            Brush elevated = (Brush)Application.Current.Resources["XenonBgElevatedBrush"];
            Brush transparent = new SolidColorBrush(Colors.Transparent);

            Button[] tabs = { DrawerTabDiffBtn, DrawerTabProjectBtn, DrawerTabTermBtn, DrawerTabActivityBtn };
            for (int i = 0; i < tabs.Length; i++)
            {
                Button b = tabs[i];
                bool on = string.Equals(b.Tag as string, tab, StringComparison.OrdinalIgnoreCase);
                b.Background = on ? elevated : transparent;
                b.BorderBrush = on ? accent : transparent;
                b.Foreground = on ? primary : secondary;
            }
        }

        private async void OnDrawerFileItemClick(object sender, ItemClickEventArgs e)
        {
            WorkspaceFileEntry entry = e.ClickedItem as WorkspaceFileEntry;
            if (entry == null || entry.IsDirectory) return;
            await OpenFileInEditorAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, entry.RelativePath, true);
        }

        private async void OnDrawerTerminalKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                await RunDrawerTerminalAsync();
            }
        }

        private async void OnDrawerTerminalRunClick(object sender, RoutedEventArgs e)
        {
            await RunDrawerTerminalAsync();
        }

        private async Task RunDrawerTerminalAsync()
        {
            string cmd = DrawerTerminalInput.Text;
            if (string.IsNullOrWhiteSpace(cmd)) return;
            DrawerTerminalInput.Text = string.Empty;

            List<TaskViewModel> tasks = XenonCoreBridge.ListTasks();
            string stateJson = await WorkspaceService.BuildTerminalStateJsonAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, _terminalCwd, tasks);
            TerminalExecResult res = XenonCoreBridge.ExecuteTerminalWithState(cmd, stateJson);

            if (res.Action == "clear")
            {
                DrawerTerminalOutput.Text = string.Empty;
                return;
            }
            string formatted = "$ " + cmd + "\n" + (string.IsNullOrEmpty(res.Output) ? "OK" : res.Output);
            DrawerTerminalOutput.Text = string.IsNullOrEmpty(DrawerTerminalOutput.Text) || DrawerTerminalOutput.Text.StartsWith("ls, pwd", StringComparison.Ordinal)
                ? formatted
                : DrawerTerminalOutput.Text + "\n\n" + formatted;
        }

        private void UpdateComposerChips()
        {
            if (string.IsNullOrEmpty(_settings.SelectedGeminiModel))
            {
                ComposerModelBtn.Content = Loc("Configurer Gemini →", "Configure Gemini →");
            }
            else
            {
                ComposerModelBtn.Content = _settings.SelectedGeminiModel.Replace("models/", string.Empty);
            }

            string posture = _settings.PermissionPosture ?? "ask";
            if (posture == "session")
            {
                ComposerPermBtn.Content = Loc("Perm. : Session", "Perm.: Session");
                ComposerPermBtn.BorderBrush = (Brush)Application.Current.Resources["XenonWarningBrush"];
            }
            else if (posture == "readonly")
            {
                ComposerPermBtn.Content = Loc("Perm. : Lecture seule", "Perm.: Read-only");
                ComposerPermBtn.BorderBrush = (Brush)Application.Current.Resources["XenonSuccessBrush"];
            }
            else
            {
                ComposerPermBtn.Content = Loc("Perm. : Demander", "Perm.: Ask");
                ComposerPermBtn.BorderBrush = (Brush)Application.Current.Resources["XenonBorderSubtleBrush"];
            }

            if (_attachContextEnabled && _activeTab != null)
            {
                ComposerContextBtn.Content = "★ " + _activeTab.DisplayName;
                ComposerContextBtn.BorderBrush = (Brush)Application.Current.Resources["XenonAccentBlueBrush"];
            }
            else if (_attachContextEnabled)
            {
                ComposerContextBtn.Content = Loc("Contexte : Projet", "Context: Project");
                ComposerContextBtn.BorderBrush = (Brush)Application.Current.Resources["XenonAccentBlueBrush"];
            }
            else
            {
                ComposerContextBtn.Content = Loc("Contexte : Aucun", "Context: None");
                ComposerContextBtn.BorderBrush = (Brush)Application.Current.Resources["XenonBorderSubtleBrush"];
            }

            AgentProfileView selAgent = ComposerAgentCombo.SelectedItem as AgentProfileView;
            SessionAgentBadge.Text = selAgent != null ? selAgent.DisplayName : (_settings.SelectedAgentId ?? "main");
        }

        private async void OnComposerAgentSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressComposerAgentChanged) return;
            AgentProfileView agent = ComposerAgentCombo.SelectedItem as AgentProfileView;
            if (agent == null) return;
            _settings.SelectedAgentId = agent.Id;
            await SettingsService.SaveAsync(_settings);
            UpdateComposerChips();
        }

        private async void OnComposerModelClick(object sender, RoutedEventArgs e)
        {
            if (_discoveredModels == null || _discoveredModels.Count == 0)
            {
                NavigateToSection("ai", true);
                return;
            }
            int idx = _discoveredModels.FindIndex(m => string.Equals(m.Name, _settings.SelectedGeminiModel, StringComparison.OrdinalIgnoreCase));
            int next = (idx + 1) % _discoveredModels.Count;
            _settings.SelectedGeminiModel = _discoveredModels[next].Name;
            await SettingsService.SaveAsync(_settings);
            await RefreshGeminiStatusBadgeAsync();
            UpdateComposerChips();
        }

        private async void OnCyclePermissionPostureClick(object sender, RoutedEventArgs e)
        {
            string current = _settings.PermissionPosture ?? "ask";
            string next;
            if (current == "ask") next = "session";
            else if (current == "session") next = "readonly";
            else next = "ask";

            _settings.PermissionPosture = next;
            if (next == "session")
            {
                XenonCoreBridge.DecidePermission("modify_file", "allow_session");
            }
            else if (next == "readonly")
            {
                XenonCoreBridge.DecidePermission("modify_file", "deny");
                XenonCoreBridge.DecidePermission("delete_file", "deny");
            }
            else
            {
                XenonCoreBridge.DecidePermission("modify_file", "deny");
            }
            await PersistOrchestrationAsync();
            await SettingsService.SaveAsync(_settings);
            UpdateComposerChips();
        }

        private void OnToggleAttachContextClick(object sender, RoutedEventArgs e)
        {
            _attachContextEnabled = !_attachContextEnabled;
            UpdateComposerChips();
        }

        private void OnComposerTemplateSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressTemplateChanged) return;
            PromptTemplateView tpl = HomePromptTemplateCombo.SelectedItem as PromptTemplateView;
            if (tpl == null) return;
            Dictionary<string, string> vars = new Dictionary<string, string>
            {
                { "project", _settings.ActiveProjectName ?? "XENON-Starter" },
                { "file", _activeTab != null ? _activeTab.RelativePath : "README.md" },
                { "language", _activeTab != null ? _activeTab.Language : "rust" }
            };
            string rendered = XenonCoreBridge.RenderPrompt(tpl.Id, vars);
            HomePromptBox.Text = string.IsNullOrEmpty(rendered) ? tpl.Template : rendered;
            HomePromptBox.Focus(FocusState.Programmatic);
        }

        private void OnStarterIntentClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            string intent = btn != null ? btn.Tag as string : string.Empty;
            if (intent == "explore")
            {
                HomePromptBox.Text = Loc(
                    "Explore l'architecture du projet « " + _settings.ActiveProjectName + " » et propose les prochaines étapes prioritaires.",
                    "Explore the architecture of project '" + _settings.ActiveProjectName + "' and propose the top next steps.");
                HomePromptBox.Focus(FocusState.Programmatic);
            }
            else if (intent == "review")
            {
                _attachContextEnabled = true;
                UpdateComposerChips();
                HomePromptBox.Text = _activeTab != null
                    ? Loc("Analyse ce fichier, détecte les risques potentiels et propose une amélioration propre.", "Review this file, spot potential risks, and propose a clean improvement.")
                    : Loc("Ouvrez un fichier dans Code Studio puis demandez une revue de code.", "Open a file in Code Studio then request a code review.");
                HomePromptBox.Focus(FocusState.Programmatic);
            }
            else if (intent == "code")
            {
                NavigateToSection("code", true);
            }
            else if (intent == "terminal")
            {
                NavigateToSection("terminal", true);
            }
        }

        private async Task RefreshPromptTemplatesAsync()
        {
            _suppressTemplateChanged = true;
            try
            {
                HomePromptTemplateCombo.ItemsSource = XenonCoreBridge.ListPrompts();
                HomePromptTemplateCombo.SelectedIndex = -1;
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

        private void AppendConversationTurn(string roleLabel, string meta, string text, bool isUser, out TextBlock bodyOut, out TextBlock metaOut)
        {
            Brush accent = (Brush)Application.Current.Resources["XenonAccentBlueBrush"];
            Brush violet = (Brush)Application.Current.Resources["XenonAccentVioletBrush"];
            Brush primary = (Brush)Application.Current.Resources["XenonTextPrimaryBrush"];
            Brush subtle = (Brush)Application.Current.Resources["XenonBorderSubtleBrush"];
            Brush userBg = (Brush)Application.Current.Resources["XenonAnodizedPanelBrush"];
            Brush aiBg = new SolidColorBrush(Colors.Transparent);

            Border card = new Border
            {
                Background = isUser ? userBg : aiBg,
                BorderBrush = isUser ? accent : subtle,
                BorderThickness = isUser ? new Thickness(2, 0, 0, 0) : new Thickness(0, 0, 0, 1),
                CornerRadius = isUser ? new CornerRadius(6) : new CornerRadius(0),
                Padding = new Thickness(12, 10, 12, 10)
            };

            StackPanel stack = new StackPanel { Spacing = 6 };
            Grid header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock who = new TextBlock
            {
                Text = roleLabel,
                FontFamily = (FontFamily)Application.Current.Resources["XenonMonoFont"],
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = isUser ? accent : violet
            };
            Grid.SetColumn(who, 0);

            TextBlock metaBlock = new TextBlock
            {
                Text = meta ?? string.Empty,
                FontFamily = (FontFamily)Application.Current.Resources["XenonMonoFont"],
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["XenonTextMutedBrush"]
            };
            Grid.SetColumn(metaBlock, 1);

            header.Children.Add(who);
            header.Children.Add(metaBlock);

            TextBlock body = new TextBlock
            {
                Text = text ?? string.Empty,
                FontSize = 15,
                LineHeight = 22,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Foreground = primary
            };

            stack.Children.Add(header);
            stack.Children.Add(body);
            card.Child = stack;

            ConversationFeedPanel.Children.Add(card);
            HomeChatScroll.UpdateLayout();
            HomeChatScroll.ChangeView(null, HomeChatScroll.ScrollableHeight, null);

            bodyOut = body;
            metaOut = metaBlock;
        }

        private async Task SendGeminiPromptAsync()
        {
            string prompt = HomePromptBox.Text;
            if (string.IsNullOrWhiteSpace(prompt)) return;

            string model = _settings.SelectedGeminiModel;
            if (string.IsNullOrWhiteSpace(model))
            {
                if (!_conversationActive) SetConversationActiveState(true);
                TextBlock bErr, mErr;
                AppendConversationTurn("XENON", Loc("Configuration requise", "Setup required"),
                    Loc("Aucune clé ou modèle Gemini configuré. Ouvrez « Fournisseurs IA » (ou cliquez « Configurer Gemini → ») pour découvrir les modèles disponibles.", "No Gemini key or model configured yet. Open 'AI Providers' (or click 'Configure Gemini →') to discover available models."),
                    false, out bErr, out mErr);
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

            GeminiChatRequest req = new GeminiChatRequest
            {
                Model = model,
                Prompt = prompt,
                SystemInstruction = sysInstruction,
                AgentId = agentId,
                Temperature = _settings.GeminiTemperature,
                MaxOutputTokens = _settings.GeminiMaxOutputTokens,
                UserApprovedContextDisclosure = false
            };

            if (_attachContextEnabled && _activeTab != null)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(_activeTab.Content ?? string.Empty);
                req.AttachedFiles.Add(new GeminiFileContextItem
                {
                    RelativePath = _activeTab.RelativePath,
                    Content = _activeTab.Content ?? string.Empty,
                    ByteSize = bytes.Length
                });

                string summary = GeminiChatService.BuildDisclosureSummary(model, req.AttachedFiles);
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

            // Transition smoothly into State 1 Active Conversation + Progressive Tool Drawer!
            if (!_conversationActive)
            {
                SetConversationActiveState(true);
            }

            HomePromptBox.Text = string.Empty;
            TextBlock userBody, userMeta;
            AppendConversationTurn(Loc("VOUS", "YOU"), DateTime.Now.ToString("HH:mm"), prompt, true, out userBody, out userMeta);
            AppendConversationTurn(agentLabel + " · " + model.Replace("models/", string.Empty), Loc("en cours...", "running..."), string.Empty, false, out _activeStreamTextBlock, out _activeStreamMetaBlock);

            // Real Rust OrchestrationEngine task tracking (updates top-bar pills & DAG canvas!).
            string taskTitle = prompt.Length > 42 ? prompt.Substring(0, 41) + "…" : prompt;
            CoreCallResult createRes = XenonCoreBridge.CreateTask(taskTitle, prompt, agentId, null, 2);
            string createdTaskId = ExtractCreatedTaskId(createRes.RawJson);
            if (!string.IsNullOrEmpty(createdTaskId))
            {
                XenonCoreBridge.TransitionTask(createdTaskId, "running");
            }
            SessionTaskMetaText.Text = Loc("Agent actif : ", "Running agent: ") + agentLabel;
            RebuildAgentPills(XenonCoreBridge.ListAgents());

            _geminiCts = new CancellationTokenSource();
            HomeSendBtn.IsEnabled = false;
            HomeCancelBtn.Visibility = Visibility.Visible;
            _lastProposedCode = null;
            BeginBusy(Loc("Gemini en cours...", "Gemini running..."));
            SetHorizonState("ai", Loc("Gemini en cours...", "Gemini running..."));

            try
            {
                GeminiChatResult result;
                if (_settings.GeminiStreamingEnabled)
                {
                    StringBuilder streamBuf = new StringBuilder();
                    result = await GeminiChatService.StreamGenerateAsync(
                        req,
                        delta =>
                        {
                            var _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                            {
                                streamBuf.Append(delta);
                                if (_activeStreamTextBlock != null)
                                {
                                    _activeStreamTextBlock.Text = streamBuf.ToString();
                                    HomeChatScroll.ChangeView(null, HomeChatScroll.ScrollableHeight, null);
                                }
                            });
                        },
                        _geminiCts.Token);
                }
                else
                {
                    result = await GeminiChatService.GenerateAsync(req, _geminiCts.Token);
                    if (_activeStreamTextBlock != null && !string.IsNullOrEmpty(result.ResponseText))
                    {
                        _activeStreamTextBlock.Text = result.ResponseText;
                    }
                }

                if (result.Ok)
                {
                    _sessionTokensTotal += result.TotalTokenCount;
                    SessionTokensText.Text = _sessionTokensTotal + " tok";
                    SessionTaskMetaText.Text = Loc("Terminé · ", "Completed · ") + result.ElapsedMs + " ms";
                    if (_activeStreamMetaBlock != null)
                    {
                        _activeStreamMetaBlock.Text = string.Format("OK · {0} ms · {1} tok", result.ElapsedMs, result.TotalTokenCount);
                    }
                    if (!string.IsNullOrEmpty(createdTaskId))
                    {
                        XenonCoreBridge.TransitionTask(createdTaskId, "completed", null, result.TotalTokenCount + " tok");
                    }
                    await ActivityService.RecordAsync("ai", "ok", "Gemini OK", model + " (" + result.TotalTokenCount + " tok)", "home");

                    string proposed = DiffCodeExtractor.ExtractFirstCodeBlock(result.ResponseText);
                    if (!string.IsNullOrEmpty(proposed))
                    {
                        _lastProposedCode = proposed;
                        AiDiffTitleText.Text = _activeTab != null
                            ? Loc("Code proposé → ", "Proposed code → ") + _activeTab.RelativePath
                            : Loc("Code proposé (ouvrez un fichier pour comparer)", "Proposed code (open a file to diff)");
                        AiDiffReviewPanel.Visibility = Visibility.Visible;
                        _toolsDrawerOpen = true;
                        SetConversationActiveState(true);
                        SwitchDrawerTab("diff");
                    }
                }
                else if (result.Cancelled)
                {
                    SessionTaskMetaText.Text = Loc("Annulé", "Cancelled");
                    if (_activeStreamMetaBlock != null) _activeStreamMetaBlock.Text = Loc("Annulé", "Cancelled");
                    if (!string.IsNullOrEmpty(createdTaskId))
                    {
                        XenonCoreBridge.TransitionTask(createdTaskId, "cancelled");
                    }
                }
                else
                {
                    SessionTaskMetaText.Text = Loc("Erreur", "Error");
                    if (_activeStreamMetaBlock != null) _activeStreamMetaBlock.Text = Loc("Erreur", "Error");
                    if (_activeStreamTextBlock != null && string.IsNullOrEmpty(_activeStreamTextBlock.Text))
                    {
                        _activeStreamTextBlock.Text = result.ErrorMessage;
                    }
                    if (!string.IsNullOrEmpty(createdTaskId))
                    {
                        XenonCoreBridge.TransitionTask(createdTaskId, "failed", result.ErrorMessage);
                    }
                    await ActivityService.RecordAsync("ai", "error", "Erreur Gemini", result.ErrorMessage, "ai");
                }
                await RefreshAgentsViewAsync();
                await RefreshGeminiHistoryAsync();
            }
            finally
            {
                HomeSendBtn.IsEnabled = true;
                HomeCancelBtn.Visibility = Visibility.Collapsed;
                _activeStreamTextBlock = null;
                _activeStreamMetaBlock = null;
                EndBusy();
                _geminiCts.Dispose();
                _geminiCts = null;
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
                AiDiffTitleText.Text = string.Format(
                    "{0}  (+{1} -{2})",
                    _activeTab.RelativePath,
                    diff.Added,
                    diff.Removed);
                DiffCodeExtractor.RenderColorizedUnifiedDiff(AiDiffRichOutput, diff.Unified);
                AiDiffWell.Visibility = Visibility.Visible;
                AiApplyProposalBtn.Visibility = Visibility.Visible;
            }
        }

        private async void OnAiApplyProposalClick(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null || _lastProposedCode == null) return;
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

        private async Task RefreshQuickAccessListsAsync()
        {
            HeroQuickRefsPanel.Children.Clear();
            List<WorkspaceFileRef> favs = await WorkspaceService.ListFavoritesAsync();
            List<WorkspaceFileRef> recents = await WorkspaceService.ListRecentFilesAsync();
            List<WorkspaceFileRef> merged = favs.Concat(recents)
                .GroupBy(x => x.WorkspaceId + "/" + x.ProjectName + "/" + x.RelativePath)
                .Select(g => g.First())
                .Take(3)
                .ToList();

            for (int i = 0; i < merged.Count; i++)
            {
                WorkspaceFileRef fref = merged[i];
                Button chip = new Button
                {
                    Content = "↗ " + fref.ProjectName + " / " + fref.RelativePath,
                    Style = (Style)Application.Current.Resources["XenonComposerChipStyle"],
                    FontSize = 12,
                    Tag = fref
                };
                chip.Click += async (s, args) =>
                {
                    WorkspaceFileRef target = ((Button)s).Tag as WorkspaceFileRef;
                    if (target != null)
                    {
                        await OpenFileInEditorAsync(target.WorkspaceId, target.ProjectName, target.RelativePath, true);
                    }
                };
                HeroQuickRefsPanel.Children.Add(chip);
            }
        }

        // ---- 02. WORKSPACES & CHECKPOINTS / DIFF ----

        private void ApplyActiveWorkspaceHeader()
        {
            ActiveProjectHeader.Text = _settings.ActiveWorkspaceId + " / " + _settings.ActiveProjectName;
            _terminalCwd = "/workspaces/" + _settings.ActiveWorkspaceId + "/" + _settings.ActiveProjectName;
            TerminalCwdText.Text = _terminalCwd;
            UpdateContextualInspector();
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
            DrawerFilesList.ItemsSource = files;
        }

        private async Task RefreshCheckpointsListAsync()
        {
            CheckpointListView.ItemsSource = await WorkspaceService.ListCheckpointsAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
        }

        private void OnFileExplorerSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_activeSection == "workspace")
            {
                UpdateContextualInspector();
            }
        }

        private async void OnRefreshWorkspaceClick(object sender, RoutedEventArgs e)
        {
            await RefreshWorkspaceListsAsync();
            await RefreshQuickAccessListsAsync();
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
                await ActivityService.RecordAsync("workspace", "ok", "Projet créé", _settings.ActiveProjectName, "workspace");
                await RefreshTelemetryStripAsync();
                WorkspaceStatusText.Text = Loc("Projet créé : ", "Project created: ") + _settings.ActiveProjectName;
            }
        }

        private async void OnDeleteProjectClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_settings.ActiveProjectName)) return;
            ContentDialog confirm = new ContentDialog
            {
                Title = Loc("Supprimer le projet ?", "Delete project?"),
                Content = _settings.ActiveWorkspaceId + " / " + _settings.ActiveProjectName,
                PrimaryButtonText = Loc("Supprimer", "Delete"),
                CloseButtonText = Loc("Annuler", "Cancel")
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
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
            await RefreshQuickAccessListsAsync();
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
            WorkspaceOpResult res = await WorkspaceService.MoveOrRenameEntryAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, entry.RelativePath, dest);
            WorkspaceStatusText.Text = res.Message;
            if (res.Ok)
            {
                NewEntryPathBox.Text = string.Empty;
                await RefreshFilesListAsync();
                await RefreshCheckpointsListAsync();
                await RefreshQuickAccessListsAsync();
            }
        }

        private async void OnDeleteSelectedEntryClick(object sender, RoutedEventArgs e)
        {
            WorkspaceFileEntry entry = FileExplorerList.SelectedItem as WorkspaceFileEntry;
            if (entry == null) return;
            ContentDialog confirm = new ContentDialog
            {
                Title = Loc("Supprimer cet élément ?", "Delete item?"),
                Content = entry.RelativePath + Loc(" (checkpoint créé avant suppression pour les fichiers)", " (checkpoint created before file deletion)"),
                PrimaryButtonText = Loc("Supprimer", "Delete"),
                CloseButtonText = Loc("Annuler", "Cancel")
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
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
            BeginBusy("Export ZIP...");
            try
            {
                string msg = await PortabilityService.ExportProjectAsZipAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
                WorkspaceStatusText.Text = msg;
                await ActivityService.RecordAsync("backup", "ok", "Export ZIP", msg, "workspace");
            }
            finally
            {
                EndBusy();
            }
        }

        private async void OnImportZipClick(object sender, RoutedEventArgs e)
        {
            BeginBusy("Import ZIP...");
            try
            {
                string msg = await PortabilityService.ImportLatestExportOrUsbZipAsync(_settings.ActiveWorkspaceId);
                WorkspaceStatusText.Text = msg;
                await RefreshWorkspaceListsAsync();
                await RefreshTelemetryStripAsync();
                await ActivityService.RecordAsync("backup", "info", "Import ZIP", msg, "workspace");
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
                await ActivityService.RecordAsync("backup", "ok", "Checkpoint restauré", res.Message, "workspace");
                if (_activeTab != null && string.Equals(_activeTab.RelativePath, ck.RelativePath, StringComparison.OrdinalIgnoreCase))
                {
                    await OpenFileInEditorAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, ck.RelativePath, false);
                }
            }
        }

        // ---- 03. CODE STUDIO ----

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
            await RefreshQuickAccessListsAsync();
            UpdateContextualInspector();
            if (switchView) NavigateToSection("code", true);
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
            Brush accent = (Brush)Application.Current.Resources["XenonAccentBlueBrush"];
            Brush subtle = (Brush)Application.Current.Resources["XenonBorderSubtleBrush"];
            Brush primary = (Brush)Application.Current.Resources["XenonTextPrimaryBrush"];
            Brush secondary = (Brush)Application.Current.Resources["XenonTextSecondaryBrush"];

            for (int i = 0; i < _tabs.Count; i++)
            {
                EditorTabState tab = _tabs[i];
                bool isActive = tab == _activeTab;
                StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0 };
                Button selectBtn = new Button
                {
                    Content = (tab.IsDirty ? "● " : string.Empty) + tab.DisplayName,
                    Style = (Style)Application.Current.Resources["XenonTabButtonStyle"],
                    BorderBrush = isActive ? accent : subtle,
                    Foreground = isActive ? primary : secondary,
                    Tag = tab
                };
                selectBtn.Click += (s, args) =>
                {
                    _activeTab = (EditorTabState)((Button)s).Tag;
                    LoadActiveTabIntoEditor();
                    RebuildEditorTabsStrip();
                    UpdateContextualInspector();
                };

                Button closeBtn = new Button
                {
                    Content = "×",
                    Style = (Style)Application.Current.Resources["XenonTabButtonStyle"],
                    Padding = new Thickness(8, 8, 8, 8),
                    MinWidth = 36,
                    BorderBrush = isActive ? accent : subtle,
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
            UpdateContextualInspector();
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
            if (_activeSection == "code") UpdateContextualInspector();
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
            all.CharacterFormat.ForegroundColor = (Color)Application.Current.Resources["XenonTextPrimaryColor"];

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
                case "keyword": return (Color)Application.Current.Resources["SyntaxKeywordColor"];
                case "type": return (Color)Application.Current.Resources["SyntaxTypeColor"];
                case "string_literal": return (Color)Application.Current.Resources["SyntaxStringColor"];
                case "comment": return (Color)Application.Current.Resources["SyntaxCommentColor"];
                case "number": return (Color)Application.Current.Resources["SyntaxNumberColor"];
                case "punctuation": return (Color)Application.Current.Resources["SyntaxPunctuationColor"];
                default: return (Color)Application.Current.Resources["XenonTextPrimaryColor"];
            }
        }

        private async void OnSaveFileClick(object sender, RoutedEventArgs e)
        {
            await SaveActiveTabAsync();
        }

        private async Task SaveActiveTabAsync()
        {
            if (_activeTab == null) return;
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
                UpdateContextualInspector();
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

        // ---- 04. AGENTS & VISUAL TASK DAG CANVAS (Blender Node Editor pattern) ----

        private async Task RefreshAgentsViewAsync()
        {
            List<AgentProfileView> agents = XenonCoreBridge.ListAgents();
            AgentsListView.ItemsSource = agents;
            RebuildAgentPills(agents);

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
            UpdateComposerChips();

            List<TaskViewModel> tasks = XenonCoreBridge.ListTasks();
            TasksListView.ItemsSource = tasks;
            RebuildTaskGraphCanvas(tasks);

            CoreCallResult graph = XenonCoreBridge.GetTaskGraph();
            TaskGraphText.Text = graph.Ok ? graph.RawJson : string.Empty;

            CommsListView.ItemsSource = XenonCoreBridge.GetCommsSummary(null, 25);
            await PersistOrchestrationAsync();
            await RefreshTelemetryStripAsync();
        }

        private void OnTaskSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_activeSection == "agents")
            {
                UpdateContextualInspector();
            }
        }

        private void RebuildTaskGraphCanvas(List<TaskViewModel> tasks)
        {
            TaskGraphCanvas.Children.Clear();
            if (tasks == null || tasks.Count == 0)
            {
                TaskGraphMetaText.Text = Loc("0 nœud — créez une tâche pour voir le graphe", "0 nodes — create a task to render the DAG");
                TextBlock empty = new TextBlock
                {
                    Text = Loc("Aucune tâche dans le graphe. Utilisez « Ajouter la tâche » ci-dessous.", "No tasks in the graph yet. Use 'Add task' below."),
                    FontFamily = (FontFamily)Application.Current.Resources["XenonMonoFont"],
                    FontSize = 12,
                    Foreground = (Brush)Application.Current.Resources["XenonTextMutedBrush"]
                };
                Canvas.SetLeft(empty, 20);
                Canvas.SetTop(empty, 72);
                TaskGraphCanvas.Children.Add(empty);
                TaskGraphCanvas.Width = 600;
                TaskGraphCanvas.Height = 180;
                return;
            }

            Dictionary<string, TaskViewModel> byId = new Dictionary<string, TaskViewModel>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tasks.Count; i++)
            {
                byId[tasks[i].Id] = tasks[i];
            }

            Dictionary<string, int> layerMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tasks.Count; i++)
            {
                ComputeTaskLayer(tasks[i].Id, byId, layerMap, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            }

            const double nodeW = 192;
            const double nodeH = 60;
            const double colStep = 236;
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

            Brush blue = (Brush)Application.Current.Resources["XenonAccentBlueBrush"];
            Brush green = (Brush)Application.Current.Resources["XenonSuccessBrush"];
            Brush amber = (Brush)Application.Current.Resources["XenonWarningBrush"];
            Brush red = (Brush)Application.Current.Resources["XenonDangerBrush"];
            Brush muted = (Brush)Application.Current.Resources["XenonTextMutedBrush"];
            Brush panelBg = (Brush)Application.Current.Resources["XenonAnodizedPanelBrush"];
            Brush rimBrush = (Brush)Application.Current.Resources["XenonSpecularBorderBrush"];
            Brush textPrimary = (Brush)Application.Current.Resources["XenonTextPrimaryBrush"];
            Brush textSecondary = (Brush)Application.Current.Resources["XenonTextSecondaryBrush"];

            // Draw stepped orthogonal signal wires first so nodes sit above wires.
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

                    Brush wireColor = muted;
                    if (string.Equals(src.Status, "completed", StringComparison.OrdinalIgnoreCase)) wireColor = blue;
                    else if (dst.IsBlocked) wireColor = amber;

                    Polyline wire = new Polyline
                    {
                        Stroke = wireColor,
                        StrokeThickness = 2,
                        Opacity = 0.85
                    };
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

            // Draw focusable hardware task node tiles.
            for (int i = 0; i < tasks.Count; i++)
            {
                TaskViewModel t = tasks[i];
                Windows.Foundation.Point pos = nodePositions[t.Id];

                Brush led = muted;
                if (string.Equals(t.Status, "completed", StringComparison.OrdinalIgnoreCase)) led = green;
                else if (string.Equals(t.Status, "running", StringComparison.OrdinalIgnoreCase)) led = blue;
                else if (string.Equals(t.Status, "failed", StringComparison.OrdinalIgnoreCase)) led = red;
                else if (t.IsBlocked) led = amber;

                StackPanel content = new StackPanel { Spacing = 3 };
                StackPanel topRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                topRow.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = led, VerticalAlignment = VerticalAlignment.Center });
                topRow.Children.Add(new TextBlock
                {
                    Text = t.Id + " · " + t.AssignedAgent,
                    FontFamily = (FontFamily)Application.Current.Resources["XenonMonoFont"],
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
                    BorderBrush = t.IsBlocked ? amber : (string.Equals(t.Status, "running", StringComparison.OrdinalIgnoreCase) ? blue : rimBrush),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Content = content,
                    Tag = t
                };
                nodeBtn.Click += (s, args) =>
                {
                    TaskViewModel clicked = ((Button)s).Tag as TaskViewModel;
                    if (clicked != null)
                    {
                        TasksListView.SelectedItem = clicked;
                        UpdateContextualInspector();
                    }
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
            if (!visiting.Add(id)) return 0; // Cycle safeguard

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

        private void RebuildAgentPills(List<AgentProfileView> agents)
        {
            AgentPillsPanel.Children.Clear();
            Brush accent = (Brush)Application.Current.Resources["XenonAccentBlueBrush"];
            Brush muted = (Brush)Application.Current.Resources["XenonTextMutedBrush"];
            Brush secondary = (Brush)Application.Current.Resources["XenonTextSecondaryBrush"];

            for (int i = 0; i < Math.Min(agents.Count, 8); i++)
            {
                AgentProfileView a = agents[i];
                bool working = string.Equals(a.Status, "working", StringComparison.OrdinalIgnoreCase);
                Border pill = new Border
                {
                    Style = (Style)Application.Current.Resources["XenonAgentPillStyle"],
                    BorderBrush = working ? accent : (Brush)Application.Current.Resources["XenonBorderSubtleBrush"]
                };
                TextBlock txt = new TextBlock
                {
                    Text = (working ? "● " : string.Empty) + a.PillLabel,
                    FontSize = 11,
                    Foreground = working ? accent : (i == 0 ? secondary : muted)
                };
                pill.Child = txt;
                AgentPillsPanel.Children.Add(pill);
            }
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

        // ---- 05. TERMINAL ----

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
                    Style = (Style)Application.Current.Resources["XenonGhostButtonStyle"],
                    Padding = new Thickness(10, 4, 10, 4),
                    MinHeight = 36,
                    FontSize = 12,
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

            AppendTerminalPlainLine("xenon:" + _terminalCwd + "$ " + line, "accent");

            if (res.Action == "mkdir" && !string.IsNullOrEmpty(res.TargetPath))
            {
                await WorkspaceService.CreateFolderAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, res.TargetPath);
                await RefreshFilesListAsync();
            }
            else if (res.Action == "touch" && !string.IsNullOrEmpty(res.TargetPath))
            {
                await WorkspaceService.WriteFileAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, res.TargetPath, string.Empty, false);
                await RefreshFilesListAsync();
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
            if (_activeSection == "terminal") UpdateContextualInspector();
        }

        private void AppendTerminalPlainLine(string text, string tone)
        {
            Paragraph p = new Paragraph();
            Run r = new Run { Text = text, Foreground = ResolveTerminalToneBrush(tone) };
            p.Inlines.Add(r);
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
                case "accent": return (Brush)Application.Current.Resources["XenonAccentBlueBrush"];
                case "muted": return (Brush)Application.Current.Resources["XenonTextMutedBrush"];
                case "secondary": return (Brush)Application.Current.Resources["XenonTextSecondaryBrush"];
                case "danger": return (Brush)Application.Current.Resources["XenonDangerBrush"];
                case "warning": return (Brush)Application.Current.Resources["XenonWarningBrush"];
                case "success": return (Brush)Application.Current.Resources["XenonSuccessBrush"];
                default: return (Brush)Application.Current.Resources["XenonTextPrimaryBrush"];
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

        // ---- 06. FOURNISSEURS IA ----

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
            BeginBusy("Découverte modèles Gemini...");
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
                UpdateComposerChips();
            }
            finally
            {
                DiscoverModelsBtn.IsEnabled = true;
                EndBusy();
            }
        }

        private async void OnGeminiModelSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            GeminiModelInfo info = GeminiModelsList.SelectedItem as GeminiModelInfo;
            if (info == null) return;
            _settings.SelectedGeminiModel = info.Name;
            await SettingsService.SaveAsync(_settings);
            await RefreshGeminiStatusBadgeAsync();
            UpdateContextualInspector();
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
            UpdateContextualInspector();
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

        // ---- 07. GITHUB ----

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
            BeginBusy("GitHub auth...");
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
            _githubCts = new CancellationTokenSource();
            GitHubApiResult<GitHubDeviceCodeInfo> code = await GitHubService.StartDeviceFlowAsync(clientId, "repo workflow read:user", _githubCts.Token);
            if (!code.Ok || code.Data == null)
            {
                GitHubDeviceCodeText.Text = code.ErrorMessage;
                return;
            }
            GitHubDeviceCodeText.Text = Loc("Ouvrez ", "Open ") + code.Data.VerificationUri + "\nCode : " + code.Data.UserCode;
            GitHubApiResult<bool> poll = await GitHubService.PollDeviceFlowTokenAsync(
                clientId,
                code.Data,
                msg => { var _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => GitHubStatusText.Text = msg); },
                _githubCts.Token);
            GitHubStatusText.Text = poll.Ok ? Loc("OAuth Device Flow réussi !", "OAuth Device Flow succeeded!") : poll.ErrorMessage;
        }

        private async void OnLoadGitHubRepoDataClick(object sender, RoutedEventArgs e)
        {
            string owner = GitHubOwnerBox.Text;
            string repo = GitHubRepoBox.Text;
            _settings.GitHubOwner = owner;
            _settings.GitHubRepo = repo;
            await SettingsService.SaveAsync(_settings);

            BeginBusy("Chargement GitHub...");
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

        // ---- 08. DEVICE PORTAL ----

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
            BeginBusy("Device Portal...");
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
            BeginBusy("Liste apps...");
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
            DevicePortalOpResult<bool> res = await DevicePortalService.LaunchOrStopAppAsync(
                PortalUrlBox.Text, PortalAllowSelfSignedCheck.IsChecked == true, true, pkg.PackageFullName, pkg.PackageRelativeId, CancellationToken.None);
            PortalStatusText.Text = res.Message;
            await RefreshPortalHistoryAsync();
        }

        private async void OnStopPortalAppClick(object sender, RoutedEventArgs e)
        {
            DevicePortalPackageInfo pkg = PortalAppsList.SelectedItem as DevicePortalPackageInfo;
            if (pkg == null) return;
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

        // ---- 09. DIAGNOSTICS & OBSERVABILITÉ ----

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
            DiagnosticsLogOutput.Text = "--- xenon_core.dll ---\n" + rust.RawJson + "\n\n--- diagnostics.log ---\n" + logText;

            SetHorizonState(rust.Ok && snap.LocalStorageOk ? "ok" : "warn", rust.Summary);
            await RefreshTelemetryStripAsync();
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

        // ---- 10. PARAMÈTRES ----

        private void ApplySettingsVisuals()
        {
            Brush accent = (Brush)Application.Current.Resources["XenonAccentBlueBrush"];
            Brush subtle = (Brush)Application.Current.Resources["XenonBorderSubtleBrush"];
            bool en = IsEn;
            LangFrBtn.BorderBrush = !en ? accent : subtle;
            LangEnBtn.BorderBrush = en ? accent : subtle;

            string density = _settings.Density ?? "TV";
            DensityTvBtn.BorderBrush = string.Equals(density, "TV", StringComparison.OrdinalIgnoreCase) ? accent : subtle;
            DensityStudioBtn.BorderBrush = string.Equals(density, "Studio", StringComparison.OrdinalIgnoreCase) ? accent : subtle;
            DensityCompactBtn.BorderBrush = string.Equals(density, "Compact", StringComparison.OrdinalIgnoreCase) ? accent : subtle;

            AcrylicToggle.IsChecked = _settings.AcrylicEnabled;
            ReducedMotionToggle.IsChecked = _settings.ReducedMotion;
            ApplyLocalizedLabels();
            UpdateLayoutColumns(_activeSection == "code" || _activeSection == "terminal" ? false : _contextVisible);
        }

        private void ApplyLocalizedLabels()
        {
            NavHomeBtn.Content = Loc("Centre IA", "AI Center");
            NavWorkspaceBtn.Content = Loc("Workspaces", "Workspaces");
            NavCodeBtn.Content = Loc("Code Studio", "Code Studio");
            NavAgentsBtn.Content = Loc("Agents", "Agents");
            NavTerminalBtn.Content = Loc("Terminal", "Terminal");
            NavAIBtn.Content = Loc("Fournisseurs IA", "AI Providers");
            NavGitHubBtn.Content = Loc("GitHub", "GitHub");
            NavPortalBtn.Content = Loc("Device Portal", "Device Portal");
            NavDiagnosticsBtn.Content = Loc("Diagnostics", "Diagnostics");
            NavSettingsBtn.Content = Loc("Paramètres", "Settings");
            NavHelpBtn.Content = Loc("Aide", "Help");

            HomeTitleText.Text = Loc("Que voulez-vous construire ?", "What would you like to build?");
            HomeSubtitleText.Text = Loc(
                "Décrivez une idée, donnez une instruction ou déléguez à un agent spécialisé.",
                "Describe an idea, give instructions, or delegate to a specialized agent.");
            StarterExploreBtn.Content = Loc("Explorer le projet", "Explore project");
            StarterReviewBtn.Content = Loc("Analyser le fichier actif", "Review active file");
            StarterCodeBtn.Content = Loc("Ouvrir Code Studio", "Open Code Studio");
            StarterTermBtn.Content = Loc("Ouvrir Terminal", "Open Terminal");
            HomeSendBtn.Content = Loc("Lancer ↵", "Run ↵");
            HomeCancelBtn.Content = Loc("Annuler", "Cancel");
            UpdateComposerChips();
            WorkspaceTitleText.Text = Loc("Workspaces & Projets", "Workspaces & Projects");
            ZenToggleBtn.Content = Loc("Zen", "Zen");
            ToggleContextBtn.Content = Loc("Inspecteur", "Inspector");
            ZenExitPill.Content = Loc("Quitter Zen [B]", "Exit Zen [B]");
            SandboxDisclosureBtn.Content = (_sandboxNoteExpanded ? "▾ " : "▸ ") + Loc("Limites sandbox Xbox", "Xbox sandbox limits");
        }

        private async void OnSetFrenchClick(object sender, RoutedEventArgs e)
        {
            _settings.Language = "fr-FR";
            SettingsService.ApplyLanguage("fr-FR");
            await SettingsService.SaveAsync(_settings);
            ApplySettingsVisuals();
            UpdateContextualInspector();
            SettingsStatusText.Text = "Langue enregistrée : Français (fr-FR).";
        }

        private async void OnSetEnglishClick(object sender, RoutedEventArgs e)
        {
            _settings.Language = "en-US";
            SettingsService.ApplyLanguage("en-US");
            await SettingsService.SaveAsync(_settings);
            ApplySettingsVisuals();
            UpdateContextualInspector();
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
            NavRail.Background = _settings.AcrylicEnabled
                ? (Brush)Application.Current.Resources["XenonPanelAcrylicBrush"]
                : (Brush)Application.Current.Resources["XenonBgPanelBrush"];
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
    }
}

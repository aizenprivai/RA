using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.System.Profile;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using XenonStudio.Xbox.Interop;
using XenonStudio.Xbox.Models;
using XenonStudio.Xbox.Services;
using XenonStudio.Xbox.Services.AI;

namespace XenonStudio.Xbox
{
    public sealed partial class MainPage : Page
    {
        private static readonly string[] PillarOrder = { "chat", "terminal", "local_ai" };

        private sealed class UnifiedModelItem
        {
            public string ProviderId { get; set; }
            public string ModelId { get; set; }
            public string DisplayLabel { get; set; }
            public bool IsLocal { get; set; }
        }

        private AppSettings _settings = new AppSettings();
        private List<ConversationSession> _sessions = new List<ConversationSession>();
        private ConversationSession _currentSession;
        private List<WorkspaceFileEntry> _projectFiles = new List<WorkspaceFileEntry>();
        private string _activeCodeViewerPath = string.Empty;
        private string _activeCodeViewerContent = string.Empty;
        private string _lastProposedCode;

        private bool _suppressUnifiedModelChanged;
        private bool _suppressRaxModelChanged;
        private bool _suppressProjectPickerChanged;
        private bool _suppressCodeViewerChanged;
        private readonly HashSet<string> _collapsedSidebarProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _isLoaded;
        private bool _isUnloaded;

        private string _activePillar = "chat";
        private bool _sessionsSidebarOpen;
        private bool _rightDockOpen;
        private string _rightDockTab = "terminal";
        private bool _composerPlusOpen;
        private bool _attachContextEnabled;
        private string _terminalCwd = "/workspaces/default/RA-Starter";

        private StackPanel _activeStreamContainer;
        private TextBlock _activeStreamTextBlock;
        private TextBlock _activeStreamMetaBlock;

        private List<GeminiModelInfo> _discoveredModels = new List<GeminiModelInfo>();
        private List<AiModelDescriptor> _localRaxModels = new List<AiModelDescriptor>();
        private List<UnifiedModelItem> _unifiedModels = new List<UnifiedModelItem>();
        private readonly List<string> _terminalHistory = new List<string>();
        private int _terminalHistoryIdx = -1;
        private readonly StringBuilder _terminalPlainText = new StringBuilder();
        private List<PaletteCommandItem> _paletteIndex = new List<PaletteCommandItem>();
        private Control _overlayReturnFocus;

        private CancellationTokenSource _geminiCts;
        private CancellationTokenSource _githubCts;
        private CancellationTokenSource _hfDownloadCts;
        private int _busyCount;
        private int _toastSeq;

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
            App.FlushBeforeSuspendAsync = FlushBeforeSuspendAsync;
        }

        private void OnPageUnloaded(object sender, RoutedEventArgs e)
        {
            _isUnloaded = true;
            this.Loaded -= OnPageLoaded;
            this.Unloaded -= OnPageUnloaded;
            if (App.FlushBeforeSuspendAsync == FlushBeforeSuspendAsync)
            {
                App.FlushBeforeSuspendAsync = null;
            }
            CancelAndDisposeCts(ref _geminiCts);
            CancelAndDisposeCts(ref _githubCts);
            CancelAndDisposeCts(ref _hfDownloadCts);
        }

        private static void CancelAndDisposeCts(ref CancellationTokenSource cts)
        {
            CancellationTokenSource local = cts;
            cts = null;
            if (local == null) return;
            try
            {
                if (!local.IsCancellationRequested) local.Cancel();
            }
            catch { }
            finally { local.Dispose(); }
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
                // Wire Radial XYFocus strictly in C# (Xbox startup safety)
                RadialTopBtn.XYFocusRight = RadialRightBtn;
                RadialTopBtn.XYFocusDown = RadialLeftBtn;
                RadialRightBtn.XYFocusLeft = RadialTopBtn;
                RadialRightBtn.XYFocusDown = RadialExtraBtn;
                RadialLeftBtn.XYFocusUp = RadialTopBtn;
                RadialLeftBtn.XYFocusRight = RadialExtraBtn;
                RadialLeftBtn.XYFocusDown = RadialCloseBtn;
                RadialExtraBtn.XYFocusUp = RadialRightBtn;
                RadialExtraBtn.XYFocusLeft = RadialLeftBtn;
                RadialExtraBtn.XYFocusDown = RadialCloseBtn;
                RadialCloseBtn.XYFocusUp = RadialLeftBtn;

                // TV overscan safe-area on Xbox
                if (string.Equals(AnalyticsInfo.VersionInfo.DeviceFamily, "Windows.Xbox", StringComparison.OrdinalIgnoreCase))
                {
                    RootShell.Padding = new Thickness(24, 16, 24, 16);
                }

                _settings = await SettingsService.LoadAsync();
                RaxLocalProvider.PreferredExecutionMode = _settings.LocalExecutionMode ?? "auto";
                RaxLocalProvider.PreferredContextLength = _settings.LocalContextLength > 0 ? _settings.LocalContextLength : 2048;

                // Launch RA Smoked Glass intro reveal (non-blocking)
                _ = PlayLaunchIntroAsync();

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
                await RefreshProjectFilesCacheAsync();
                await LoadConversationSessionsAsync();
                await RefreshLocalModelsAsync(false);
                HfCatalogList.ItemsSource = RaxModelDownloadService.GetCuratedXboxCatalog();
                App.WriteBootLog("[BOOT 8] Workspace, sessions & Rust ready");

                await RunDiagnosticsAsync();
                App.WriteBootLog("[BOOT 9] Diagnostics ready");

                // Preserve automated Xbox RA-X validation harness
                _ = RunPendingRaxValidationAsync();

                // Optional background auto-load of last local model (OFF by default for instant boot)
                if (_settings.AutoLoadLastModelOnStartup && !string.IsNullOrEmpty(_settings.SelectedLocalModel))
                {
                    _ = TryAutoLoadLastLocalModelAsync();
                }

                _terminalCwd = "/workspaces/" + _settings.ActiveWorkspaceId + "/" + _settings.ActiveProjectName;
                TerminalCwdText.Text = _terminalCwd;
                RenderRaAsciiArt("observatory");

                GeminiTempBox.Text = _settings.GeminiTemperature.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture);
                GeminiMaxTokBox.Text = _settings.GeminiMaxOutputTokens.ToString();
                GeminiSystemPromptBox.Text = _settings.GeminiSystemInstruction ?? string.Empty;
                GeminiStreamingCheck.IsChecked = _settings.GeminiStreamingEnabled;
                GitHubOwnerBox.Text = _settings.GitHubOwner ?? "aizenprivai";
                GitHubRepoBox.Text = _settings.GitHubRepo ?? "XENON-Studio";
                PortalUrlBox.Text = _settings.DevicePortalUrl ?? string.Empty;
                PortalAllowSelfSignedCheck.IsChecked = _settings.DevicePortalAllowSelfSignedCert;

                _rightDockOpen = _settings.SplitTerminalOpen;
                _rightDockTab = "terminal";
                ApplyChatChromeLayout();
                UpdateAutonomyUi();
                UpdateLocalRuntimeButtons();
                RefreshUnifiedModelPicker();

                SelectPillar("chat", false);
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

        private async Task PlayLaunchIntroAsync()
        {
            try
            {
                if (_settings.ReducedMotion)
                {
                    LaunchIntroOverlay.Visibility = Visibility.Collapsed;
                    return;
                }
                CompositionEffects.AnimateLaunchReveal(LaunchIntroEmblem, LaunchIntroWordmark, LaunchIntroSubtitle, false);
                await Task.Delay(850);
                if (_isUnloaded) return;
                CompositionEffects.FadeOut(LaunchIntroOverlay, false, 280);
                await Task.Delay(290);
                if (!_isUnloaded)
                {
                    LaunchIntroOverlay.Visibility = Visibility.Collapsed;
                }
            }
            catch
            {
                if (LaunchIntroOverlay != null) LaunchIntroOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private async Task FlushBeforeSuspendAsync()
        {
            if (_currentSession != null && _currentSession.Turns != null && _currentSession.Turns.Count > 0)
            {
                await ConversationService.SaveSessionAsync(_currentSession);
            }
            await PersistOrchestrationAsync();
            await SettingsService.SaveAsync(_settings);
            CancelAndDisposeCts(ref _geminiCts);
            CancelAndDisposeCts(ref _githubCts);
            CancelAndDisposeCts(ref _hfDownloadCts);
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

            if (res.GrantedGlobalAlways)
            {
                _settings.PermissionPosture = "always";
                await SettingsService.SaveAsync(_settings);
                UpdateAutonomyUi();
            }

            if (!res.Allowed)
            {
                string msg = string.IsNullOrEmpty(res.Reason)
                    ? Loc("Action bloquée par la politique de permissions.", "Action blocked by permission policy.")
                    : res.Reason;
                SetHorizonState("warn", msg);
                return false;
            }
            return true;
        }

        private void UpdateAutonomyUi()
        {
            bool autonomous = string.Equals(_settings.PermissionPosture, "always", StringComparison.OrdinalIgnoreCase);
            Brush volt = GetResourceBrush("RaVoltBrush");
            Brush subtle = GetResourceBrush("RaBorderSubtleBrush");

            if (AutonomyPillBtn != null)
            {
                AutonomyPillBtn.Content = autonomous
                    ? Loc("Autonome (révoquer)", "Autonomous (revoke)")
                    : Loc("Demander", "Ask");
                AutonomyPillBtn.Opacity = autonomous ? 1.0 : 0.72;
                AutonomyPillBtn.BorderBrush = autonomous ? volt : subtle;
                AutonomyPillBtn.Foreground = autonomous ? volt : GetResourceBrush("RaTextSecondaryBrush");
            }
            if (AutonomySettingsStatusText != null)
            {
                AutonomySettingsStatusText.Text = autonomous
                    ? Loc("Autonomie IA : ACTIVE — toutes les commandes et modifications sont autorisées (secrets bloqués).",
                          "AI Autonomy: ACTIVE — all workspace commands & edits are allowed (secrets remain blocked).")
                    : Loc("Autonomie IA : Demander avant modification.",
                          "AI Autonomy: Ask before modifying files or running commands.");
            }
        }

        private async void OnAutonomyPillClick(object sender, RoutedEventArgs e)
        {
            if (string.Equals(_settings.PermissionPosture, "always", StringComparison.OrdinalIgnoreCase))
            {
                await RevokeAutonomyAsync();
            }
            else
            {
                SelectPillar("settings", true);
            }
        }

        private async void OnEnableAlwaysAllowClick(object sender, RoutedEventArgs e)
        {
            _settings.PermissionPosture = "always";
            XenonCoreBridge.ApplyPermissionPosture("session");
            await SettingsService.SaveAsync(_settings);
            UpdateAutonomyUi();
            SetHorizonState("ok", Loc("Mode autonome activé.", "Autonomous mode enabled."));
        }

        private async void OnRevokeAlwaysAllowClick(object sender, RoutedEventArgs e)
        {
            await RevokeAutonomyAsync();
        }

        private async Task RevokeAutonomyAsync()
        {
            _settings.PermissionPosture = "ask";
            XenonCoreBridge.ApplyPermissionPosture("ask");
            await PersistOrchestrationAsync();
            await SettingsService.SaveAsync(_settings);
            UpdateAutonomyUi();
            SetHorizonState("ready", Loc("Autonomie révoquée — RA demandera avant de modifier.", "Autonomy revoked — RA will ask before modifying."));
        }

        private async Task HydrateCachedGeminiModelsAsync()
        {
            List<GeminiModelInfo> cached = await GeminiDiscoveryService.LoadCachedModelsAsync();
            if (cached != null && cached.Count > 0)
            {
                _discoveredModels = cached;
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
            if (HorizonStatusText != null) HorizonStatusText.Text = text ?? string.Empty;
            string lineKey = "RaVoltBrush";
            string washKey = "RaSolarWashBrush";
            if (kind == "ok") { lineKey = "RaSuccessBrush"; washKey = "RaSolarWashOkBrush"; }
            else if (kind == "warn") { lineKey = "RaWarningBrush"; washKey = "RaSolarWashWarnBrush"; }
            else if (kind == "error") { lineKey = "RaDangerBrush"; washKey = "RaSolarWashErrorBrush"; }

            Brush lineBrush = GetResourceBrush(lineKey);
            if (lineBrush != null && HorizonRibbon != null) HorizonRibbon.Background = lineBrush;
            Brush washBrush = GetResourceBrush(washKey);
            if (washBrush != null && HorizonAtmosphericWash != null) HorizonAtmosphericWash.Fill = washBrush;

            // Visibility of System Status: surface non-trivial action feedback as a brief, color-independent toast
            if (!string.IsNullOrWhiteSpace(text) && kind != "busy")
            {
                bool isMundaneReady = kind == "ready" &&
                    (string.Equals(text, "Prêt", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(text, "Ready", StringComparison.OrdinalIgnoreCase));
                if (!isMundaneReady)
                {
                    ShowStatusToast(kind, text, lineBrush);
                }
            }
        }

        private void ShowStatusToast(string kind, string text, Brush accentBrush)
        {
            if (StatusToastBanner == null || StatusToastText == null || StatusToastIcon == null) return;
            string glyph = "●";
            if (kind == "ok") glyph = "✓";
            else if (kind == "warn") glyph = "⚠";
            else if (kind == "error") glyph = "✕";

            StatusToastIcon.Text = glyph;
            if (accentBrush != null)
            {
                StatusToastIcon.Foreground = accentBrush;
                StatusToastBanner.BorderBrush = accentBrush;
            }
            StatusToastText.Text = text;
            StatusToastBanner.Visibility = Visibility.Visible;
            CompositionEffects.AnimateEntrance(StatusToastBanner, _settings.ReducedMotion, -8f, 160);

            int seq = ++_toastSeq;
            int delayMs = kind == "error" ? 4500 : 3000;
            var _ = DismissStatusToastAsync(seq, delayMs);
        }

        private async Task DismissStatusToastAsync(int seq, int delayMs)
        {
            try
            {
                await Task.Delay(delayMs);
                if (_isUnloaded || _toastSeq != seq || StatusToastBanner == null) return;
                StatusToastBanner.Visibility = Visibility.Collapsed;
            }
            catch { }
        }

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

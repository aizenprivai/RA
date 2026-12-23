using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.Resources;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using XenonStudio.Xbox.Interop;
using XenonStudio.Xbox.Models;
using XenonStudio.Xbox.Services;

namespace XenonStudio.Xbox
{
    public sealed partial class MainPage : Page
    {
        private static readonly string[] NavOrder = new[]
        {
            "home", "workspace", "code", "agents", "terminal", "ai", "github", "diagnostics", "settings"
        };

        private readonly ResourceLoader _resources;
        private readonly List<EditorTabState> _openTabs = new List<EditorTabState>();
        private readonly DispatcherTimer _highlightTimer;
        private readonly DispatcherTimer _horizonResetTimer;
        private readonly DispatcherTimer _autosaveTimer;

        private AppSettings _settings = new AppSettings();
        private List<TemplateInfoView> _templates = new List<TemplateInfoView>();
        private List<WorkspaceFileEntry> _currentFiles = new List<WorkspaceFileEntry>();
        private List<RecoveryDraftInfo> _pendingDrafts = new List<RecoveryDraftInfo>();

        private int _activeTabIndex = -1;
        private bool _contextPanelVisible = true;
        private bool _zenMode;
        private bool _isHighlighting;
        private bool _suppressSelectionEvents;
        private bool _terminalInitialized;
        private string _terminalCwd = "/";

        private bool _ltHeld;
        private bool _rtHeld;

        public MainPage()
        {
            this.InitializeComponent();
            _resources = ResourceLoader.GetForCurrentView();

            _highlightTimer = new DispatcherTimer();
            _highlightTimer.Interval = TimeSpan.FromMilliseconds(160);
            _highlightTimer.Tick += OnHighlightTimerTick;

            _horizonResetTimer = new DispatcherTimer();
            _horizonResetTimer.Interval = TimeSpan.FromMilliseconds(650);
            _horizonResetTimer.Tick += OnHorizonResetTick;

            _autosaveTimer = new DispatcherTimer();
            _autosaveTimer.Interval = TimeSpan.FromSeconds(2);
            _autosaveTimer.Tick += OnAutosaveTimerTick;
        }

        private async void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            // Keep agent pills idle/standby until Phase 4 actually runs live agent tasks.
            HorizonBreathStoryboard.Begin();
            this.KeyUp += OnPageKeyUp;

            PluginJsonBox.Text = "{\"id\":\"xenon-rust-pack\",\"name\":\"Rust Pack\",\"version\":\"1.0.0\",\"skills\":[{\"id\":\"lint-tips\",\"name\":\"Lint Tips\",\"description\":\"Clippy help\",\"instructions\":\"Suggest clean idiomatic fixes.\"}]}";

            App.FlushBeforeSuspendAsync = FlushAllStateAsync;

            UpdateGreeting();
            _settings = await SettingsService.LoadAsync();
            ApplyDensityAndAcrylic();
            DevicePortalUrlBox.Text = _settings.DevicePortalUrl;

            await WorkspaceService.EnsureDefaultWorkspaceAsync();
            LoadTemplates();
            await RefreshWorkspacesAsync();
            RefreshAgentsRoster();
            RefreshSecretBadges();
            await RestoreOpenTabsAsync();
            await CheckPendingRecoveryDraftsAsync();
            await RefreshDiagnosticsAsync();

            SwitchSection(string.IsNullOrEmpty(_settings.ActiveSection) ? "home" : _settings.ActiveSection, false);
        }

        private async Task FlushAllStateAsync()
        {
            await SettingsService.SaveAsync(_settings);
            for (int i = 0; i < _openTabs.Count; i++)
            {
                EditorTabState tab = _openTabs[i];
                if (tab.IsDirty)
                {
                    await WorkspaceService.SaveRecoveryDraftAsync(
                        tab.WorkspaceId ?? _settings.ActiveWorkspaceId,
                        tab.ProjectName ?? _settings.ActiveProjectName,
                        tab.RelativePath,
                        tab.Content ?? string.Empty);
                }
            }
        }

        private async Task CheckPendingRecoveryDraftsAsync()
        {
            _pendingDrafts = await WorkspaceService.ListRecoveryDraftsAsync();
            if (_pendingDrafts.Count > 0)
            {
                RecoveryBannerText.Text = string.Format(
                    "{0} unsaved recovery draft(s) found from a previous session.",
                    _pendingDrafts.Count);
                RecoveryBanner.Visibility = Visibility.Visible;
                TriggerHorizonPulse("warning", false);
            }
            else
            {
                RecoveryBanner.Visibility = Visibility.Collapsed;
            }
        }

        private async void OnAutosaveTimerTick(object sender, object e)
        {
            _autosaveTimer.Stop();
            if (_activeTabIndex >= 0 && _activeTabIndex < _openTabs.Count)
            {
                EditorTabState tab = _openTabs[_activeTabIndex];
                if (tab.IsDirty)
                {
                    await WorkspaceService.SaveRecoveryDraftAsync(
                        tab.WorkspaceId ?? _settings.ActiveWorkspaceId,
                        tab.ProjectName ?? _settings.ActiveProjectName,
                        tab.RelativePath,
                        tab.Content ?? string.Empty);
                    EditorStatusText.Text = "Draft auto-saved for crash recovery.";
                }
            }
        }

        private async void OnRestoreRecoveryClicked(object sender, RoutedEventArgs e)
        {
            if (_pendingDrafts.Count == 0)
            {
                RecoveryBanner.Visibility = Visibility.Collapsed;
                return;
            }
            for (int i = 0; i < _pendingDrafts.Count; i++)
            {
                RecoveryDraftInfo d = _pendingDrafts[i];
                string display = d.RelativePath.Contains("/")
                    ? d.RelativePath.Substring(d.RelativePath.LastIndexOf('/') + 1)
                    : d.RelativePath;
                int existingIdx = _openTabs.FindIndex(t =>
                    string.Equals(t.WorkspaceId, d.WorkspaceId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(t.ProjectName, d.ProjectName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(t.RelativePath, d.RelativePath, StringComparison.OrdinalIgnoreCase));
                if (existingIdx >= 0)
                {
                    _openTabs[existingIdx].Content = d.Content;
                    _openTabs[existingIdx].IsDirty = true;
                    SelectEditorTab(existingIdx);
                }
                else
                {
                    _openTabs.Add(new EditorTabState
                    {
                        WorkspaceId = d.WorkspaceId,
                        ProjectName = d.ProjectName,
                        RelativePath = d.RelativePath,
                        DisplayName = display,
                        Language = XenonCoreBridge.DetectLanguage(d.RelativePath),
                        Content = d.Content,
                        IsDirty = true
                    });
                    SelectEditorTab(_openTabs.Count - 1);
                }
            }
            RecoveryBanner.Visibility = Visibility.Collapsed;
            _pendingDrafts.Clear();
            SwitchSection("code", true);
            EditorStatusText.Text = "Recovered unsaved draft(s). Press Ctrl+S to commit.";
            TriggerHorizonPulse("success", true);
        }

        private async void OnDiscardRecoveryClicked(object sender, RoutedEventArgs e)
        {
            await WorkspaceService.ClearAllRecoveryDraftsAsync();
            _pendingDrafts.Clear();
            RecoveryBanner.Visibility = Visibility.Collapsed;
            EditorStatusText.Text = "Recovery drafts discarded.";
            TriggerHorizonPulse("blue", false);
        }

        private void UpdateGreeting()
        {
            int hour = DateTime.Now.Hour;
            if (hour < 12)
            {
                HomeGreetingText.Text = "XENON Cockpit · Morning";
            }
            else if (hour < 18)
            {
                HomeGreetingText.Text = "XENON Cockpit · Afternoon";
            }
            else
            {
                HomeGreetingText.Text = "XENON Cockpit · Evening";
            }
        }

        // ---- Horizon Synchrone (2px living telemetry bar) ----

        private void TriggerHorizonPulse(string tone, bool autoReset)
        {
            HorizonBar.Fill = GetToneBrush(tone);
            if (autoReset)
            {
                _horizonResetTimer.Stop();
                _horizonResetTimer.Start();
            }
        }

        private void OnHorizonResetTick(object sender, object e)
        {
            _horizonResetTimer.Stop();
            HorizonBar.Fill = (Brush)Application.Current.Resources["XenonAccentBlueBrush"];
        }

        // ---- Navigation & Cockpit Zen Mode ----

        private void OnNavClicked(object sender, RoutedEventArgs e)
        {
            FrameworkElement el = sender as FrameworkElement;
            string tag = el != null ? el.Tag as string : null;
            if (!string.IsNullOrEmpty(tag))
            {
                SwitchSection(tag, true);
            }
        }

        private void OnAgentPillClicked(object sender, RoutedEventArgs e)
        {
            SwitchSection("agents", true);
        }

        private void SwitchSection(string section, bool persist)
        {
            HomeView.Visibility = section == "home" ? Visibility.Visible : Visibility.Collapsed;
            WorkspaceView.Visibility = section == "workspace" ? Visibility.Visible : Visibility.Collapsed;
            CodeView.Visibility = section == "code" ? Visibility.Visible : Visibility.Collapsed;
            AgentsView.Visibility = section == "agents" ? Visibility.Visible : Visibility.Collapsed;
            TerminalView.Visibility = section == "terminal" ? Visibility.Visible : Visibility.Collapsed;
            AiView.Visibility = section == "ai" ? Visibility.Visible : Visibility.Collapsed;
            GitHubView.Visibility = section == "github" ? Visibility.Visible : Visibility.Collapsed;
            DiagnosticsView.Visibility = section == "diagnostics" ? Visibility.Visible : Visibility.Collapsed;
            SettingsView.Visibility = section == "settings" ? Visibility.Visible : Visibility.Collapsed;

            _settings.ActiveSection = section;
            UpdateActiveNavHighlights(section);

            if (section == "terminal" && !_terminalInitialized)
            {
                _terminalInitialized = true;
                ExecuteTerminalLine("neofetch");
            }
            if (persist)
            {
                var _ = SettingsService.SaveAsync(_settings);
            }
        }

        private void UpdateActiveNavHighlights(string section)
        {
            Brush blue = (Brush)Application.Current.Resources["XenonAccentBlueBrush"];
            Brush transparent = new SolidColorBrush(Colors.Transparent);
            Brush primary = (Brush)Application.Current.Resources["XenonTextPrimaryBrush"];
            Brush secondary = (Brush)Application.Current.Resources["XenonTextSecondaryBrush"];

            SetTabState(TabHomeBtn, section == "home", blue, transparent, primary, secondary);
            SetTabState(TabWorkspaceBtn, section == "workspace", blue, transparent, primary, secondary);
            SetTabState(TabCodeBtn, section == "code", blue, transparent, primary, secondary);
            SetTabState(TabAgentsBtn, section == "agents", blue, transparent, primary, secondary);
            SetTabState(TabTerminalBtn, section == "terminal", blue, transparent, primary, secondary);

            SetRailState(RailHomeBtn, section == "home", blue, transparent);
            SetRailState(RailWorkspaceBtn, section == "workspace", blue, transparent);
            SetRailState(RailCodeBtn, section == "code", blue, transparent);
            SetRailState(RailAgentsBtn, section == "agents", blue, transparent);
            SetRailState(RailTerminalBtn, section == "terminal", blue, transparent);
            SetRailState(RailAiBtn, section == "ai", blue, transparent);
            SetRailState(RailGitHubBtn, section == "github", blue, transparent);
            SetRailState(RailDiagnosticsBtn, section == "diagnostics", blue, transparent);
            SetRailState(RailSettingsBtn, section == "settings", blue, transparent);
        }

        private void SetTabState(Button btn, bool active, Brush accent, Brush transparent, Brush primary, Brush secondary)
        {
            btn.BorderBrush = active ? accent : transparent;
            btn.Foreground = active ? primary : secondary;
        }

        private void SetRailState(Button btn, bool active, Brush accent, Brush transparent)
        {
            btn.BorderBrush = active ? accent : transparent;
            btn.Background = active ? new SolidColorBrush(Color.FromArgb(32, 56, 161, 255)) : transparent;
        }

        private void CycleSection(int delta)
        {
            int idx = Array.IndexOf(NavOrder, _settings.ActiveSection);
            if (idx < 0)
            {
                idx = 0;
            }
            int next = (idx + delta + NavOrder.Length) % NavOrder.Length;
            SwitchSection(NavOrder[next], true);
        }

        private void OnToggleContextPanel(object sender, RoutedEventArgs e)
        {
            if (_zenMode)
            {
                return;
            }
            _contextPanelVisible = !_contextPanelVisible;
            ContextPanel.Visibility = _contextPanelVisible ? Visibility.Visible : Visibility.Collapsed;
            ContextPanelColumn.Width = _contextPanelVisible ? new GridLength(264) : new GridLength(0);
        }

        private void OnToggleZenMode(object sender, RoutedEventArgs e)
        {
            _zenMode = !_zenMode;
            if (_zenMode)
            {
                TopBarRow.Height = new GridLength(0);
                BottomBarRow.Height = new GridLength(0);
                LeftRailColumn.Width = new GridLength(0);
                ContextPanelColumn.Width = new GridLength(0);
                TopStatusBar.Visibility = Visibility.Collapsed;
                LeftRailBorder.Visibility = Visibility.Collapsed;
                ContextPanel.Visibility = Visibility.Collapsed;
                BottomLegendBar.Visibility = Visibility.Collapsed;
                ZenExitPill.Visibility = Visibility.Visible;
                TriggerHorizonPulse("violet", false);
            }
            else
            {
                TopBarRow.Height = new GridLength(50);
                BottomBarRow.Height = new GridLength(32);
                LeftRailColumn.Width = new GridLength(60);
                ContextPanelColumn.Width = _contextPanelVisible ? new GridLength(264) : new GridLength(0);
                TopStatusBar.Visibility = Visibility.Visible;
                LeftRailBorder.Visibility = Visibility.Visible;
                ContextPanel.Visibility = _contextPanelVisible ? Visibility.Visible : Visibility.Collapsed;
                BottomLegendBar.Visibility = Visibility.Visible;
                ZenExitPill.Visibility = Visibility.Collapsed;
                TriggerHorizonPulse("blue", false);
            }
        }

        // ---- Overlays ----

        private void OnTogglePalette(object sender, RoutedEventArgs e)
        {
            RadialOverlay.Visibility = Visibility.Collapsed;
            CommandPaletteOverlay.Visibility = CommandPaletteOverlay.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private void OnToggleRadial(object sender, RoutedEventArgs e)
        {
            CommandPaletteOverlay.Visibility = Visibility.Collapsed;
            RadialOverlay.Visibility = RadialOverlay.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private void OnCloseOverlays(object sender, RoutedEventArgs e)
        {
            CommandPaletteOverlay.Visibility = Visibility.Collapsed;
            RadialOverlay.Visibility = Visibility.Collapsed;
        }

        private void OnPaletteNavigate(object sender, RoutedEventArgs e)
        {
            OnCloseOverlays(sender, e);
            OnNavClicked(sender, e);
        }

        private void OnPaletteNeofetch(object sender, RoutedEventArgs e)
        {
            OnCloseOverlays(sender, e);
            OnRunNeofetchShortcut(sender, e);
        }

        private void OnPaletteZen(object sender, RoutedEventArgs e)
        {
            OnCloseOverlays(sender, e);
            OnToggleZenMode(sender, e);
        }

        // ---- Workspaces, Projects & Portability ----

        private void LoadTemplates()
        {
            _templates = XenonCoreBridge.ListTemplates();
            TemplateCombo.ItemsSource = _templates.Select(t => t.Id).ToList();
            if (_templates.Count > 0)
            {
                TemplateCombo.SelectedIndex = 0;
            }
        }

        private async Task RefreshWorkspacesAsync()
        {
            _suppressSelectionEvents = true;
            List<WorkspaceInfo> workspaces = await WorkspaceService.ListWorkspacesAsync();
            List<string> ids = workspaces.Select(w => w.Id).ToList();
            WorkspaceCombo.ItemsSource = ids;
            if (!ids.Contains(_settings.ActiveWorkspaceId) && ids.Count > 0)
            {
                _settings.ActiveWorkspaceId = ids[0];
            }
            WorkspaceCombo.SelectedItem = _settings.ActiveWorkspaceId;
            _suppressSelectionEvents = false;
            await RefreshProjectsAsync();
        }

        private async Task RefreshProjectsAsync()
        {
            _suppressSelectionEvents = true;
            List<ProjectInfo> projects = await WorkspaceService.ListProjectsAsync(_settings.ActiveWorkspaceId);
            List<string> names = projects.Select(p => p.Name).ToList();
            ProjectCombo.ItemsSource = names;
            if (!names.Contains(_settings.ActiveProjectName) && names.Count > 0)
            {
                _settings.ActiveProjectName = names[0];
            }
            ProjectCombo.SelectedItem = _settings.ActiveProjectName;
            _suppressSelectionEvents = false;
            await RefreshProjectFilesAsync();
            await UpdateContextSummaryAsync();
        }

        private async Task RefreshProjectFilesAsync()
        {
            _currentFiles = await WorkspaceService.ListProjectFilesAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
            ProjectFilesList.ItemsSource = _currentFiles;
            _terminalCwd = "/" + _settings.ActiveWorkspaceId + "/" + _settings.ActiveProjectName;
        }

        private async Task UpdateContextSummaryAsync()
        {
            string badge = _settings.ActiveWorkspaceId + " · " + _settings.ActiveProjectName;
            ActiveProjectBadge.Text = badge;
            HomeProjectText.Text = badge;
            CtxWorkspaceText.Text = "Workspace: " + _settings.ActiveWorkspaceId;
            CtxProjectText.Text = "Project: " + _settings.ActiveProjectName;
            int ck = await WorkspaceService.CountCheckpointsAsync(_settings.ActiveProjectName);
            CtxCheckpointsText.Text = "Checkpoints: " + ck;
            CtxModelText.Text = string.IsNullOrEmpty(_settings.SelectedGeminiModel)
                ? "Gemini: not selected"
                : "Gemini: " + _settings.SelectedGeminiModel;
        }

        private async void OnWorkspaceSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelectionEvents || WorkspaceCombo.SelectedItem == null)
            {
                return;
            }
            await FlushAllStateAsync();
            _settings.ActiveWorkspaceId = WorkspaceCombo.SelectedItem.ToString();
            await SettingsService.SaveAsync(_settings);
            await RefreshProjectsAsync();
        }

        private async void OnProjectSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelectionEvents || ProjectCombo.SelectedItem == null)
            {
                return;
            }
            await FlushAllStateAsync();
            _settings.ActiveProjectName = ProjectCombo.SelectedItem.ToString();
            await SettingsService.SaveAsync(_settings);
            await RefreshProjectFilesAsync();
            await UpdateContextSummaryAsync();
        }

        private async void OnCreateWorkspaceClicked(object sender, RoutedEventArgs e)
        {
            bool ok = await WorkspaceService.CreateWorkspaceAsync(NewWorkspaceBox.Text);
            WorkspaceStatusText.Text = ok ? "Workspace created." : "Invalid workspace name.";
            if (ok)
            {
                _settings.ActiveWorkspaceId = WorkspaceService.SanitizeSegment(NewWorkspaceBox.Text);
                NewWorkspaceBox.Text = string.Empty;
                await RefreshWorkspacesAsync();
                TriggerHorizonPulse("success", true);
            }
        }

        private async void OnDeleteWorkspaceClicked(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_settings.ActiveWorkspaceId))
            {
                return;
            }
            bool confirmed = await ConfirmAsync("Delete workspace?", "Delete workspace '" + _settings.ActiveWorkspaceId + "' and all its local projects?");
            if (!confirmed)
            {
                return;
            }
            await WorkspaceService.DeleteWorkspaceAsync(_settings.ActiveWorkspaceId);
            await WorkspaceService.EnsureDefaultWorkspaceAsync();
            await RefreshWorkspacesAsync();
            TriggerHorizonPulse("warning", true);
        }

        private async void OnCreateProjectClicked(object sender, RoutedEventArgs e)
        {
            string tid = TemplateCombo.SelectedItem as string;
            if (string.IsNullOrEmpty(tid))
            {
                tid = "general-source";
            }
            bool ok = await WorkspaceService.CreateProjectFromTemplateAsync(_settings.ActiveWorkspaceId, NewProjectBox.Text, tid);
            WorkspaceStatusText.Text = ok ? "Project created from template '" + tid + "'." : "Invalid project name.";
            if (ok)
            {
                _settings.ActiveProjectName = WorkspaceService.SanitizeSegment(NewProjectBox.Text);
                NewProjectBox.Text = string.Empty;
                await RefreshProjectsAsync();
                TriggerHorizonPulse("success", true);
            }
        }

        private async void OnCreateFileClicked(object sender, RoutedEventArgs e)
        {
            string rel = NewEntryPathBox.Text.Trim();
            if (string.IsNullOrEmpty(rel))
            {
                return;
            }
            bool ok = await WorkspaceService.WriteFileAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, rel, string.Empty, false);
            WorkspaceStatusText.Text = ok ? "Created file: " + rel : "Invalid file path.";
            if (ok)
            {
                NewEntryPathBox.Text = string.Empty;
                await RefreshProjectFilesAsync();
                await OpenFileInEditorAsync(rel, true);
            }
        }

        private async void OnCreateFolderClicked(object sender, RoutedEventArgs e)
        {
            string rel = NewEntryPathBox.Text.Trim();
            if (string.IsNullOrEmpty(rel))
            {
                return;
            }
            bool ok = await WorkspaceService.CreateFolderAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, rel);
            WorkspaceStatusText.Text = ok ? "Created folder: " + rel : "Invalid folder path.";
            if (ok)
            {
                NewEntryPathBox.Text = string.Empty;
                await RefreshProjectFilesAsync();
            }
        }

        private async void OnDeleteSelectedFileClicked(object sender, RoutedEventArgs e)
        {
            WorkspaceFileEntry entry = ProjectFilesList.SelectedItem as WorkspaceFileEntry;
            if (entry == null)
            {
                return;
            }
            bool confirmed = await ConfirmAsync("Delete entry?", "Delete '" + entry.RelativePath + "'? (A checkpoint is saved for files.)");
            if (!confirmed)
            {
                return;
            }
            await WorkspaceService.DeleteEntryAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, entry.RelativePath);
            await RefreshProjectFilesAsync();
            await UpdateContextSummaryAsync();
        }

        private async void OnOpenSelectedFileClicked(object sender, RoutedEventArgs e)
        {
            WorkspaceFileEntry entry = ProjectFilesList.SelectedItem as WorkspaceFileEntry;
            if (entry != null && !entry.IsDirectory)
            {
                await OpenFileInEditorAsync(entry.RelativePath, true);
            }
        }

        private async void OnFileDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            WorkspaceFileEntry entry = ProjectFilesList.SelectedItem as WorkspaceFileEntry;
            if (entry != null && !entry.IsDirectory)
            {
                await OpenFileInEditorAsync(entry.RelativePath, true);
            }
        }

        private async void OnSearchProjectClicked(object sender, RoutedEventArgs e)
        {
            await RunProjectSearchAsync();
        }

        private async void OnSearchProjectKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                await RunProjectSearchAsync();
                e.Handled = true;
            }
        }

        private async Task RunProjectSearchAsync()
        {
            List<string> matches = await WorkspaceService.SearchProjectAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, SearchProjectBox.Text);
            SearchResultsText.Text = matches.Count == 0 ? "No matches." : string.Join("\n", matches.Take(12));
        }

        private async void OnExportZipClicked(object sender, RoutedEventArgs e)
        {
            WorkspaceStatusText.Text = await PortabilityService.ExportProjectAsZipAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
            TriggerHorizonPulse("success", true);
        }

        private async void OnImportZipClicked(object sender, RoutedEventArgs e)
        {
            WorkspaceStatusText.Text = await PortabilityService.ImportLatestExportOrUsbZipAsync(_settings.ActiveWorkspaceId);
            await RefreshProjectsAsync();
            TriggerHorizonPulse("success", true);
        }

        // ---- Native Code Studio (RichEditBox + Rust UTF-16 highlighting) ----

        private async Task RestoreOpenTabsAsync()
        {
            if (_settings.OpenFilePaths == null || _settings.OpenFilePaths.Count == 0)
            {
                return;
            }
            for (int i = 0; i < _settings.OpenFilePaths.Count; i++)
            {
                await OpenFileInEditorAsync(_settings.OpenFilePaths[i], false);
            }
            if (!string.IsNullOrEmpty(_settings.ActiveFilePath))
            {
                int idx = _openTabs.FindIndex(t => string.Equals(t.RelativePath, _settings.ActiveFilePath, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    SelectEditorTab(idx);
                }
            }
        }

        private async Task OpenFileInEditorAsync(string relativePath, bool switchToCode)
        {
            string wsId = _settings.ActiveWorkspaceId;
            string projName = _settings.ActiveProjectName;
            int existing = _openTabs.FindIndex(t =>
                string.Equals(t.WorkspaceId, wsId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(t.ProjectName, projName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(t.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0)
            {
                SelectEditorTab(existing);
                if (switchToCode)
                {
                    SwitchSection("code", true);
                }
                return;
            }

            string content = await WorkspaceService.ReadFileAsync(wsId, projName, relativePath);
            if (content == null)
            {
                return;
            }
            string lang = XenonCoreBridge.DetectLanguage(relativePath);
            string display = relativePath.Contains("/") ? relativePath.Substring(relativePath.LastIndexOf('/') + 1) : relativePath;

            _openTabs.Add(new EditorTabState
            {
                WorkspaceId = wsId,
                ProjectName = projName,
                RelativePath = relativePath,
                DisplayName = display,
                Language = lang,
                Content = content.Replace("\r\n", "\n").Replace("\r", "\n"),
                IsDirty = false
            });
            SelectEditorTab(_openTabs.Count - 1);
            PersistTabList();
            if (switchToCode)
            {
                SwitchSection("code", true);
            }
        }

        private void SelectEditorTab(int index)
        {
            if (index < 0 || index >= _openTabs.Count)
            {
                _activeTabIndex = -1;
                EditorFileLabel.Text = "No file open";
                EditorLangBadge.Text = "plain";
                RenderEditorTabs();
                return;
            }
            _activeTabIndex = index;
            EditorTabState tab = _openTabs[index];
            _isHighlighting = true;
            CodeEditorBox.Document.SetText(TextSetOptions.None, tab.Content ?? string.Empty);
            _isHighlighting = false;

            EditorFileLabel.Text = tab.RelativePath + (tab.IsDirty ? " ●" : string.Empty);
            EditorLangBadge.Text = tab.Language;
            UpdateLineNumbers(tab.Content ?? string.Empty);
            ApplySyntaxHighlighting(tab.Language, tab.Content ?? string.Empty);
            RenderEditorTabs();

            _settings.ActiveFilePath = tab.RelativePath;
            var _ = SettingsService.SaveAsync(_settings);
        }

        private void RenderEditorTabs()
        {
            EditorTabsBar.Children.Clear();
            Brush activeBorder = (Brush)Application.Current.Resources["XenonAccentBlueBrush"];
            Brush subtle = (Brush)Application.Current.Resources["XenonBorderSubtleBrush"];

            for (int i = 0; i < _openTabs.Count; i++)
            {
                int captured = i;
                EditorTabState tab = _openTabs[i];
                Button btn = new Button
                {
                    Content = tab.DisplayName + (tab.IsDirty ? " ●" : string.Empty),
                    Style = (Style)Application.Current.Resources["XenonTabButtonStyle"],
                    BorderBrush = i == _activeTabIndex ? activeBorder : subtle
                };
                btn.Click += (s, a) => SelectEditorTab(captured);
                EditorTabsBar.Children.Add(btn);
            }
        }

        private void PersistTabList()
        {
            _settings.OpenFilePaths = _openTabs.Select(t => t.RelativePath).ToList();
            var _ = SettingsService.SaveAsync(_settings);
        }

        private void OnEditorTextChanged(object sender, RoutedEventArgs e)
        {
            if (_isHighlighting || _activeTabIndex < 0 || _activeTabIndex >= _openTabs.Count)
            {
                return;
            }
            string raw;
            CodeEditorBox.Document.GetText(TextGetOptions.None, out raw);
            string normalized = (raw ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
            if (normalized.EndsWith("\n"))
            {
                normalized = normalized.Substring(0, normalized.Length - 1);
            }

            EditorTabState tab = _openTabs[_activeTabIndex];
            tab.Content = normalized;
            if (!tab.IsDirty)
            {
                tab.IsDirty = true;
                EditorFileLabel.Text = tab.RelativePath + " ●";
                RenderEditorTabs();
            }
            UpdateLineNumbers(normalized);
            _highlightTimer.Stop();
            _highlightTimer.Start();
            _autosaveTimer.Stop();
            _autosaveTimer.Start();
        }

        private void OnHighlightTimerTick(object sender, object e)
        {
            _highlightTimer.Stop();
            if (_activeTabIndex >= 0 && _activeTabIndex < _openTabs.Count)
            {
                EditorTabState tab = _openTabs[_activeTabIndex];
                ApplySyntaxHighlighting(tab.Language, tab.Content ?? string.Empty);
            }
        }

        private void UpdateLineNumbers(string text)
        {
            int lines = 1;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                {
                    lines++;
                }
            }
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 1; i <= lines; i++)
            {
                if (i > 1)
                {
                    sb.Append('\n');
                }
                sb.Append(i);
            }
            LineNumbersText.Text = sb.ToString();
        }

        private void ApplySyntaxHighlighting(string language, string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length > 40000)
            {
                return;
            }
            List<SyntaxTokenInfo> tokens = XenonCoreBridge.TokenizeSource(language, text);
            if (tokens.Count == 0)
            {
                return;
            }

            _isHighlighting = true;
            try
            {
                Color defaultColor = (Color)Application.Current.Resources["XenonTextPrimaryColor"];
                Color kwColor = (Color)Application.Current.Resources["SyntaxKeywordColor"];
                Color typeColor = (Color)Application.Current.Resources["SyntaxTypeColor"];
                Color strColor = (Color)Application.Current.Resources["SyntaxStringColor"];
                Color cmtColor = (Color)Application.Current.Resources["SyntaxCommentColor"];
                Color numColor = (Color)Application.Current.Resources["SyntaxNumberColor"];
                Color punctColor = (Color)Application.Current.Resources["SyntaxPunctuationColor"];

                ITextRange full = CodeEditorBox.Document.GetRange(0, text.Length);
                full.CharacterFormat.ForegroundColor = defaultColor;

                for (int i = 0; i < tokens.Count; i++)
                {
                    SyntaxTokenInfo tok = tokens[i];
                    if (tok.Utf16Len <= 0 || tok.Kind == "identifier" || tok.Kind == "whitespace")
                    {
                        continue;
                    }
                    Color c = defaultColor;
                    switch (tok.Kind)
                    {
                        case "keyword":
                            c = kwColor;
                            break;
                        case "type_name":
                            c = typeColor;
                            break;
                        case "string_literal":
                            c = strColor;
                            break;
                        case "comment":
                            c = cmtColor;
                            break;
                        case "number":
                            c = numColor;
                            break;
                        case "punctuation":
                            c = punctColor;
                            break;
                    }
                    ITextRange range = CodeEditorBox.Document.GetRange(tok.Utf16Start, tok.Utf16Start + tok.Utf16Len);
                    range.CharacterFormat.ForegroundColor = c;
                }
            }
            catch
            {
                // Keep editing smooth if RichEditBox range mismatches during rapid typing.
            }
            finally
            {
                _isHighlighting = false;
            }
        }

        private async void OnSaveFileClicked(object sender, RoutedEventArgs e)
        {
            await SaveActiveFileAsync();
        }

        private async Task SaveActiveFileAsync()
        {
            if (_activeTabIndex < 0 || _activeTabIndex >= _openTabs.Count)
            {
                return;
            }
            EditorTabState tab = _openTabs[_activeTabIndex];
            string wsId = tab.WorkspaceId ?? _settings.ActiveWorkspaceId;
            string projName = tab.ProjectName ?? _settings.ActiveProjectName;
            bool ok = await WorkspaceService.WriteFileAsync(wsId, projName, tab.RelativePath, tab.Content ?? string.Empty, true);
            if (ok)
            {
                tab.IsDirty = false;
                await WorkspaceService.ClearRecoveryDraftAsync(wsId, projName, tab.RelativePath);
                EditorFileLabel.Text = tab.RelativePath;
                EditorStatusText.Text = "Saved atomically with checkpoint.";
                RenderEditorTabs();
                await UpdateContextSummaryAsync();
                TriggerHorizonPulse("success", true);
            }
        }

        private void OnUndoClicked(object sender, RoutedEventArgs e)
        {
            if (CodeEditorBox.Document.CanUndo())
            {
                CodeEditorBox.Document.Undo();
            }
        }

        private void OnRedoClicked(object sender, RoutedEventArgs e)
        {
            if (CodeEditorBox.Document.CanRedo())
            {
                CodeEditorBox.Document.Redo();
            }
        }

        private void OnToggleFindBarClicked(object sender, RoutedEventArgs e)
        {
            FindBar.Visibility = FindBar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnReplaceAllClicked(object sender, RoutedEventArgs e)
        {
            if (_activeTabIndex < 0 || string.IsNullOrEmpty(FindBox.Text))
            {
                return;
            }
            EditorTabState tab = _openTabs[_activeTabIndex];
            string updated = (tab.Content ?? string.Empty).Replace(FindBox.Text, ReplaceBox.Text ?? string.Empty);
            tab.Content = updated;
            tab.IsDirty = true;
            SelectEditorTab(_activeTabIndex);
            EditorStatusText.Text = "Replace complete.";
        }

        private async void OnEditorKeyDown(object sender, KeyRoutedEventArgs e)
        {
            CoreVirtualKeyStates ctrlState = Window.Current.CoreWindow.GetKeyState(VirtualKey.Control);
            bool ctrlDown = (ctrlState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
            if (e.Key == VirtualKey.Tab)
            {
                CodeEditorBox.Document.Selection.TypeText("    ");
                e.Handled = true;
            }
            else if (ctrlDown && e.Key == VirtualKey.S)
            {
                await SaveActiveFileAsync();
                e.Handled = true;
            }
        }

        // ---- Agent Center ----

        private void RefreshAgentsRoster()
        {
            AgentsRosterList.ItemsSource = XenonCoreBridge.ListAgents();
        }

        private void OnCreateCustomAgentClicked(object sender, RoutedEventArgs e)
        {
            CoreCallResult res = XenonCoreBridge.CreateCustomAgent(
                CustomAgentIdBox.Text,
                CustomAgentNameBox.Text,
                CustomAgentNameBox.Text,
                CustomAgentRoleBox.Text,
                "Specialized XENON Studio agent.");
            CustomAgentStatusText.Text = res.Ok
                ? "Schema valid (sandbox-safe; persistence & live execution: Phase 4)."
                : (res.Error ?? res.RawJson);
            TriggerHorizonPulse(res.Ok ? "success" : "warning", true);
        }

        private void OnValidatePluginClicked(object sender, RoutedEventArgs e)
        {
            CoreCallResult res = XenonCoreBridge.ValidatePluginManifest(PluginJsonBox.Text);
            PluginStatusText.Text = res.Ok ? "Manifest valid and sandbox-safe." : res.RawJson;
            TriggerHorizonPulse(res.Ok ? "success" : "warning", true);
        }

        // ---- Internal Terminal (RichTextBlock colored runs + live workspace) ----

        private void OnRunNeofetchShortcut(object sender, RoutedEventArgs e)
        {
            SwitchSection("terminal", true);
            ExecuteTerminalLine("neofetch");
        }

        private void OnRunHelpShortcut(object sender, RoutedEventArgs e)
        {
            ExecuteTerminalLine("help");
        }

        private void OnRunClearShortcut(object sender, RoutedEventArgs e)
        {
            TerminalRichOutput.Blocks.Clear();
        }

        private void OnTerminalRunClicked(object sender, RoutedEventArgs e)
        {
            string line = TerminalInputBox.Text;
            TerminalInputBox.Text = string.Empty;
            ExecuteTerminalLine(line);
        }

        private void OnTerminalInputKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                string line = TerminalInputBox.Text;
                TerminalInputBox.Text = string.Empty;
                ExecuteTerminalLine(line);
                e.Handled = true;
            }
        }

        private async void ExecuteTerminalLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            AppendTerminalPrompt(line);
            string stateJson = await WorkspaceService.BuildTerminalStateJsonAsync(
                _settings.ActiveWorkspaceId,
                _settings.ActiveProjectName,
                _terminalCwd);
            TerminalExecResult res = XenonCoreBridge.ExecuteTerminalWithState(line, stateJson);

            if (res.Action == "clear")
            {
                TerminalRichOutput.Blocks.Clear();
                return;
            }
            if (res.Ok && res.Action == "mkdir")
            {
                await WorkspaceService.CreateFolderAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, res.TargetPath);
                await RefreshProjectFilesAsync();
            }
            else if (res.Ok && res.Action == "touch")
            {
                await WorkspaceService.WriteFileAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, res.TargetPath, string.Empty, false);
                await RefreshProjectFilesAsync();
            }
            else if (res.Ok && res.Action == "cd")
            {
                _terminalCwd = res.TargetPath;
            }

            if (res.StyledLines != null && res.StyledLines.Count > 0)
            {
                for (int i = 0; i < res.StyledLines.Count; i++)
                {
                    Paragraph p = new Paragraph();
                    p.Margin = new Thickness(0, 0, 0, 1);
                    List<StyledTerminalSpan> row = res.StyledLines[i];
                    for (int j = 0; j < row.Count; j++)
                    {
                        Run r = new Run
                        {
                            Text = row[j].Text,
                            Foreground = GetToneBrush(row[j].Tone)
                        };
                        p.Inlines.Add(r);
                    }
                    TerminalRichOutput.Blocks.Add(p);
                }
            }
            else
            {
                Paragraph p = new Paragraph();
                p.Margin = new Thickness(0, 0, 0, 8);
                p.Inlines.Add(new Run
                {
                    Text = res.Output,
                    Foreground = res.Ok
                        ? (Brush)Application.Current.Resources["XenonTextSecondaryBrush"]
                        : (Brush)Application.Current.Resources["XenonWarningBrush"]
                });
                TerminalRichOutput.Blocks.Add(p);
            }

            TerminalScroll.ChangeView(null, TerminalScroll.ExtentHeight, null);
        }

        private void AppendTerminalPrompt(string line)
        {
            Paragraph p = new Paragraph();
            p.Margin = new Thickness(0, 8, 0, 2);
            p.Inlines.Add(new Run
            {
                Text = "xenon> ",
                Foreground = (Brush)Application.Current.Resources["XenonAccentVioletBrush"]
            });
            p.Inlines.Add(new Run
            {
                Text = line,
                Foreground = (Brush)Application.Current.Resources["XenonTextPrimaryBrush"]
            });
            TerminalRichOutput.Blocks.Add(p);
        }

        private Brush GetToneBrush(string tone)
        {
            switch (tone)
            {
                case "blue":
                    return (Brush)Application.Current.Resources["XenonAccentBlueBrush"];
                case "violet":
                    return (Brush)Application.Current.Resources["XenonAccentVioletBrush"];
                case "success":
                    return (Brush)Application.Current.Resources["XenonSuccessBrush"];
                case "warning":
                    return (Brush)Application.Current.Resources["XenonWarningBrush"];
                case "danger":
                    return (Brush)Application.Current.Resources["XenonDangerBrush"];
                case "muted":
                    return (Brush)Application.Current.Resources["XenonTextMutedBrush"];
                case "secondary":
                    return (Brush)Application.Current.Resources["XenonTextSecondaryBrush"];
                default:
                    return (Brush)Application.Current.Resources["XenonTextPrimaryBrush"];
            }
        }

        // ---- AI Providers (PasswordVault + Live Gemini Model Discovery) ----

        private void RefreshSecretBadges()
        {
            bool hasGemini = SecretsService.HasSecret(SecretsService.ResourceGemini);
            GeminiKeyStatusText.Text = hasGemini ? "API key securely stored in PasswordVault." : "No Gemini API key stored.";
            bool hasGh = SecretsService.HasSecret(SecretsService.ResourceGitHub);
            GitHubTokenStatusText.Text = hasGh ? "GitHub token securely stored in PasswordVault." : "No GitHub token stored.";
        }

        private void OnSaveGeminiKeyClicked(object sender, RoutedEventArgs e)
        {
            bool ok = SecretsService.SaveSecret(SecretsService.ResourceGemini, "gemini", GeminiKeyBox.Password);
            GeminiKeyBox.Password = string.Empty;
            GeminiDiscoveryStatusText.Text = ok ? "Key saved in PasswordVault." : "Could not save key.";
            RefreshSecretBadges();
            TriggerHorizonPulse(ok ? "success" : "warning", true);
        }

        private void OnClearGeminiKeyClicked(object sender, RoutedEventArgs e)
        {
            SecretsService.DeleteSecret(SecretsService.ResourceGemini);
            GeminiDiscoveryStatusText.Text = "Key removed from PasswordVault.";
            RefreshSecretBadges();
        }

        private async void OnDiscoverModelsClicked(object sender, RoutedEventArgs e)
        {
            TriggerHorizonPulse("violet", false);
            GeminiDiscoveryStatusText.Text = "Querying generativelanguage.googleapis.com/v1beta/models...";
            GeminiDiscoveryResult res = await GeminiDiscoveryService.FetchAvailableModelsAsync();
            GeminiDiscoveryStatusText.Text = res.StatusMessage;
            GeminiModelsList.ItemsSource = res.Models;
            TriggerHorizonPulse(res.Ok ? "success" : "warning", true);
        }

        private async void OnGeminiModelSelected(object sender, SelectionChangedEventArgs e)
        {
            GeminiModelInfo info = GeminiModelsList.SelectedItem as GeminiModelInfo;
            if (info == null)
            {
                return;
            }
            _settings.SelectedGeminiModel = info.Name;
            await SettingsService.SaveAsync(_settings);
            await UpdateContextSummaryAsync();
        }

        // ---- GitHub Token ----

        private void OnSaveGitHubTokenClicked(object sender, RoutedEventArgs e)
        {
            bool ok = SecretsService.SaveSecret(SecretsService.ResourceGitHub, "github", GitHubTokenBox.Password);
            GitHubTokenBox.Password = string.Empty;
            RefreshSecretBadges();
            TriggerHorizonPulse(ok ? "success" : "warning", true);
        }

        private void OnClearGitHubTokenClicked(object sender, RoutedEventArgs e)
        {
            SecretsService.DeleteSecret(SecretsService.ResourceGitHub);
            RefreshSecretBadges();
        }

        // ---- Diagnostics ----

        private async void OnRunChecksClicked(object sender, RoutedEventArgs e)
        {
            await RefreshDiagnosticsAsync();
        }

        private async void OnClearDiagLogClicked(object sender, RoutedEventArgs e)
        {
            await LocalDiagnosticsService.ClearDiagnosticsLogAsync();
            DiagLogBox.Text = await LocalDiagnosticsService.ReadDiagnosticsLogAsync();
        }

        private async Task RefreshDiagnosticsAsync()
        {
            DiagnosticsSnapshot snap = await LocalDiagnosticsService.CollectAsync();
            DeviceFamilyText.Text = snap.DeviceFamily;
            DeviceDetailText.Text = string.Equals(snap.DeviceFamily, "Windows.Xbox", StringComparison.OrdinalIgnoreCase)
                ? "Xbox Series S/X native UWP"
                : "Windows UWP desktop host";

            StorageStatusText.Text = snap.LocalStorageOk ? GetRes("StatusOk", "OK") : GetRes("StatusWarn", "Warn");
            StorageStatusText.Foreground = GetToneBrush(snap.LocalStorageOk ? "success" : "warning");
            StorageDetailText.Text = snap.LocalStorageDetail;

            VaultStatusText.Text = snap.PasswordVaultOk ? GetRes("StatusOk", "OK") : GetRes("StatusWarn", "Warn");
            VaultStatusText.Foreground = GetToneBrush(snap.PasswordVaultOk ? "success" : "warning");
            VaultDetailText.Text = snap.PasswordVaultDetail;

            bool hasGemini = SecretsService.HasSecret(SecretsService.ResourceGemini);
            if (!snap.NetworkConnected)
            {
                NetworkStatusBadge.Text = "Offline (local mode)";
            }
            else if (hasGemini)
            {
                NetworkStatusBadge.Text = "Network · Key stored";
            }
            else
            {
                NetworkStatusBadge.Text = "Network · Online (no key)";
            }

            CoreCallResult rust = XenonCoreBridge.RunHealthCheck();
            RustStatusText.Text = rust.Ok ? GetRes("StatusOk", "OK") : GetRes("StatusWarn", "Warn");
            RustStatusText.Foreground = GetToneBrush(rust.Ok ? "success" : "warning");
            RustDetailText.Text = string.IsNullOrEmpty(rust.Error) ? rust.Summary : rust.Summary + " (" + rust.Error + ")";
            HealthJsonBox.Text = rust.RawJson ?? string.Empty;
            DiagLogBox.Text = await LocalDiagnosticsService.ReadDiagnosticsLogAsync();
            TriggerHorizonPulse(rust.Ok && snap.LocalStorageOk ? "success" : "warning", true);
        }

        // ---- Settings ----

        private async void OnSetLanguageClicked(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            string tag = btn != null ? btn.Tag as string : null;
            if (string.IsNullOrEmpty(tag))
            {
                return;
            }
            _settings.Language = tag;
            SettingsService.ApplyLanguage(tag);
            await SettingsService.SaveAsync(_settings);
            SettingsStatusText.Text = "Language set to " + tag + " (restart app to reload all labels).";
        }

        private async void OnSetDensityClicked(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            string tag = btn != null ? btn.Tag as string : null;
            if (string.IsNullOrEmpty(tag))
            {
                return;
            }
            _settings.Density = tag;
            ApplyDensityAndAcrylic();
            await SettingsService.SaveAsync(_settings);
            SettingsStatusText.Text = "Density set to " + tag + ".";
        }

        private async void OnAcrylicToggled(object sender, RoutedEventArgs e)
        {
            if (AcrylicToggle == null || TopStatusBar == null)
            {
                return;
            }
            _settings.AcrylicEnabled = AcrylicToggle.IsOn;
            ApplyDensityAndAcrylic();
            await SettingsService.SaveAsync(_settings);
        }

        private async void OnSavePortalUrlClicked(object sender, RoutedEventArgs e)
        {
            _settings.DevicePortalUrl = DevicePortalUrlBox.Text.Trim();
            await SettingsService.SaveAsync(_settings);
            SettingsStatusText.Text = "Saved Device Portal endpoint.";
            TriggerHorizonPulse("success", true);
        }

        private void ApplyDensityAndAcrylic()
        {
            bool compact = string.Equals(_settings.Density, "Compact", StringComparison.OrdinalIgnoreCase);
            CenterWorkspaceGrid.Padding = compact ? new Thickness(14, 12, 14, 12) : new Thickness(24, 20, 24, 20);
            CodeEditorBox.FontSize = compact ? 12 : 14;
            TerminalRichOutput.FontSize = compact ? 12 : 14;

            AcrylicToggle.IsOn = _settings.AcrylicEnabled;
            Brush panelBrush = _settings.AcrylicEnabled
                ? (Brush)Application.Current.Resources["XenonPanelAcrylicBrush"]
                : (Brush)Application.Current.Resources["XenonBgPanelBrush"];
            TopStatusBar.Background = panelBrush;
            LeftRailBorder.Background = panelBrush;
            ContextPanel.Background = panelBrush;
        }

        // ---- Confirmation Dialog Helper ----

        private async Task<bool> ConfirmAsync(string title, string message)
        {
            ContentDialog dialog = new ContentDialog
            {
                Title = title,
                Content = message,
                PrimaryButtonText = "Confirm",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };
            ContentDialogResult res = await dialog.ShowAsync();
            return res == ContentDialogResult.Primary;
        }

        private string GetRes(string key, string fallback)
        {
            string value = _resources.GetString(key);
            return string.IsNullOrEmpty(value) ? fallback : value;
        }

        // ---- Gamepad & Keyboard Shortcuts ----

        private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.GamepadLeftTrigger)
            {
                _ltHeld = true;
                if (_rtHeld)
                {
                    OnToggleZenMode(this, null);
                    e.Handled = true;
                }
                return;
            }
            if (e.Key == VirtualKey.GamepadRightTrigger)
            {
                _rtHeld = true;
                if (_ltHeld)
                {
                    OnToggleZenMode(this, null);
                    e.Handled = true;
                }
                return;
            }

            if ((e.OriginalSource is TextBox || e.OriginalSource is PasswordBox || e.OriginalSource is RichEditBox)
                && e.Key != VirtualKey.Escape)
            {
                return;
            }

            CoreVirtualKeyStates ctrlState = Window.Current.CoreWindow.GetKeyState(VirtualKey.Control);
            CoreVirtualKeyStates shiftState = Window.Current.CoreWindow.GetKeyState(VirtualKey.Shift);
            bool ctrlDown = (ctrlState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
            bool shiftDown = (shiftState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

            switch (e.Key)
            {
                case VirtualKey.GamepadLeftShoulder:
                    CycleSection(-1);
                    e.Handled = true;
                    break;
                case VirtualKey.GamepadRightShoulder:
                    CycleSection(1);
                    e.Handled = true;
                    break;
                case VirtualKey.GamepadY:
                    OnTogglePalette(this, null);
                    e.Handled = true;
                    break;
                case VirtualKey.GamepadMenu:
                    OnToggleRadial(this, null);
                    e.Handled = true;
                    break;
                case VirtualKey.GamepadB:
                case VirtualKey.Escape:
                    if (CommandPaletteOverlay.Visibility == Visibility.Visible || RadialOverlay.Visibility == Visibility.Visible)
                    {
                        OnCloseOverlays(this, null);
                        e.Handled = true;
                    }
                    else if (_zenMode)
                    {
                        OnToggleZenMode(this, null);
                        e.Handled = true;
                    }
                    break;
                case VirtualKey.K:
                    if (ctrlDown)
                    {
                        OnTogglePalette(this, null);
                        e.Handled = true;
                    }
                    break;
                case VirtualKey.M:
                    if (ctrlDown)
                    {
                        OnToggleRadial(this, null);
                        e.Handled = true;
                    }
                    break;
                case VirtualKey.B:
                    if (ctrlDown)
                    {
                        OnToggleContextPanel(this, null);
                        e.Handled = true;
                    }
                    break;
                case VirtualKey.Z:
                    if (ctrlDown && shiftDown)
                    {
                        OnToggleZenMode(this, null);
                        e.Handled = true;
                    }
                    break;
            }
        }

        private void OnPageKeyUp(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.GamepadLeftTrigger)
            {
                _ltHeld = false;
            }
            else if (e.Key == VirtualKey.GamepadRightTrigger)
            {
                _rtHeld = false;
            }
        }
    }
}

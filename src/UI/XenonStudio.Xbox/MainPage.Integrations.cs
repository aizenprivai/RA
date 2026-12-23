using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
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
        // ---- Local AI Manager (RA-X & HuggingFace) ----

        private async Task RefreshLocalModelsAsync(bool showBusy)
        {
            if (showBusy) BeginBusy(Loc("Scan LocalState/models…", "Scanning LocalState/models…"));
            try
            {
                _localRaxModels = await AiRouterService.ResolveProvider(AiProviderIds.LocalRax).ListModelsAsync(CancellationToken.None);
                _suppressRaxModelChanged = true;
                try
                {
                    RaxModelsList.ItemsSource = null;
                    RaxModelsList.ItemsSource = _localRaxModels;
                    if (!string.IsNullOrEmpty(_settings.SelectedLocalModel))
                    {
                        RaxModelsList.SelectedItem = _localRaxModels.FirstOrDefault(
                            m => string.Equals(m.ModelId, _settings.SelectedLocalModel, StringComparison.OrdinalIgnoreCase));
                    }
                    else if (_localRaxModels.Count > 0)
                    {
                        RaxModelsList.SelectedIndex = 0;
                        _settings.SelectedLocalModel = _localRaxModels[0].ModelId;
                    }
                }
                finally
                {
                    _suppressRaxModelChanged = false;
                }

                UpdateLocalAiStatusBanner();
                RefreshUnifiedModelPicker();
            }
            finally
            {
                if (showBusy) EndBusy();
            }
        }

        private void UpdateLocalAiStatusBanner()
        {
            RaxEngineStatus st = RaxEngineBridge.GetEngineStatus();
            if (st.Ok && st.Loaded)
            {
                string backend = st.GpuEnabled
                    ? string.Format("GPU {0} ({1:0}% · {2}/{3} mat)", st.GpuAdapter, st.GpuOffloadPct, st.GpuOffloadedMatrices, st.TotalMatrices)
                    : "CPU";
                LocalAiStatusTitle.Text = string.Format("{0} · {1}", st.ModelName, backend);
                LocalAiStatusSub.Text = string.Format("{0} · {1} couches · ctx {2} · {3:0.1} Mo poids · {4} Mo GPU utilisés",
                    st.Architecture, st.Layers, st.MaxCtx, st.WeightMb, st.GpuCurrentUsageMb);
                LocalAiMemoryBar.Maximum = 3801;
                LocalAiMemoryBar.Value = Math.Min(3801, Math.Max(0, st.GpuCurrentUsageMb));
                LocalAiMemoryLabel.Text = string.Format("Mémoire GPU : {0} Mo / 3 801 Mo (Series S) · Series X est. ~8+ Go", st.GpuCurrentUsageMb);
            }
            else
            {
                LocalAiStatusTitle.Text = _localRaxModels.Count > 0
                    ? string.Format(Loc("{0} modèle(s) GGUF prêt(s) — sélectionnez et cliquez Charger & Chatter.",
                        "{0} GGUF model(s) ready — select one and click Load & Chat."), _localRaxModels.Count)
                    : Loc("Aucun modèle GGUF installé — téléchargez un modèle depuis HuggingFace ci-dessous.",
                          "No GGUF model installed — download one from HuggingFace below.");
                LocalAiStatusSub.Text = Loc("Xbox Series S (~5 Go RAM / 3.8 Go GPU) · Series X (~10 Go RAM / ~8+ Go GPU est.)",
                    "Xbox Series S (~5 GB RAM / 3.8 GB GPU) · Series X (~10 GB RAM / ~8+ GB GPU est.)");
                LocalAiMemoryBar.Value = 0;
                LocalAiMemoryLabel.Text = Loc("Mémoire GPU : inactif", "GPU memory: idle");
            }
        }

        private void UpdateLocalRuntimeButtons()
        {
            Brush volt = GetResourceBrush("RaVoltBrush");
            Brush subtle = GetResourceBrush("RaBorderSubtleBrush");
            string mode = (_settings.LocalExecutionMode ?? "auto").ToLowerInvariant();
            ExecModeAutoBtn.BorderBrush = mode == "auto" ? volt : subtle;
            ExecModeGpuBtn.BorderBrush = mode == "gpu" ? volt : subtle;
            ExecModeCpuBtn.BorderBrush = mode == "cpu" ? volt : subtle;

            int ctx = _settings.LocalContextLength > 0 ? _settings.LocalContextLength : 2048;
            Ctx1024Btn.BorderBrush = ctx == 1024 ? volt : subtle;
            Ctx2048Btn.BorderBrush = ctx == 2048 ? volt : subtle;
            Ctx4096Btn.BorderBrush = ctx == 4096 ? volt : subtle;
        }

        private async void OnSetExecModeClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            string mode = btn != null ? (btn.Tag as string ?? "auto") : "auto";
            _settings.LocalExecutionMode = mode;
            RaxLocalProvider.PreferredExecutionMode = mode;
            UpdateLocalRuntimeButtons();
            await SettingsService.SaveAsync(_settings);
        }

        private async void OnSetContextLengthClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            int ctx = 2048;
            if (btn != null && btn.Tag is string) int.TryParse((string)btn.Tag, out ctx);
            _settings.LocalContextLength = Math.Max(512, Math.Min(4096, ctx));
            RaxLocalProvider.PreferredContextLength = _settings.LocalContextLength;
            UpdateLocalRuntimeButtons();
            await SettingsService.SaveAsync(_settings);
        }

        private async void OnScanRaxModelsClick(object sender, RoutedEventArgs e)
        {
            await RefreshLocalModelsAsync(true);
        }

        private async void OnRaxModelSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressRaxModelChanged) return;
            AiModelDescriptor picked = RaxModelsList.SelectedItem as AiModelDescriptor;
            if (picked == null) return;
            _settings.SelectedLocalModel = picked.ModelId;
            await SettingsService.SaveAsync(_settings);
            RefreshUnifiedModelPicker();
        }

        private async void OnLoadSelectedRaxModelClick(object sender, RoutedEventArgs e)
        {
            AiModelDescriptor picked = RaxModelsList.SelectedItem as AiModelDescriptor;
            string modelId = picked != null ? picked.ModelId : _settings.SelectedLocalModel;
            bool ok = await LoadLocalModelInternalAsync(modelId, true);
            if (ok)
            {
                SelectPillar("chat", true);
            }
        }

        private async Task<bool> LoadLocalModelInternalAsync(string modelId, bool showBusy)
        {
            string fullPath = RaxLocalProvider.ResolveModelFullPath(modelId);
            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
            {
                LocalAiStatusTitle.Text = Loc("Sélectionnez d'abord un fichier .gguf installé.", "Select an installed .gguf file first.");
                return false;
            }

            if (showBusy) BeginBusy(Loc("Chargement modèle RA-X…", "Loading RA-X model…"));
            SetAgentPulseState(false, false, false, true, "RA-X Load");
            try
            {
                int ctx = _settings.LocalContextLength > 0 ? _settings.LocalContextLength : 2048;
                bool useGpu = RaxLocalProvider.ShouldUseGpu();
                RaxEngineStatus st = await Task.Run(() => RaxEngineBridge.LoadModel(fullPath, ctx, useGpu));
                if (st.Ok && st.Loaded)
                {
                    _settings.SelectedLocalModel = modelId;
                    _settings.ActiveAiProvider = AiProviderIds.LocalRax;
                    await SettingsService.SaveAsync(_settings);
                    await RefreshLocalModelsAsync(false);
                    SetHorizonState("ok", string.Format("RA-X prêt : {0} ({1})", st.ModelName, st.GpuEnabled ? "GPU" : "CPU"));
                    return true;
                }
                LocalAiStatusTitle.Text = Loc("Échec chargement RA-X : ", "RA-X load failed: ") + st.Error;
                SetHorizonState("error", st.Error);
                return false;
            }
            finally
            {
                SetAgentPulseState(false, false, false, false, string.Empty);
                if (showBusy) EndBusy();
            }
        }

        private async Task TryAutoLoadLastLocalModelAsync()
        {
            await LoadLocalModelInternalAsync(_settings.SelectedLocalModel, false);
        }

        private async void OnUnloadRaxModelClick(object sender, RoutedEventArgs e)
        {
            await Task.Run(() => RaxEngineBridge.UnloadModel());
            await RefreshLocalModelsAsync(false);
            SetHorizonState("ready", Loc("Modèle déchargé (mémoire libérée).", "Model unloaded (memory freed)."));
        }

        private async void OnDeleteRaxModelClick(object sender, RoutedEventArgs e)
        {
            AiModelDescriptor picked = RaxModelsList.SelectedItem as AiModelDescriptor;
            if (picked == null) return;
            if (!await EnsurePermissionAsync("delete_file", picked.DisplayName,
                "Supprimer définitivement ce fichier modèle GGUF ?", "Permanently delete this GGUF model file?"))
            {
                return;
            }
            if (picked.IsLoaded)
            {
                await Task.Run(() => RaxEngineBridge.UnloadModel());
            }
            await RaxModelDownloadService.DeleteInstalledModelAsync(picked.ModelId);
            await RefreshLocalModelsAsync(false);
        }

        // ---- HuggingFace Search & Streaming Download ----

        private async void OnSearchHuggingFaceClick(object sender, RoutedEventArgs e)
        {
            BeginBusy("HuggingFace…");
            try
            {
                List<RaxCatalogModel> found = await RaxModelDownloadService.SearchHuggingFaceGgufAsync(HfSearchBox.Text, CancellationToken.None);
                HfCatalogList.ItemsSource = found;
                HfDownloadStatusText.Text = string.Format(Loc("{0} fichier(s) GGUF trouvé(s) sur HuggingFace.", "{0} GGUF file(s) found on HuggingFace."), found.Count);
            }
            catch (Exception ex)
            {
                HfDownloadStatusText.Text = "HuggingFace : " + ex.Message;
            }
            finally
            {
                EndBusy();
            }
        }

        private void OnResetCuratedCatalogClick(object sender, RoutedEventArgs e)
        {
            HfSearchBox.Text = string.Empty;
            HfCatalogList.ItemsSource = RaxModelDownloadService.GetCuratedXboxCatalog();
            HfDownloadStatusText.Text = Loc("Catalogue recommandé Xbox Series S & X affiché.", "Showing curated Xbox Series S & X catalog.");
        }

        private async void OnDownloadSelectedHfModelClick(object sender, RoutedEventArgs e)
        {
            RaxCatalogModel item = HfCatalogList.SelectedItem as RaxCatalogModel;
            if (item == null)
            {
                HfDownloadStatusText.Text = Loc("Sélectionnez d'abord un modèle dans la liste HuggingFace.", "Select a model from the HuggingFace list first.");
                return;
            }
            if (!await EnsurePermissionAsync("network_access", item.FileName,
                "Télécharger ce modèle GGUF depuis HuggingFace vers LocalState/models ?",
                "Download this GGUF model from HuggingFace to LocalState/models?"))
            {
                return;
            }

            CancelAndDisposeCts(ref _hfDownloadCts);
            CancellationTokenSource dlCts = new CancellationTokenSource();
            _hfDownloadCts = dlCts;
            HfDownloadBtn.IsEnabled = false;
            HfCancelDownloadBtn.Visibility = Visibility.Visible;
            HfDownloadProgressBar.Visibility = Visibility.Visible;
            HfDownloadProgressBar.Value = 0;
            SetAgentPulseState(false, false, false, true, "HF Download");

            try
            {
                RaxDownloadResult res = await RaxModelDownloadService.DownloadModelAsync(
                    item.DownloadUrl,
                    item.FileName,
                    prog =>
                    {
                        if (_isUnloaded || Dispatcher == null) return;
                        var _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                        {
                            HfDownloadProgressBar.Value = prog.Percent;
                            HfDownloadStatusText.Text = prog.StatusText;
                        });
                    },
                    dlCts.Token);

                if (res.Ok)
                {
                    HfDownloadProgressBar.Value = 100;
                    HfDownloadStatusText.Text = Loc("Téléchargé : ", "Downloaded: ") + res.FileName;
                    _settings.SelectedLocalModel = "local:" + res.FileName;
                    await SettingsService.SaveAsync(_settings);
                    await RefreshLocalModelsAsync(false);
                }
                else
                {
                    HfDownloadStatusText.Text = res.ErrorMessage;
                }
            }
            finally
            {
                HfDownloadBtn.IsEnabled = true;
                HfCancelDownloadBtn.Visibility = Visibility.Collapsed;
                SetAgentPulseState(false, false, false, false, string.Empty);
                if (ReferenceEquals(_hfDownloadCts, dlCts)) _hfDownloadCts = null;
                dlCts.Dispose();
            }
        }

        private void OnCancelHfDownloadClick(object sender, RoutedEventArgs e)
        {
            CancelAndDisposeCts(ref _hfDownloadCts);
        }

        private void OnSaveHfTokenClick(object sender, RoutedEventArgs e)
        {
            if (SecretsService.SaveSecret(SecretsService.ResourceHuggingFace, "hf-token", HfTokenBox.Password))
            {
                HfTokenBox.Password = string.Empty;
                HfDownloadStatusText.Text = Loc("Token HuggingFace enregistré dans PasswordVault.", "HuggingFace token saved in PasswordVault.");
            }
        }

        private void OnDeleteHfTokenClick(object sender, RoutedEventArgs e)
        {
            SecretsService.DeleteSecret(SecretsService.ResourceHuggingFace);
            HfDownloadStatusText.Text = Loc("Token HuggingFace supprimé.", "HuggingFace token removed.");
        }

        // ---- Cloud Gemini (Settings) ----

        private async void OnSaveGeminiKeyClick(object sender, RoutedEventArgs e)
        {
            if (SecretsService.SaveSecret(SecretsService.ResourceGemini, "gemini", GeminiKeyBox.Password))
            {
                GeminiKeyBox.Password = string.Empty;
                GeminiDiscoveryStatus.Text = Loc("Clé API enregistrée dans PasswordVault.", "API key saved in PasswordVault.");
                RefreshUnifiedModelPicker();
                await Task.CompletedTask;
            }
        }

        private void OnDeleteGeminiKeyClick(object sender, RoutedEventArgs e)
        {
            SecretsService.DeleteSecret(SecretsService.ResourceGemini);
            GeminiDiscoveryStatus.Text = Loc("Clé API Gemini supprimée.", "Gemini API key deleted.");
            RefreshUnifiedModelPicker();
        }

        private async void OnDiscoverGeminiModelsClick(object sender, RoutedEventArgs e)
        {
            DiscoverModelsBtn.IsEnabled = false;
            BeginBusy("Découverte Gemini…");
            try
            {
                GeminiDiscoveryResult res = await GeminiDiscoveryService.FetchAvailableModelsAsync();
                GeminiDiscoveryStatus.Text = res.StatusMessage;
                _discoveredModels = res.Models ?? new List<GeminiModelInfo>();
                if (res.Ok && _discoveredModels.Count > 0 && string.IsNullOrEmpty(_settings.SelectedGeminiModel))
                {
                    _settings.SelectedGeminiModel = _discoveredModels[0].Name;
                    await SettingsService.SaveAsync(_settings);
                }
                RefreshUnifiedModelPicker();
            }
            finally
            {
                DiscoverModelsBtn.IsEnabled = true;
                EndBusy();
            }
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
            GeminiDiscoveryStatus.Text = Loc("Paramètres de génération sauvegardés.", "Generation settings saved.");
        }

        // ---- Secondary Integrations (GitHub & Device Portal in Settings) ----

        private void OnSaveGitHubTokenClick(object sender, RoutedEventArgs e)
        {
            if (SecretsService.SaveSecret(SecretsService.ResourceGitHub, "github-pat", GitHubTokenBox.Password))
            {
                GitHubTokenBox.Password = string.Empty;
                GitHubStatusText.Text = Loc("Token GitHub enregistré.", "GitHub PAT saved.");
            }
        }

        private async void OnVerifyGitHubClick(object sender, RoutedEventArgs e)
        {
            _settings.GitHubOwner = GitHubOwnerBox.Text;
            _settings.GitHubRepo = GitHubRepoBox.Text;
            await SettingsService.SaveAsync(_settings);
            GitHubApiResult<GitHubUserInfo> res = await GitHubService.VerifyAuthAsync(CancellationToken.None);
            GitHubStatusText.Text = res.Ok && res.Data != null
                ? Loc("Connecté : ", "Connected: ") + res.Data.Login
                : res.ErrorMessage;
        }

        private async void OnSavePortalConfigClick(object sender, RoutedEventArgs e)
        {
            _settings.DevicePortalUrl = PortalUrlBox.Text;
            _settings.DevicePortalAllowSelfSignedCert = PortalAllowSelfSignedCheck.IsChecked == true;
            await SettingsService.SaveAsync(_settings);
            PortalStatusText.Text = Loc("Device Portal enregistré.", "Device Portal saved.");
        }

        private async void OnTestPortalClick(object sender, RoutedEventArgs e)
        {
            DevicePortalOpResult<string> res = await DevicePortalService.GetMachineNameAsync(
                PortalUrlBox.Text, PortalAllowSelfSignedCheck.IsChecked == true, CancellationToken.None);
            PortalStatusText.Text = res.Message;
        }

        // ---- Advanced Diagnostics, Benchmarks & Automated Xbox RA-X Validation ----

        private async void OnRunRaxProbeClick(object sender, RoutedEventArgs e)
        {
            BeginBusy(Loc("Sonde D3D12 RA-X…", "Running RA-X D3D12 probe…"));
            try
            {
                RaxProbeReport p = await Task.Run(() => RaxEngineBridge.RunHardwareProbe());
                if (p.Ok)
                {
                    RaxHardwareSummaryText.Text = string.Format(
                        "{0} · SM {1} · DP4A={2} · UMA={3} (CC={4}) · Budget GPU {5} Mo · RT {6:0.1} µs",
                        p.AdapterName, p.ShaderModel, p.SupportsDp4a ? "OK" : "NO",
                        p.IsUma ? "1" : "0", p.IsCacheCoherentUma ? "1" : "0",
                        p.GpuBudgetMb, p.RoundTripMedianUs);
                    RaxKernelMetricsText.Text = string.Format(
                        "DEFAULT {0:0.1} GB/s · Q4_0 {1:0.1} GB/s ({2}) · Q4_K {3:0.1} GB/s ({4}) · RMSNorm {5:0.1} GB/s ({6}) · SwiGLU {7:0.1} GB/s ({8})",
                        p.DefaultHeapBandwidthGbs, p.Q4GemvGbs, p.Q4ParityOk ? "OK" : "ERR",
                        p.Q4KGemvGbs, p.Q4KParityOk ? "OK" : "ERR",
                        p.RmsNormMulGbs, p.RmsNormMulParityOk ? "OK" : "ERR",
                        p.SwiGluGbs, p.SwiGluParityOk ? "OK" : "ERR");
                }
                else
                {
                    RaxHardwareSummaryText.Text = Loc("Sonde RA-X indisponible : ", "RA-X probe unavailable: ") + (p.Error ?? "rax_probe.dll absent");
                }
            }
            finally
            {
                EndBusy();
            }
        }

        private async void OnRunDiagnosticsClick(object sender, RoutedEventArgs e)
        {
            await RunDiagnosticsAsync();
        }

        private async void OnClearDiagnosticsLogClick(object sender, RoutedEventArgs e)
        {
            await LocalDiagnosticsService.ClearDiagnosticsLogAsync();
            await RunDiagnosticsAsync();
        }

        private async Task RunDiagnosticsAsync()
        {
            DiagnosticsSnapshot snap = await LocalDiagnosticsService.CollectAsync();
            CoreCallResult rust = XenonCoreBridge.RunHealthCheck();
            string logText = await LocalDiagnosticsService.ReadDiagnosticsLogAsync();
            string bootTail = ReadBootLogTail();
            RaxProbeReport raxProbe = await Task.Run(() => RaxEngineBridge.RunHardwareProbe());
            string raxDetail = raxProbe.Ok ? raxProbe.RawJson : ("unavailable: " + (raxProbe.Error ?? "not staged"));

            if (DiagnosticsLogOutput != null)
            {
                DiagnosticsLogOutput.Text =
                    "--- Platform ---\n" + snap.DeviceFamily + " | LocalFolder=" + snap.LocalStorageOk + " | Vault=" + snap.PasswordVaultOk +
                    "\n\n--- xenon_core.dll ---\n" + rust.RawJson +
                    "\n\n--- rax_probe.dll ---\n" + raxDetail +
                    "\n\n--- boot_log.txt ---\n" + bootTail +
                    "\n\n--- diagnostics.log ---\n" + logText;
            }
            SetHorizonState(rust.Ok && snap.LocalStorageOk ? "ok" : "warn", rust.Summary);
        }

        private async Task RunPendingRaxValidationAsync()
        {
            try
            {
                string triggerPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, RaxValidationService.TriggerFileName);
                if (!File.Exists(triggerPath)) return;
                App.WriteBootLog("[RA-X VALIDATION] Startup trigger detected");
                RaxValidationOutcome outcome = await RaxValidationService.TryRunPendingAsync(msg =>
                {
                    if (_isUnloaded || Dispatcher == null) return;
                    var _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => SetHorizonState("busy", msg));
                });
                if (outcome != null && !_isUnloaded && Dispatcher != null)
                {
                    await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
                    {
                        SetHorizonState(outcome.Passed ? "ok" : "warn", "RA-X validation: " + outcome.Status);
                        await RefreshLocalModelsAsync(false);
                    });
                }
            }
            catch (Exception ex)
            {
                App.WriteBootLog("[RA-X VALIDATION ERROR] " + ex);
            }
        }

        private string ReadBootLogTail()
        {
            try
            {
                string logPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "boot_log.txt");
                if (!File.Exists(logPath)) return "(absent)";
                string[] lines = File.ReadAllLines(logPath);
                int start = Math.Max(0, lines.Length - 20);
                return string.Join("\n", lines.Skip(start));
            }
            catch (Exception ex) { return "(err: " + ex.Message + ")"; }
        }

        // ---- Settings Visuals & Toggles ----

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

            double monoSize = string.Equals(density, "Compact", StringComparison.OrdinalIgnoreCase) ? 12
                : (string.Equals(density, "Studio", StringComparison.OrdinalIgnoreCase) ? 13 : 14);
            TerminalOutputRich.FontSize = monoSize;
            CodeViewerRich.FontSize = monoSize;

            AcrylicToggle.IsChecked = _settings.AcrylicEnabled;
            ReducedMotionToggle.IsChecked = _settings.ReducedMotion;
            AutoLoadModelToggle.IsChecked = _settings.AutoLoadLastModelOnStartup;

            Brush railBg = _settings.AcrylicEnabled ? GetResourceBrush("RaRailAcrylicBrush") : GetResourceBrush("RaVoidBrush");
            TopBar.Background = railBg;
            SessionsSidebar.Background = railBg;
            RightDockPane.Background = railBg;
            ComposerChassis.Background = _settings.AcrylicEnabled
                ? GetResourceBrush("RaSmokedComposerAcrylicBrush")
                : GetResourceBrush("RaAnodizedSurfaceBrush");
            ComposerPlusDrawer.Background = _settings.AcrylicEnabled
                ? GetResourceBrush("RaSmokedIndigoAcrylicBrush")
                : GetResourceBrush("RaIndigoBezelBrush");

            PillarSettingsBtn.Content = Loc("Paramètres", "Settings");
            HomeTitleText.Text = Loc("Que voulez-vous accomplir ?", "What would you like to build?");
            HomePromptBox.PlaceholderText = Loc("Demandez à RA d'écrire, analyser ou exécuter une commande…", "Ask RA to write, analyze, or run a command…");
            HomeSendBtn.Content = Loc("Envoyer ↵", "Send ↵");
            SidebarNewSessionBtn.Content = Loc("+ Nouvelle conversation", "+ New conversation");
            UpdateAutonomyUi();
        }

        private async void OnSetFrenchClick(object sender, RoutedEventArgs e)
        {
            _settings.Language = "fr-FR";
            SettingsService.ApplyLanguage("fr-FR");
            await SettingsService.SaveAsync(_settings);
            ApplySettingsVisuals();
        }

        private async void OnSetEnglishClick(object sender, RoutedEventArgs e)
        {
            _settings.Language = "en-US";
            SettingsService.ApplyLanguage("en-US");
            await SettingsService.SaveAsync(_settings);
            ApplySettingsVisuals();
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
        }

        private async void OnAutoLoadModelToggleChanged(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            _settings.AutoLoadLastModelOnStartup = AutoLoadModelToggle.IsChecked == true;
            await SettingsService.SaveAsync(_settings);
        }
    }
}

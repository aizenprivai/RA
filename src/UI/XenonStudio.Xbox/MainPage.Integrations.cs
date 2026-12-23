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

        // ---- Local AI / RA-X Observatory ----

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
                        p.AdapterName,
                        p.ShaderModel,
                        p.SupportsDp4a ? "OK" : "NO",
                        p.IsUma ? "1" : "0",
                        p.IsCacheCoherentUma ? "1" : "0",
                        p.GpuBudgetMb,
                        p.RoundTripMedianUs);
                    RaxKernelMetricsText.Text = string.Format(
                        "DEFAULT {0:0.1} GB/s · Q4_0 {1:0.1} GB/s ({2}) · Q4_K {3:0.1} GB/s ({4}) · RMSNorm {5:0.1} GB/s ({6}) · SwiGLU {7:0.1} GB/s ({8})",
                        p.DefaultHeapBandwidthGbs,
                        p.Q4GemvGbs, p.Q4ParityOk ? "OK" : "ERR",
                        p.Q4KGemvGbs, p.Q4KParityOk ? "OK" : "ERR",
                        p.RmsNormMulGbs, p.RmsNormMulParityOk ? "OK" : "ERR",
                        p.SwiGluGbs, p.SwiGluParityOk ? "OK" : "ERR");
                    await ActivityService.RecordAsync("ai", "ok", "RA-X D3D12 Probe OK", p.AdapterName + " SM " + p.ShaderModel, "ai");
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

        private async void OnScanRaxModelsClick(object sender, RoutedEventArgs e)
        {
            BeginBusy(Loc("Scan LocalState/models…", "Scanning LocalState/models…"));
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
                }
                finally
                {
                    _suppressRaxModelChanged = false;
                }
                RaxHardwareSummaryText.Text = _localRaxModels.Count == 0
                    ? Loc("Aucun fichier .gguf trouvé dans LocalState/models/. Copiez un modèle via Device Portal ou USB.",
                          "No .gguf files found in LocalState/models/. Copy a model via Device Portal or USB.")
                    : string.Format(Loc("{0} modèle(s) GGUF inspecté(s) via Rust.", "{0} GGUF model(s) inspected via Rust."), _localRaxModels.Count);
                UpdateComposerSummary();
            }
            finally
            {
                EndBusy();
            }
        }

        private async void OnRaxModelSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressRaxModelChanged) return;
            AiModelDescriptor picked = RaxModelsList.SelectedItem as AiModelDescriptor;
            if (picked == null) return;
            _settings.SelectedLocalModel = picked.ModelId;
            await SettingsService.SaveAsync(_settings);
            UpdateComposerSummary();
        }

        private async void OnLoadSelectedRaxModelClick(object sender, RoutedEventArgs e)
        {
            AiModelDescriptor picked = RaxModelsList.SelectedItem as AiModelDescriptor;
            string modelId = picked != null ? picked.ModelId : _settings.SelectedLocalModel;
            string fullPath = RaxLocalProvider.ResolveModelFullPath(modelId);
            if (string.IsNullOrEmpty(fullPath))
            {
                RaxHardwareSummaryText.Text = Loc("Sélectionnez d'abord un fichier .gguf dans la liste.", "Select a .gguf file from the list first.");
                return;
            }

            BeginBusy(Loc("Chargement modèle GGUF (RA-X)…", "Loading GGUF model (RA-X)…"));
            try
            {
                RaxEngineStatus st = await Task.Run(() => RaxEngineBridge.LoadModel(fullPath, 2048, true));
                if (st.Ok && st.Loaded)
                {
                    _settings.SelectedLocalModel = modelId;
                    _settings.ActiveAiProvider = AiProviderIds.LocalRax;
                    await SettingsService.SaveAsync(_settings);
                    RaxHardwareSummaryText.Text = string.Format(
                        "{0} CHARGÉ · {1} ({2}, {3} couches, {4:0.1} Mo) · {5}",
                        st.EngineVersion,
                        st.ModelName,
                        st.Architecture,
                        st.Layers,
                        st.WeightMb,
                        st.GpuEnabled ? ("D3D12 DP4A (" + st.GpuOffloadedMatrices + " mat)") : "CPU");
                    await ActivityService.RecordAsync("ai", "ok", "RA-X Modèle chargé", st.ModelName, "ai");
                    OnScanRaxModelsClick(null, null);
                }
                else
                {
                    RaxHardwareSummaryText.Text = Loc("Échec chargement RA-X : ", "RA-X load failed: ") + st.Error;
                }
                UpdateComposerSummary();
            }
            finally
            {
                EndBusy();
            }
        }

        private async void OnUnloadRaxModelClick(object sender, RoutedEventArgs e)
        {
            RaxEngineStatus st = await Task.Run(() => RaxEngineBridge.UnloadModel());
            RaxHardwareSummaryText.Text = st.Ok
                ? Loc("Modèle RA-X déchargé (mémoire libérée).", "RA-X model unloaded (memory freed).")
                : ("RA-X: " + st.Error);
            OnScanRaxModelsClick(null, null);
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

        private string GetSelectedGitHubBranch()
        {
            GitHubBranchInfo br = GitHubBranchCombo.SelectedItem as GitHubBranchInfo;
            return br != null && !string.IsNullOrWhiteSpace(br.Name) ? br.Name : "main";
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
                GitHubApiResult<List<GitHubBranchInfo>> branches = await GitHubService.ListBranchesAsync(owner, repo, CancellationToken.None);
                string activeBranch = GetSelectedGitHubBranch();
                if (branches.Ok && branches.Data != null && branches.Data.Count > 0)
                {
                    _suppressGitHubBranchChanged = true;
                    try
                    {
                        GitHubBranchCombo.ItemsSource = branches.Data;
                        GitHubBranchInfo match = branches.Data.FirstOrDefault(b => string.Equals(b.Name, activeBranch, StringComparison.OrdinalIgnoreCase))
                            ?? branches.Data.FirstOrDefault(b => string.Equals(b.Name, "main", StringComparison.OrdinalIgnoreCase))
                            ?? branches.Data[0];
                        GitHubBranchCombo.SelectedItem = match;
                        activeBranch = match.Name;
                    }
                    finally
                    {
                        _suppressGitHubBranchChanged = false;
                    }
                }

                GitHubApiResult<List<GitHubWorkflowRunInfo>> runs = await GitHubService.ListWorkflowRunsAsync(owner, repo, CancellationToken.None);
                GitHubApiResult<List<GitHubCommitInfo>> commits = await GitHubService.ListCommitsAsync(owner, repo, activeBranch, CancellationToken.None);
                GitHubApiResult<List<GitHubIssueInfo>> issues = await GitHubService.ListIssuesAsync(owner, repo, CancellationToken.None);
                GitHubApiResult<List<GitHubPullRequestInfo>> prs = await GitHubService.ListPullRequestsAsync(owner, repo, CancellationToken.None);

                GitHubRunsList.ItemsSource = runs.Data;
                GitHubCommitsList.ItemsSource = commits.Data;
                GitHubIssuesList.ItemsSource = issues.Data;
                GitHubPrsList.ItemsSource = prs.Data;
                GitHubStatusText.Text = runs.Ok
                    ? Loc("Données chargées pour ", "Loaded data for ") + owner + "/" + repo + " (" + activeBranch + ")"
                    : (runs.ErrorMessage ?? commits.ErrorMessage);
            }
            finally
            {
                EndBusy();
            }
        }

        private async void OnGitHubBranchSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressGitHubBranchChanged) return;
            string branch = GetSelectedGitHubBranch();
            BeginBusy("Commits " + branch + "…");
            try
            {
                GitHubApiResult<List<GitHubCommitInfo>> commits = await GitHubService.ListCommitsAsync(
                    GitHubOwnerBox.Text, GitHubRepoBox.Text, branch, CancellationToken.None);
                GitHubCommitsList.ItemsSource = commits.Data;
                GitHubStatusText.Text = commits.Ok
                    ? Loc("Branche active : ", "Active branch: ") + branch
                    : commits.ErrorMessage;
            }
            finally
            {
                EndBusy();
            }
        }

        private async void OnCommitActiveFileToGitHubClick(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null)
            {
                GitHubStatusText.Text = Loc("Ouvrez d'abord un fichier dans Code Studio pour le pousser.", "Open a file in Code Studio first to commit & push.");
                return;
            }
            string owner = GitHubOwnerBox.Text;
            string repo = GitHubRepoBox.Text;
            string branch = GetSelectedGitHubBranch();
            string remotePath = string.IsNullOrWhiteSpace(GitHubCommitPathBox.Text) ? _activeTab.RelativePath : GitHubCommitPathBox.Text.Trim();
            string msg = GitHubCommitMsgBox.Text;

            if (!await EnsurePermissionAsync(
                "git_operation",
                owner + "/" + repo + ":" + branch + " -> " + remotePath,
                "Pousser le fichier actif sur GitHub via l'API Contents REST ?",
                "Commit & push the active file to GitHub via REST Contents API?"))
            {
                return;
            }

            BeginBusy("GitHub Commit & Push…");
            try
            {
                GitHubApiResult<string> res = await GitHubService.CommitFileAsync(
                    owner, repo, branch, remotePath, _activeTab.Content ?? string.Empty, msg, CancellationToken.None);
                GitHubStatusText.Text = res.Ok
                    ? Loc("Commit poussé : ", "Commit pushed: ") + res.Data + " (" + branch + ")"
                    : res.ErrorMessage;
                if (res.Ok)
                {
                    GitHubCommitMsgBox.Text = string.Empty;
                    await ActivityService.RecordAsync("git", "ok", "GitHub Push OK", remotePath + " @ " + res.Data, "github");
                    GitHubApiResult<List<GitHubCommitInfo>> commits = await GitHubService.ListCommitsAsync(owner, repo, branch, CancellationToken.None);
                    GitHubCommitsList.ItemsSource = commits.Data;
                }
            }
            finally
            {
                EndBusy();
            }
        }

        private async void OnLoadRunArtifactsClick(object sender, RoutedEventArgs e)
        {
            GitHubWorkflowRunInfo run = GitHubRunsList.SelectedItem as GitHubWorkflowRunInfo;
            if (run == null)
            {
                GitHubStatusText.Text = Loc("Sélectionnez d'abord un workflow Actions.", "Select an Actions workflow run first.");
                return;
            }
            BeginBusy("Artefacts Actions…");
            try
            {
                GitHubApiResult<List<GitHubArtifactInfo>> res = await GitHubService.ListWorkflowArtifactsAsync(
                    GitHubOwnerBox.Text, GitHubRepoBox.Text, run.Id, CancellationToken.None);
                GitHubArtifactsList.ItemsSource = res.Data;
                GitHubStatusText.Text = res.Ok
                    ? string.Format(Loc("{0} artefact(s) pour le run #{1}.", "{0} artifact(s) for run #{1}."), res.Data.Count, run.Id)
                    : res.ErrorMessage;
            }
            finally
            {
                EndBusy();
            }
        }

        private async void OnDownloadGitHubArtifactClick(object sender, RoutedEventArgs e)
        {
            GitHubArtifactInfo art = GitHubArtifactsList.SelectedItem as GitHubArtifactInfo;
            if (art == null)
            {
                GitHubStatusText.Text = Loc("Sélectionnez d'abord un artefact CI.", "Select a CI artifact first.");
                return;
            }
            BeginBusy("Téléchargement artefact…");
            try
            {
                GitHubApiResult<string> res = await GitHubService.DownloadArtifactZipAsync(
                    GitHubOwnerBox.Text, GitHubRepoBox.Text, art.Id, art.Name, CancellationToken.None);
                GitHubStatusText.Text = res.Ok
                    ? Loc("Artefact enregistré : ", "Artifact saved: ") + res.Data
                    : res.ErrorMessage;
                if (res.Ok)
                {
                    await ActivityService.RecordAsync("git", "ok", "Artefact CI téléchargé", res.Data, "github");
                }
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

        private async Task RunPendingRaxValidationAsync()
        {
            try
            {
                string triggerPath = System.IO.Path.Combine(
                    ApplicationData.Current.LocalFolder.Path,
                    RaxValidationService.TriggerFileName);
                if (!File.Exists(triggerPath)) return;

                App.WriteBootLog("[RA-X VALIDATION] Startup trigger detected");
                RaxValidationOutcome outcome = await RaxValidationService.TryRunPendingAsync(message =>
                {
                    if (_isUnloaded || Dispatcher == null || RaxHardwareSummaryText == null) return;
                    var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        if (!_isUnloaded && RaxHardwareSummaryText != null)
                        {
                            RaxHardwareSummaryText.Text = Loc("Validation RA-X : ", "RA-X validation: ") + message;
                        }
                    });
                });

                if (outcome == null || _isUnloaded || Dispatcher == null) return;
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_isUnloaded || RaxHardwareSummaryText == null) return;
                    if (outcome.Passed)
                    {
                        RaxHardwareSummaryText.Text = string.Format(
                            Loc("Validation Xbox RA-X RÉUSSIE · {0} · GPU {1} · prefill {2:0.1} tok/s · decode {3:0.1} tok/s",
                                "Xbox RA-X validation PASSED · {0} · GPU {1} · prefill {2:0.1} tok/s · decode {3:0.1} tok/s"),
                            outcome.ModelFileName,
                            outcome.GpuUsed ? "OK" : "NO",
                            outcome.PrefillTokPerSec,
                            outcome.DecodeTokPerSec);
                    }
                    else
                    {
                        RaxHardwareSummaryText.Text = Loc("Validation Xbox RA-X ÉCHOUÉE : ", "Xbox RA-X validation FAILED: ") +
                            (string.IsNullOrEmpty(outcome.Error) ? outcome.ModelFileName : outcome.Error);
                    }
                });
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("RaxValidationService", ex.Message);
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
            if (ComposerChassis != null)
            {
                ComposerChassis.Background = _settings.AcrylicEnabled
                    ? GetResourceBrush("RaSmokedComposerAcrylicBrush")
                    : GetResourceBrush("RaAnodizedSurfaceBrush");
            }
            if (ComposerPlusDrawer != null)
            {
                ComposerPlusDrawer.Background = _settings.AcrylicEnabled
                    ? GetResourceBrush("RaSmokedIndigoAcrylicBrush")
                    : GetResourceBrush("RaIndigoBezelBrush");
            }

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

    }

}


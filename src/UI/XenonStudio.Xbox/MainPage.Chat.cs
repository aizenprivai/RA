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

    }

}


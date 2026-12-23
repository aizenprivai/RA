using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using XenonStudio.Xbox.Interop;
using XenonStudio.Xbox.Models;
using XenonStudio.Xbox.Services;
using XenonStudio.Xbox.Services.AI;

namespace XenonStudio.Xbox
{
    public sealed partial class MainPage : Page
    {
        // ---- Persistent Conversation Sessions ----

        private async Task LoadConversationSessionsAsync()
        {
            _sessions = await ConversationService.LoadSessionsAsync();
            await RefreshProjectsConversationsSidebarAsync();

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
            await RefreshProjectsConversationsSidebarAsync();
        }

        private async Task RefreshProjectsConversationsSidebarAsync()
        {
            if (SidebarProjectsTreePanel == null) return;
            List<ProjectInfo> projects = await WorkspaceService.ListProjectsAsync(_settings.ActiveWorkspaceId);

            // Collect ordered unique project names (workspace projects + any project referenced by sessions)
            List<string> projectNames = new List<string>();
            for (int i = 0; i < projects.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(projects[i].Name) &&
                    !projectNames.Any(p => string.Equals(p, projects[i].Name, StringComparison.OrdinalIgnoreCase)))
                {
                    projectNames.Add(projects[i].Name);
                }
            }
            if (!string.IsNullOrWhiteSpace(_settings.ActiveProjectName) &&
                !projectNames.Any(p => string.Equals(p, _settings.ActiveProjectName, StringComparison.OrdinalIgnoreCase)))
            {
                projectNames.Insert(0, _settings.ActiveProjectName);
            }
            for (int i = 0; i < _sessions.Count; i++)
            {
                string pn = string.IsNullOrWhiteSpace(_sessions[i].ProjectName) ? "RA-Starter" : _sessions[i].ProjectName;
                if (!projectNames.Any(p => string.Equals(p, pn, StringComparison.OrdinalIgnoreCase)))
                {
                    projectNames.Add(pn);
                }
            }

            SidebarProjectsTreePanel.Children.Clear();
            Brush volt = GetResourceBrush("RaVoltBrush");
            Brush primary = GetResourceBrush("RaTextPrimaryBrush");
            Brush secondary = GetResourceBrush("RaTextSecondaryBrush");
            Brush muted = GetResourceBrush("RaTextMutedBrush");
            Brush subtle = GetResourceBrush("RaBorderSubtleBrush");
            Brush indigoTint = GetResourceBrush("RaSmokedIndigoAcrylicBrush");
            Brush transparent = new SolidColorBrush(Windows.UI.Colors.Transparent);
            FontFamily monoFont = (FontFamily)Application.Current.Resources["RaMonoFont"];

            for (int p = 0; p < projectNames.Count; p++)
            {
                string projName = projectNames[p];
                bool isActiveProj = string.Equals(projName, _settings.ActiveProjectName, StringComparison.OrdinalIgnoreCase);
                bool isCollapsed = _collapsedSidebarProjects.Contains(projName);

                List<ConversationSession> projSessions = _sessions
                    .Where(s => string.Equals(
                        string.IsNullOrWhiteSpace(s.ProjectName) ? "RA-Starter" : s.ProjectName,
                        projName, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                // Project header row
                Button projBtn = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(10, 7, 10, 7),
                    CornerRadius = new CornerRadius(5),
                    Background = isActiveProj ? indigoTint : transparent,
                    BorderBrush = isActiveProj ? volt : subtle,
                    BorderThickness = new Thickness(1)
                };

                Grid hdrGrid = new Grid();
                hdrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                hdrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock projLabel = new TextBlock
                {
                    Text = (isCollapsed ? "▸  " : "▾  ") + projName,
                    FontSize = 13,
                    FontWeight = isActiveProj ? FontWeights.SemiBold : FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = isActiveProj ? volt : primary
                };
                Grid.SetColumn(projLabel, 0);

                TextBlock countTb = new TextBlock
                {
                    Text = projSessions.Count.ToString(),
                    FontFamily = monoFont,
                    FontSize = 11,
                    Foreground = muted,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(countTb, 1);

                hdrGrid.Children.Add(projLabel);
                hdrGrid.Children.Add(countTb);
                projBtn.Content = hdrGrid;

                string capturedProj = projName;
                projBtn.Click += async (s, args) =>
                {
                    if (string.Equals(_settings.ActiveProjectName, capturedProj, StringComparison.OrdinalIgnoreCase))
                    {
                        if (_collapsedSidebarProjects.Contains(capturedProj)) _collapsedSidebarProjects.Remove(capturedProj);
                        else _collapsedSidebarProjects.Add(capturedProj);
                    }
                    else
                    {
                        _collapsedSidebarProjects.Remove(capturedProj);
                        _settings.ActiveProjectName = capturedProj;
                        _terminalCwd = "/workspaces/" + _settings.ActiveWorkspaceId + "/" + capturedProj;
                        TerminalCwdText.Text = _terminalCwd;
                        ApplyActiveWorkspaceHeader();
                        await RefreshProjectFilesCacheAsync();
                        await SettingsService.SaveAsync(_settings);
                    }
                    await RefreshProjectsConversationsSidebarAsync();
                };

                SidebarProjectsTreePanel.Children.Add(projBtn);

                if (isCollapsed) continue;

                // Nested conversations under this project
                Border nestedBox = new Border
                {
                    BorderBrush = subtle,
                    BorderThickness = new Thickness(1, 0, 0, 0),
                    Margin = new Thickness(12, 2, 0, 6),
                    Padding = new Thickness(8, 2, 0, 2)
                };
                StackPanel convList = new StackPanel { Spacing = 3 };

                if (projSessions.Count == 0)
                {
                    convList.Children.Add(new TextBlock
                    {
                        Text = Loc("Aucune conversation", "No conversations"),
                        FontFamily = monoFont,
                        FontSize = 11,
                        Foreground = muted,
                        Margin = new Thickness(6, 4, 0, 4)
                    });
                }
                else
                {
                    for (int c = 0; c < projSessions.Count; c++)
                    {
                        ConversationSession sess = projSessions[c];
                        bool isCurrent = _currentSession != null && string.Equals(sess.Id, _currentSession.Id, StringComparison.Ordinal);

                        Button convBtn = new Button
                        {
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            HorizontalContentAlignment = HorizontalAlignment.Left,
                            Padding = new Thickness(8, 5, 8, 5),
                            CornerRadius = new CornerRadius(4),
                            Background = isCurrent ? GetResourceBrush("RaVoltTintBrush") : transparent,
                            BorderBrush = isCurrent ? GetResourceBrush("RaVoltRimBrush") : transparent,
                            BorderThickness = new Thickness(1)
                        };
                        StackPanel cv = new StackPanel { Spacing = 1 };
                        cv.Children.Add(new TextBlock
                        {
                            Text = string.IsNullOrWhiteSpace(sess.Title) ? Loc("Conversation", "Conversation") : sess.Title,
                            FontSize = 12.5,
                            FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            Foreground = isCurrent ? primary : secondary
                        });
                        int msgCount = sess.Turns != null ? sess.Turns.Count : 0;
                        cv.Children.Add(new TextBlock
                        {
                            Text = string.Format("{0} msg · {1} tok", msgCount, sess.TotalTokens),
                            FontFamily = monoFont,
                            FontSize = 10.5,
                            Foreground = muted
                        });
                        convBtn.Content = cv;

                        ConversationSession capturedSess = sess;
                        string capturedSessProj = projName;
                        convBtn.Click += async (s, args) =>
                        {
                            if (!string.Equals(_settings.ActiveProjectName, capturedSessProj, StringComparison.OrdinalIgnoreCase))
                            {
                                _settings.ActiveProjectName = capturedSessProj;
                                _terminalCwd = "/workspaces/" + _settings.ActiveWorkspaceId + "/" + capturedSessProj;
                                TerminalCwdText.Text = _terminalCwd;
                                ApplyActiveWorkspaceHeader();
                                await RefreshProjectFilesCacheAsync();
                            }
                            LoadSessionIntoStage(capturedSess);
                            await SettingsService.SaveAsync(_settings);
                            await RefreshProjectsConversationsSidebarAsync();
                        };
                        convList.Children.Add(convBtn);
                    }
                }

                nestedBox.Child = convList;
                SidebarProjectsTreePanel.Children.Add(nestedBox);
            }
        }

        private void StartFreshEmptySession()
        {
            _currentSession = ConversationService.CreateNewSession(
                _settings.ActiveProjectName, _settings.SelectedAgentId, _settings.SelectedLocalModel);
            _settings.ActiveConversationId = _currentSession.Id;
            ConversationFeedPanel.Children.Clear();
            SessionTitleText.Text = Loc("Nouvelle conversation", "New conversation");
            SessionTokensText.Text = string.Empty;
            SessionMetaText.Text = string.Empty;
            _lastProposedCode = null;
            AiDiffApplyBar.Visibility = Visibility.Collapsed;
            SetConversationActiveState(false);
        }

        private void LoadSessionIntoStage(ConversationSession session)
        {
            if (session == null) return;
            _currentSession = session;
            _settings.ActiveConversationId = session.Id;
            ConversationFeedPanel.Children.Clear();

            SessionTitleText.Text = string.IsNullOrWhiteSpace(session.Title) ? Loc("Conversation", "Conversation") : session.Title;
            SessionTokensText.Text = session.TotalTokens > 0 ? (session.TotalTokens + " tok") : string.Empty;
            SessionMetaText.Text = session.Turns != null ? (session.Turns.Count + " msg") : string.Empty;

            if (session.Turns != null && session.Turns.Count > 0)
            {
                for (int i = 0; i < session.Turns.Count; i++)
                {
                    ConversationTurn t = session.Turns[i];
                    StackPanel host; TextBlock tb; TextBlock meta;
                    AppendConversationTurn(
                        string.IsNullOrEmpty(t.Role) ? (t.IsUser ? Loc("VOUS", "YOU") : "RA") : t.Role,
                        t.MetaLine ?? t.Timestamp ?? string.Empty,
                        t.Text ?? string.Empty,
                        t.IsUser, !t.IsUser, out host, out tb, out meta);
                }
                SetConversationActiveState(true);
            }
            else
            {
                SetConversationActiveState(false);
            }
        }

        private async void OnNewConversationClick(object sender, RoutedEventArgs e)
        {
            StartFreshEmptySession();
            await RefreshProjectsConversationsSidebarAsync();
            await SettingsService.SaveAsync(_settings);
            HomePromptBox.Focus(FocusState.Programmatic);
        }

        private async void OnDeleteCurrentSessionClick(object sender, RoutedEventArgs e)
        {
            if (_currentSession == null) return;
            await ConversationService.DeleteSessionAsync(_currentSession.Id);
            _sessions = await ConversationService.LoadSessionsAsync();
            StartFreshEmptySession();
            await RefreshProjectsConversationsSidebarAsync();
        }

        private void SetConversationActiveState(bool hasMessages)
        {
            ChatEmptyHero.Visibility = hasMessages ? Visibility.Collapsed : Visibility.Visible;
            ActiveChatHeader.Visibility = hasMessages ? Visibility.Visible : Visibility.Collapsed;
            ConversationScroll.Visibility = hasMessages ? Visibility.Visible : Visibility.Collapsed;

            // Gestalt Proximity + Fitts's Law: in empty state, group Hero + Composer tightly in the vertical center;
            // once a conversation is active, dock the Composer cleanly to the bottom.
            if (ChatFeedRow != null && ChatComposerRow != null && ChatComposerHost != null)
            {
                if (hasMessages)
                {
                    ChatFeedRow.Height = new GridLength(1, GridUnitType.Star);
                    ChatComposerRow.Height = GridLength.Auto;
                    ChatComposerHost.VerticalAlignment = VerticalAlignment.Bottom;
                }
                else
                {
                    ChatFeedRow.Height = new GridLength(1, GridUnitType.Star);
                    ChatComposerRow.Height = new GridLength(1.15, GridUnitType.Star);
                    ChatComposerHost.VerticalAlignment = VerticalAlignment.Top;
                }
            }
        }

        // ---- Unified Model Picker (Local RA-X First, Cloud API Below) ----

        private void RefreshUnifiedModelPicker()
        {
            List<UnifiedModelItem> items = new List<UnifiedModelItem>();

            // 1. Local RA-X models FIRST
            for (int i = 0; i < _localRaxModels.Count; i++)
            {
                AiModelDescriptor m = _localRaxModels[i];
                string badge = m.IsLoaded ? "● " : "○ ";
                items.Add(new UnifiedModelItem
                {
                    ProviderId = AiProviderIds.LocalRax,
                    ModelId = m.ModelId,
                    DisplayLabel = badge + "Local · " + m.DisplayName,
                    IsLocal = true
                });
            }

            // 2. Cloud Gemini models below (when configured/discovered)
            if (_discoveredModels != null && _discoveredModels.Count > 0)
            {
                for (int i = 0; i < Math.Min(_discoveredModels.Count, 8); i++)
                {
                    GeminiModelInfo gm = _discoveredModels[i];
                    items.Add(new UnifiedModelItem
                    {
                        ProviderId = AiProviderIds.CloudGemini,
                        ModelId = gm.Name,
                        DisplayLabel = "Cloud · " + (gm.DisplayName ?? gm.Name.Replace("models/", string.Empty)),
                        IsLocal = false
                    });
                }
            }
            else if (SecretsService.HasSecret(SecretsService.ResourceGemini))
            {
                string fallback = string.IsNullOrEmpty(_settings.SelectedGeminiModel) ? "models/gemini-2.5-flash" : _settings.SelectedGeminiModel;
                items.Add(new UnifiedModelItem
                {
                    ProviderId = AiProviderIds.CloudGemini,
                    ModelId = fallback,
                    DisplayLabel = "Cloud · " + fallback.Replace("models/", string.Empty),
                    IsLocal = false
                });
            }

            if (items.Count == 0)
            {
                items.Add(new UnifiedModelItem
                {
                    ProviderId = AiProviderIds.LocalRax,
                    ModelId = string.Empty,
                    DisplayLabel = Loc("Aucun modèle — ouvrir Local AI", "No model — open Local AI"),
                    IsLocal = true
                });
            }

            _unifiedModels = items;
            _suppressUnifiedModelChanged = true;
            try
            {
                UnifiedModelCombo.ItemsSource = _unifiedModels;
                UnifiedModelItem selected = null;
                if (string.Equals(_settings.ActiveAiProvider, AiProviderIds.LocalRax, StringComparison.OrdinalIgnoreCase))
                {
                    selected = _unifiedModels.FirstOrDefault(x => x.IsLocal && string.Equals(x.ModelId, _settings.SelectedLocalModel, StringComparison.OrdinalIgnoreCase))
                        ?? _unifiedModels.FirstOrDefault(x => x.IsLocal && !string.IsNullOrEmpty(x.ModelId));
                }
                else
                {
                    selected = _unifiedModels.FirstOrDefault(x => !x.IsLocal && string.Equals(x.ModelId, _settings.SelectedGeminiModel, StringComparison.OrdinalIgnoreCase))
                        ?? _unifiedModels.FirstOrDefault(x => !x.IsLocal);
                }
                UnifiedModelCombo.SelectedItem = selected ?? _unifiedModels[0];
            }
            finally { _suppressUnifiedModelChanged = false; }

            UpdateActiveBackendPill();
        }

        private void UpdateActiveBackendPill()
        {
            bool isLocal = string.Equals(_settings.ActiveAiProvider, AiProviderIds.LocalRax, StringComparison.OrdinalIgnoreCase);
            if (isLocal)
            {
                RaxEngineStatus st = RaxEngineBridge.GetEngineStatus();
                if (st.Ok && st.Loaded)
                {
                    if (st.GpuEnabled)
                    {
                        ActiveBackendText.Text = st.GpuCurrentUsageMb > 0
                            ? string.Format("GPU · {0} Mo", st.GpuCurrentUsageMb)
                            : "LOCAL · GPU";
                    }
                    else
                    {
                        ActiveBackendText.Text = Loc("CPU · chargé", "CPU · loaded");
                    }
                    ActiveBackendText.Foreground = GetResourceBrush("RaVoltBrush");
                }
                else
                {
                    ActiveBackendText.Text = Loc("Non chargé (auto)", "Not loaded (auto)");
                    ActiveBackendText.Foreground = GetResourceBrush("RaTextSecondaryBrush");
                }
            }
            else
            {
                ActiveBackendText.Text = "Cloud · Gemini";
                ActiveBackendText.Foreground = GetResourceBrush("RaInfoBrush");
            }
        }

        private async void OnUnifiedModelSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressUnifiedModelChanged) return;
            UnifiedModelItem picked = UnifiedModelCombo.SelectedItem as UnifiedModelItem;
            if (picked == null) return;

            if (picked.IsLocal)
            {
                if (string.IsNullOrEmpty(picked.ModelId))
                {
                    SelectPillar("local_ai", true);
                    return;
                }
                _settings.ActiveAiProvider = AiProviderIds.LocalRax;
                _settings.SelectedLocalModel = picked.ModelId;
                await SettingsService.SaveAsync(_settings);
                UpdateActiveBackendPill();

                // Auto-load local model immediately on pick so the user can chat effortlessly
                RaxEngineStatus st = RaxEngineBridge.GetEngineStatus();
                string targetPath = RaxLocalProvider.ResolveModelFullPath(picked.ModelId);
                if (!st.Loaded || !string.Equals(st.ModelPath, targetPath, StringComparison.OrdinalIgnoreCase))
                {
                    await LoadLocalModelInternalAsync(picked.ModelId, true);
                }
            }
            else
            {
                _settings.ActiveAiProvider = AiProviderIds.CloudGemini;
                _settings.SelectedGeminiModel = picked.ModelId;
                await SettingsService.SaveAsync(_settings);
                UpdateActiveBackendPill();
            }
        }

        // ---- Composer Popover & Prompt Submission ----

        private void OnToggleComposerPlusClick(object sender, RoutedEventArgs e)
        {
            _composerPlusOpen = !_composerPlusOpen;
            ComposerPlusDrawer.Visibility = _composerPlusOpen ? Visibility.Visible : Visibility.Collapsed;
            ComposerPlusBtn.Content = _composerPlusOpen ? "×" : "+";
            if (_composerPlusOpen) CompositionEffects.AnimateEntrance(ComposerPlusDrawer, _settings.ReducedMotion, 8f, 140);
        }

        private void OnToggleAttachContextClick(object sender, RoutedEventArgs e)
        {
            _attachContextEnabled = !_attachContextEnabled;
            DrawerAttachContextBtn.Content = _attachContextEnabled
                ? Loc("Joindre fichier actif : ON", "Attach active file: ON")
                : Loc("Joindre fichier actif : OFF", "Attach active file: OFF");
        }

        private async void OnStarterPromptClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            string prompt = btn != null ? (btn.Tag as string) : null;
            if (!string.IsNullOrWhiteSpace(prompt))
            {
                HomePromptBox.Text = prompt;
                await SendChatPromptAsync();
            }
        }

        private async void OnHomePromptKeyDown(object sender, KeyRoutedEventArgs e)
        {
            bool shift = (Window.Current.CoreWindow.GetKeyState(VirtualKey.Shift) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
            if (e.Key == VirtualKey.Enter && !shift)
            {
                e.Handled = true;
                await SendChatPromptAsync();
            }
        }

        private async void OnSendGeminiPromptClick(object sender, RoutedEventArgs e)
        {
            await SendChatPromptAsync();
        }

        private async void OnRetryLastPromptClick(object sender, RoutedEventArgs e)
        {
            if (_currentSession == null || _currentSession.Turns == null || _currentSession.Turns.Count == 0) return;
            ConversationTurn lastUser = _currentSession.Turns.LastOrDefault(t => t.IsUser && !string.IsNullOrWhiteSpace(t.Text));
            if (lastUser == null) return;
            HomePromptBox.Text = lastUser.Text;
            await SendChatPromptAsync();
        }

        private void OnCancelGeminiClick(object sender, RoutedEventArgs e)
        {
            CancelAndDisposeCts(ref _geminiCts);
        }

        private async Task SendChatPromptAsync()
        {
            string prompt = (HomePromptBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(prompt)) return;

            if (_composerPlusOpen)
            {
                _composerPlusOpen = false;
                ComposerPlusDrawer.Visibility = Visibility.Collapsed;
                ComposerPlusBtn.Content = "+";
            }

            bool isLocal = string.Equals(_settings.ActiveAiProvider, AiProviderIds.LocalRax, StringComparison.OrdinalIgnoreCase);
            string activeModel = isLocal ? (_settings.SelectedLocalModel ?? string.Empty) : (_settings.SelectedGeminiModel ?? string.Empty);

            if (isLocal && string.IsNullOrEmpty(activeModel))
            {
                SelectPillar("local_ai", true);
                return;
            }

            if (_currentSession == null) StartFreshEmptySession();
            string stamp = DateTime.Now.ToString("HH:mm");

            if (_currentSession.Turns.Count == 0)
            {
                string title = prompt.Replace("\r", " ").Replace("\n", " ").Trim();
                _currentSession.Title = title.Length > 42 ? title.Substring(0, 41) + "…" : title;
                SessionTitleText.Text = _currentSession.Title;
            }

            List<AiMessageTurn> historyTurns = new List<AiMessageTurn>();
            for (int i = 0; i < _currentSession.Turns.Count; i++)
            {
                ConversationTurn prev = _currentSession.Turns[i];
                if (prev == null || string.IsNullOrWhiteSpace(prev.Text)) continue;
                historyTurns.Add(new AiMessageTurn { Role = prev.IsUser ? "user" : "model", Text = prev.Text });
            }

            _currentSession.Turns.Add(new ConversationTurn
            {
                Role = Loc("VOUS", "YOU"),
                IsUser = true,
                Text = prompt,
                Timestamp = stamp,
                MetaLine = stamp
            });
            await ConversationService.SaveSessionAsync(_currentSession);
            _sessions = await ConversationService.LoadSessionsAsync();
            await RefreshProjectsConversationsSidebarAsync();

            StackPanel uHost; TextBlock uBody; TextBlock uMeta;
            AppendConversationTurn(Loc("VOUS", "YOU"), stamp, prompt, true, false, out uHost, out uBody, out uMeta);
            SetConversationActiveState(true);
            HomePromptBox.Text = string.Empty;

            List<AiFileAttachment> files = new List<AiFileAttachment>();
            if (_attachContextEnabled && !string.IsNullOrEmpty(_activeCodeViewerPath) && !string.IsNullOrEmpty(_activeCodeViewerContent))
            {
                files.Add(new AiFileAttachment
                {
                    RelativePath = _activeCodeViewerPath,
                    Content = _activeCodeViewerContent,
                    ByteSize = Encoding.UTF8.GetByteCount(_activeCodeViewerContent)
                });
            }

            string quickSys = (ComposerSystemPromptQuickBox.Text ?? string.Empty).Trim();
            string sysPrompt = !string.IsNullOrEmpty(quickSys) ? quickSys : (_settings.GeminiSystemInstruction ?? string.Empty);

            AiGenerationRequest req = new AiGenerationRequest
            {
                ProviderId = isLocal ? AiProviderIds.LocalRax : AiProviderIds.CloudGemini,
                Model = activeModel,
                Prompt = prompt,
                SystemInstruction = sysPrompt,
                Temperature = _settings.GeminiTemperature,
                MaxOutputTokens = _settings.GeminiMaxOutputTokens,
                StreamingEnabled = _settings.GeminiStreamingEnabled,
                HistoryTurns = historyTurns,
                AttachedFiles = files
            };

            string modelLabel = isLocal
                ? activeModel.Replace("local:", string.Empty)
                : activeModel.Replace("models/", string.Empty);

            AppendConversationTurn("RA · " + modelLabel, Loc("Génération…", "Generating…"), string.Empty, false, false,
                out _activeStreamContainer, out _activeStreamTextBlock, out _activeStreamMetaBlock);
            ScrollConversationToEnd();

            CancelAndDisposeCts(ref _geminiCts);
            CancellationTokenSource reqCts = new CancellationTokenSource();
            _geminiCts = reqCts;
            HomeSendBtn.IsEnabled = false;
            HomeCancelBtn.Visibility = Visibility.Visible;
            BeginBusy(isLocal ? "RA-X…" : "Gemini…");
            SetAgentPulseState(true, false, false, isLocal, isLocal ? "RA-X GPU" : "Cloud");

            StringBuilder streamed = new StringBuilder();
            try
            {
                AiGenerationResult res = await AiRouterService.ExecuteAsync(
                    req,
                    delta =>
                    {
                        streamed.Append(delta);
                        if (_isUnloaded || Dispatcher == null) return;
                        var _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                        {
                            if (_activeStreamTextBlock != null) _activeStreamTextBlock.Text = streamed.ToString();
                            ScrollConversationToEnd();
                        });
                    },
                    reqCts.Token);

                string finalText = !string.IsNullOrEmpty(res.ResponseText) ? res.ResponseText : streamed.ToString();
                if (res.Ok)
                {
                    string metaLine = res.TokensPerSecond > 0.1
                        ? string.Format("{0} · {1} tok · {2:0.1} tok/s", stamp, res.CandidatesTokenCount, res.TokensPerSecond)
                        : string.Format("{0} · {1} tok · {2} ms", stamp, res.TotalTokenCount, res.ElapsedMs);
                    if (_activeStreamMetaBlock != null) _activeStreamMetaBlock.Text = metaLine;
                    RenderRichMarkdownInto(_activeStreamContainer, finalText);

                    _currentSession.TotalTokens += res.TotalTokenCount;
                    _currentSession.Turns.Add(new ConversationTurn
                    {
                        Role = "RA · " + modelLabel,
                        IsUser = false,
                        Text = finalText,
                        Timestamp = stamp,
                        MetaLine = metaLine
                    });
                    SessionTokensText.Text = _currentSession.TotalTokens + " tok";
                    SessionMetaText.Text = _currentSession.Turns.Count + " msg";

                    string proposed = DiffCodeExtractor.ExtractFirstCodeBlock(finalText);
                    if (!string.IsNullOrEmpty(proposed))
                    {
                        _lastProposedCode = proposed;
                        ShowCodeInReadOnlyViewer(!string.IsNullOrEmpty(_activeCodeViewerPath) ? _activeCodeViewerPath : "proposal.txt", _lastProposedCode, true);
                    }
                    UpdateActiveBackendPill();
                }
                else
                {
                    string errText = res.Cancelled
                        ? (string.IsNullOrEmpty(finalText) ? Loc("[Annulé]", "[Cancelled]") : finalText + "\n\n[" + Loc("Annulé", "Cancelled") + "]")
                        : Loc("Erreur : ", "Error: ") + (res.ErrorMessage ?? "Unknown");
                    if (_activeStreamTextBlock != null) _activeStreamTextBlock.Text = errText;
                    if (_activeStreamMetaBlock != null) _activeStreamMetaBlock.Text = res.Cancelled ? Loc("Annulé", "Cancelled") : Loc("Échec", "Failed");
                    _currentSession.Turns.Add(new ConversationTurn
                    {
                        Role = "RA · " + modelLabel,
                        IsUser = false,
                        Text = errText,
                        Timestamp = stamp,
                        MetaLine = res.Cancelled ? Loc("Annulé", "Cancelled") : Loc("Échec", "Failed")
                    });
                }

                await ConversationService.SaveSessionAsync(_currentSession);
                _sessions = await ConversationService.LoadSessionsAsync();
                await RefreshProjectsConversationsSidebarAsync();
                ScrollConversationToEnd();
            }
            finally
            {
                HomeSendBtn.IsEnabled = true;
                HomeCancelBtn.Visibility = Visibility.Collapsed;
                if (ReferenceEquals(_geminiCts, reqCts)) _geminiCts = null;
                reqCts.Dispose();
                SetAgentPulseState(false, false, false, false, string.Empty);
                EndBusy();
            }
        }

        // ---- Claude Code / Antigravity-Inspired Message Rendering ----

        private void AppendConversationTurn(
            string role, string meta, string text, bool isUser, bool renderRich,
            out StackPanel bodyHost, out TextBlock plainBody, out TextBlock metaBlock)
        {
            Border card = new Border
            {
                Background = isUser ? GetResourceBrush("RaSmokedIndigoAcrylicBrush") : GetResourceBrush("RaPanelAcrylicBrush"),
                BorderBrush = isUser ? GetResourceBrush("RaBorderStrongBrush") : GetResourceBrush("RaSpecularRimBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(18, 14, 18, 14),
                HorizontalAlignment = isUser ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
                MaxWidth = isUser ? 680 : 860
            };

            StackPanel outer = new StackPanel { Spacing = 8 };
            Grid header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock roleTb = new TextBlock
            {
                Text = role,
                FontFamily = (FontFamily)Application.Current.Resources["RaMonoFont"],
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = isUser ? GetResourceBrush("RaTextSecondaryBrush") : GetResourceBrush("RaVoltBrush")
            };
            Grid.SetColumn(roleTb, 0);

            metaBlock = new TextBlock
            {
                Text = meta ?? string.Empty,
                FontFamily = (FontFamily)Application.Current.Resources["RaMonoFont"],
                FontSize = 11,
                Foreground = GetResourceBrush("RaTextMutedBrush")
            };
            Grid.SetColumn(metaBlock, 1);

            header.Children.Add(roleTb);
            header.Children.Add(metaBlock);
            outer.Children.Add(header);

            bodyHost = new StackPanel { Spacing = 10 };
            plainBody = new TextBlock
            {
                Text = text ?? string.Empty,
                FontSize = 15,
                LineHeight = 23,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Foreground = GetResourceBrush("RaTextPrimaryBrush")
            };
            bodyHost.Children.Add(plainBody);
            outer.Children.Add(bodyHost);

            if (renderRich && !string.IsNullOrEmpty(text))
            {
                RenderRichMarkdownInto(bodyHost, text);
            }

            card.Child = outer;
            ConversationFeedPanel.Children.Add(card);
            CompositionEffects.AnimateEntrance(card, _settings.ReducedMotion, 6f, 150);
        }

        private void RenderRichMarkdownInto(StackPanel host, string markdown)
        {
            if (host == null) return;
            host.Children.Clear();

            string normalized = (markdown ?? string.Empty).Replace("\r\n", "\n");
            string[] parts = normalized.Split(new[] { "```" }, StringSplitOptions.None);
            for (int i = 0; i < parts.Length; i++)
            {
                string segment = parts[i];
                if (i % 2 == 0)
                {
                    string trimmed = segment.Trim();
                    if (string.IsNullOrEmpty(trimmed)) continue;
                    host.Children.Add(new TextBlock
                    {
                        Text = trimmed,
                        FontSize = 15,
                        LineHeight = 23,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                        Foreground = GetResourceBrush("RaTextPrimaryBrush")
                    });
                }
                else
                {
                    int nl = segment.IndexOf('\n');
                    string lang = nl >= 0 ? segment.Substring(0, nl).Trim() : "code";
                    string code = nl >= 0 ? segment.Substring(nl + 1).TrimEnd() : segment;
                    host.Children.Add(BuildReadOnlyCodeCard(string.IsNullOrEmpty(lang) ? "code" : lang, code));
                }
            }
        }

        private Border BuildReadOnlyCodeCard(string lang, string code)
        {
            Border card = new Border
            {
                Background = GetResourceBrush("RaVoidBrush"),
                BorderBrush = GetResourceBrush("RaBorderSubtleBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 12)
            };

            StackPanel sp = new StackPanel { Spacing = 8 };
            Grid hdr = new Grid();
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock langTb = new TextBlock
            {
                Text = lang.ToUpperInvariant(),
                FontFamily = (FontFamily)Application.Current.Resources["RaMonoFont"],
                FontSize = 10.5,
                Foreground = GetResourceBrush("RaVoltBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(langTb, 0);

            StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            Button copyBtn = new Button { Content = Loc("Copier", "Copy"), Style = (Style)Application.Current.Resources["RaSubtleChipButtonStyle"], Padding = new Thickness(9, 4, 9, 4), FontSize = 11 };
            copyBtn.Click += (s, args) =>
            {
                DataPackage dp = new DataPackage();
                dp.SetText(code);
                Clipboard.SetContent(dp);
                SetHorizonState("ok", Loc("Code copié.", "Code copied."));
            };
            Button inspectBtn = new Button { Content = Loc("Voir code", "Inspect"), Style = (Style)Application.Current.Resources["RaSubtleChipButtonStyle"], Padding = new Thickness(9, 4, 9, 4), FontSize = 11 };
            inspectBtn.Click += (s, args) =>
            {
                _lastProposedCode = code;
                ShowCodeInReadOnlyViewer("snippet." + lang, code, true);
                _rightDockOpen = true;
                _rightDockTab = "code";
                ApplyChatChromeLayout();
            };
            actions.Children.Add(copyBtn);
            actions.Children.Add(inspectBtn);
            Grid.SetColumn(actions, 1);

            hdr.Children.Add(langTb);
            hdr.Children.Add(actions);
            sp.Children.Add(hdr);

            sp.Children.Add(new TextBlock
            {
                Text = code,
                FontFamily = (FontFamily)Application.Current.Resources["RaMonoFont"],
                FontSize = 13,
                LineHeight = 19,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Foreground = GetResourceBrush("RaTextPrimaryBrush")
            });

            card.Child = sp;
            return card;
        }

        private void ScrollConversationToEnd()
        {
            if (ConversationScroll != null)
            {
                ConversationScroll.UpdateLayout();
                ConversationScroll.ChangeView(null, ConversationScroll.ScrollableHeight, null);
            }
        }
    }
}

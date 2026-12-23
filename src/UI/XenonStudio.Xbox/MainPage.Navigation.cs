using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using XenonStudio.Xbox.Models;
using XenonStudio.Xbox.Services;

namespace XenonStudio.Xbox
{
    public sealed partial class MainPage : Page
    {
        // ---- Flat 3-Pillar Navigation (Chat · Terminal · Local AI + Settings) ----

        private void OnSelectPillarClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            string pillar = btn != null ? (btn.Tag as string ?? "chat") : "chat";
            SelectPillar(pillar, true);
        }

        private void SelectPillar(string pillar, bool moveFocus)
        {
            if (pillar != "chat" && pillar != "terminal" && pillar != "local_ai" && pillar != "settings")
            {
                pillar = "chat";
            }
            _activePillar = pillar;
            _settings.ActiveSection = pillar;

            ChatPillarView.Visibility = pillar == "chat" ? Visibility.Visible : Visibility.Collapsed;
            TerminalPillarView.Visibility = pillar == "terminal" ? Visibility.Visible : Visibility.Collapsed;
            LocalAiPillarView.Visibility = pillar == "local_ai" ? Visibility.Visible : Visibility.Collapsed;
            SettingsPillarView.Visibility = pillar == "settings" ? Visibility.Visible : Visibility.Collapsed;

            Brush volt = GetResourceBrush("RaVoltBrush");
            Brush voltInk = GetResourceBrush("RaVoltInkBrush");
            Brush secondary = GetResourceBrush("RaTextSecondaryBrush");
            Brush subtle = GetResourceBrush("RaBorderSubtleBrush");
            Brush transparent = new SolidColorBrush(Colors.Transparent);

            PillarChatBtn.Background = pillar == "chat" ? volt : transparent;
            PillarChatBtn.Foreground = pillar == "chat" ? voltInk : secondary;

            PillarTerminalBtn.Background = pillar == "terminal" ? volt : transparent;
            PillarTerminalBtn.Foreground = pillar == "terminal" ? voltInk : secondary;

            PillarLocalAiBtn.Background = pillar == "local_ai" ? volt : transparent;
            PillarLocalAiBtn.Foreground = pillar == "local_ai" ? voltInk : secondary;

            PillarSettingsBtn.BorderBrush = pillar == "settings" ? volt : subtle;
            PillarSettingsBtn.Foreground = pillar == "settings" ? volt : secondary;

            FrameworkElement activeView = pillar == "chat" ? (FrameworkElement)ChatPillarView
                : (pillar == "terminal" ? (FrameworkElement)TerminalPillarView
                : (pillar == "local_ai" ? (FrameworkElement)LocalAiPillarView : SettingsPillarView));
            CompositionEffects.AnimateEntrance(activeView, _settings.ReducedMotion, 8f, 160);

            if (pillar == "local_ai")
            {
                _ = RefreshLocalModelsAsync(false);
            }
            else if (pillar == "chat")
            {
                ApplyChatChromeLayout();
            }

            if (moveFocus)
            {
                if (pillar == "chat") HomePromptBox.Focus(FocusState.Programmatic);
                else if (pillar == "terminal") TerminalInputBox.Focus(FocusState.Programmatic);
                else if (pillar == "local_ai") LocalLoadAndChatBtn.Focus(FocusState.Programmatic);
                else LangFrBtn.Focus(FocusState.Programmatic);
            }
        }

        private void ApplyChatChromeLayout()
        {
            SessionsSidebar.Visibility = _sessionsSidebarOpen ? Visibility.Visible : Visibility.Collapsed;
            SessionsCol.Width = _sessionsSidebarOpen ? new GridLength(264) : new GridLength(0);

            RightDockPane.Visibility = _rightDockOpen ? Visibility.Visible : Visibility.Collapsed;
            RightDockCol.Width = _rightDockOpen ? new GridLength(430) : new GridLength(0);

            Brush volt = GetResourceBrush("RaVoltBrush");
            Brush subtle = GetResourceBrush("RaBorderSubtleBrush");
            Brush secondary = GetResourceBrush("RaTextSecondaryBrush");

            SplitTerminalBtn.BorderBrush = (_rightDockOpen && _rightDockTab == "terminal") ? volt : subtle;
            SplitTerminalBtn.Foreground = (_rightDockOpen && _rightDockTab == "terminal") ? volt : secondary;

            DockTerminalView.Visibility = _rightDockTab == "terminal" ? Visibility.Visible : Visibility.Collapsed;
            DockCodeViewer.Visibility = _rightDockTab == "code" ? Visibility.Visible : Visibility.Collapsed;

            DockTabTerminalBtn.BorderBrush = _rightDockTab == "terminal" ? volt : subtle;
            DockTabTerminalBtn.Foreground = _rightDockTab == "terminal" ? volt : secondary;
            DockTabCodeBtn.BorderBrush = _rightDockTab == "code" ? volt : subtle;
            DockTabCodeBtn.Foreground = _rightDockTab == "code" ? volt : secondary;
        }

        private async void OnToggleSplitTerminalClick(object sender, RoutedEventArgs e)
        {
            if (_activePillar != "chat")
            {
                SelectPillar("chat", false);
                _rightDockOpen = true;
                _rightDockTab = "terminal";
            }
            else if (_rightDockOpen && _rightDockTab == "terminal")
            {
                _rightDockOpen = false;
            }
            else
            {
                _rightDockOpen = true;
                _rightDockTab = "terminal";
            }
            _settings.SplitTerminalOpen = _rightDockOpen;
            ApplyChatChromeLayout();
            if (_rightDockOpen)
            {
                CompositionEffects.AnimateEntrance(RightDockPane, _settings.ReducedMotion, 8f, 150);
                SplitTerminalInputBox.Focus(FocusState.Programmatic);
            }
            await SettingsService.SaveAsync(_settings);
        }

        private void OnToggleSessionsClick(object sender, RoutedEventArgs e)
        {
            if (_activePillar != "chat")
            {
                SelectPillar("chat", false);
                _sessionsSidebarOpen = true;
            }
            else
            {
                _sessionsSidebarOpen = !_sessionsSidebarOpen;
            }
            ApplyChatChromeLayout();
            if (_sessionsSidebarOpen)
            {
                CompositionEffects.AnimateEntrance(SessionsSidebar, _settings.ReducedMotion, 8f, 150);
                SidebarNewSessionBtn.Focus(FocusState.Programmatic);
            }
        }

        private void OnSelectDockTabClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            string tab = btn != null ? (btn.Tag as string ?? "terminal") : "terminal";
            _rightDockTab = tab == "code" ? "code" : "terminal";
            _rightDockOpen = true;
            ApplyChatChromeLayout();
        }

        private async void OnCloseRightDockClick(object sender, RoutedEventArgs e)
        {
            _rightDockOpen = false;
            _settings.SplitTerminalOpen = false;
            ApplyChatChromeLayout();
            await SettingsService.SaveAsync(_settings);
        }

        private void OnOpenCodeViewerClick(object sender, RoutedEventArgs e)
        {
            if (_activePillar != "chat") SelectPillar("chat", false);
            _rightDockOpen = true;
            _rightDockTab = "code";
            ApplyChatChromeLayout();
            CompositionEffects.AnimateEntrance(RightDockPane, _settings.ReducedMotion, 8f, 150);
        }

        // ---- Command Palette ([Y]), Radial Menu ([Menu]) & Project Picker ----

        private void OnCloseOverlaysClick(object sender, RoutedEventArgs e)
        {
            CloseOverlays();
        }

        private void OpenOverlay(Grid overlay, Control firstFocus, UIElement animatedCard)
        {
            _overlayReturnFocus = FocusManager.GetFocusedElement() as Control;
            PaletteOverlay.Visibility = Visibility.Collapsed;
            RadialOverlay.Visibility = Visibility.Collapsed;
            ProjectPickerOverlay.Visibility = Visibility.Collapsed;
            overlay.Visibility = Visibility.Visible;
            if (animatedCard != null) CompositionEffects.AnimateEntrance(animatedCard, _settings.ReducedMotion, 12f, 150);
            if (firstFocus != null) firstFocus.Focus(FocusState.Programmatic);
        }

        private void CloseOverlays()
        {
            bool wasOpen = PaletteOverlay.Visibility == Visibility.Visible ||
                           RadialOverlay.Visibility == Visibility.Visible ||
                           ProjectPickerOverlay.Visibility == Visibility.Visible;
            PaletteOverlay.Visibility = Visibility.Collapsed;
            RadialOverlay.Visibility = Visibility.Collapsed;
            ProjectPickerOverlay.Visibility = Visibility.Collapsed;
            if (wasOpen && _overlayReturnFocus != null)
            {
                _overlayReturnFocus.Focus(FocusState.Programmatic);
                _overlayReturnFocus = null;
            }
        }

        private async Task OpenPaletteAsync()
        {
            await RebuildPaletteIndexAsync();
            PaletteSearchBox.Text = string.Empty;
            PaletteResultsList.ItemsSource = _paletteIndex;
            OpenOverlay(PaletteOverlay, PaletteSearchBox, PaletteCard);
        }

        private async Task RebuildPaletteIndexAsync()
        {
            List<PaletteCommandItem> items = new List<PaletteCommandItem>
            {
                new PaletteCommandItem { Id = "p-chat", Category = "Pilier", Title = "Chat", Tag = "pillar:chat" },
                new PaletteCommandItem { Id = "p-term", Category = "Pilier", Title = "Terminal", Tag = "pillar:terminal" },
                new PaletteCommandItem { Id = "p-local", Category = "Pilier", Title = "Local AI (RA-X & HuggingFace)", Tag = "pillar:local_ai" },
                new PaletteCommandItem { Id = "p-set", Category = "Système", Title = Loc("Paramètres & Diagnostics", "Settings & Diagnostics"), Tag = "pillar:settings" },
                new PaletteCommandItem { Id = "a-new", Category = "Chat", Title = Loc("Nouvelle conversation", "New conversation"), Tag = "action:newchat" },
                new PaletteCommandItem { Id = "a-split", Category = "Chat", Title = Loc("Afficher / Masquer Split Terminal", "Toggle Split Terminal"), Tag = "action:split" },
                new PaletteCommandItem { Id = "a-code", Category = "Code", Title = Loc("Ouvrir Code Viewer (lecture seule)", "Open Code Viewer (read-only)"), Tag = "action:codeviewer" },
                new PaletteCommandItem { Id = "a-revoke", Category = "Sécurité", Title = Loc("Révoquer l'autonomie IA", "Revoke AI Autonomy"), Tag = "action:revoke" },
                new PaletteCommandItem { Id = "a-diag", Category = "RA-X", Title = Loc("Sonder GPU D3D12 (rax_probe)", "Run D3D12 GPU Probe"), Tag = "action:probe" }
            };

            List<WorkspaceFileEntry> files = await WorkspaceService.ListProjectFilesAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
            for (int i = 0; i < files.Count; i++)
            {
                if (files[i].IsDirectory) continue;
                items.Add(new PaletteCommandItem
                {
                    Id = "file-" + i,
                    Category = Loc("Code", "Code"),
                    Title = files[i].RelativePath,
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
                .Where(item => item.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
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

        private async void OnPaletteActionClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            await ExecutePaletteTagAsync(btn != null ? btn.Tag as string : "close");
        }

        private async Task ExecutePaletteTagAsync(string tag)
        {
            CloseOverlays();
            if (string.IsNullOrEmpty(tag) || tag == "close") return;

            if (tag.StartsWith("pillar:", StringComparison.Ordinal))
            {
                SelectPillar(tag.Substring(7), true);
            }
            else if (tag.StartsWith("file:", StringComparison.Ordinal))
            {
                await OpenFileInCodeViewerAsync(tag.Substring(5));
            }
            else if (tag == "action:newchat")
            {
                SelectPillar("chat", false);
                OnNewConversationClick(null, null);
            }
            else if (tag == "action:split")
            {
                OnToggleSplitTerminalClick(null, null);
            }
            else if (tag == "action:codeviewer")
            {
                OnOpenCodeViewerClick(null, null);
            }
            else if (tag == "action:revoke")
            {
                await RevokeAutonomyAsync();
            }
            else if (tag == "action:probe")
            {
                SelectPillar("settings", false);
                OnRunRaxProbeClick(null, null);
            }
        }

        // ---- Global Xbox Controller & Keyboard Bindings ----

        private async void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
        {
            bool ctrl = (Window.Current.CoreWindow.GetKeyState(VirtualKey.Control) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
            bool alt = (Window.Current.CoreWindow.GetKeyState(VirtualKey.Menu) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

            if (e.Key == VirtualKey.GamepadB || e.Key == VirtualKey.Escape)
            {
                if (PaletteOverlay.Visibility == Visibility.Visible ||
                    RadialOverlay.Visibility == Visibility.Visible ||
                    ProjectPickerOverlay.Visibility == Visibility.Visible)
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
                if (_activePillar == "settings")
                {
                    SelectPillar("chat", true);
                    e.Handled = true;
                    return;
                }
            }

            bool inTextInput = FocusManager.GetFocusedElement() is TextBox ||
                               FocusManager.GetFocusedElement() is PasswordBox;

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
            if ((ctrl && e.Key == VirtualKey.B) || (e.Key == VirtualKey.GamepadView && !inTextInput))
            {
                OnToggleSessionsClick(null, null);
                e.Handled = true;
                return;
            }
            if (e.Key == VirtualKey.GamepadLeftShoulder || e.Key == VirtualKey.GamepadRightShoulder)
            {
                int idx = Array.IndexOf(PillarOrder, _activePillar);
                if (idx < 0) idx = 0;
                int next = e.Key == VirtualKey.GamepadRightShoulder
                    ? (idx + 1) % PillarOrder.Length
                    : (idx - 1 + PillarOrder.Length) % PillarOrder.Length;
                SelectPillar(PillarOrder[next], true);
                e.Handled = true;
            }
        }
    }
}

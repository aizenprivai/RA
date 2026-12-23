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

    }

}


using System;
using System.Threading.Tasks;
using Windows.ApplicationModel.Resources;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using XenonStudio.Xbox.Interop;
using XenonStudio.Xbox.Services;

namespace XenonStudio.Xbox
{
    public sealed partial class MainPage : Page
    {
        private readonly ResourceLoader _resources;
        private int _activeTabIndex;
        private bool _contextPanelVisible = true;

        public MainPage()
        {
            this.InitializeComponent();
            _resources = ResourceLoader.GetForCurrentView();
            UpdateTabHighlight();
        }

        private async void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            AgentPulseStoryboard.Begin();
            TerminalOutputBox.Text = "[internal] XENON Studio Phase 1 shell ready. Type 'help' to inspect commands.\n";
            await RefreshDiagnosticsAsync();
        }

        private async void OnRunChecksClicked(object sender, RoutedEventArgs e)
        {
            await RefreshDiagnosticsAsync();
        }

        private async Task RefreshDiagnosticsAsync()
        {
            DiagnosticsSnapshot snap = await LocalDiagnosticsService.CollectAsync();
            DeviceFamilyText.Text = snap.DeviceFamily;
            DeviceDetailText.Text = string.Equals(snap.DeviceFamily, "Windows.Xbox", StringComparison.OrdinalIgnoreCase)
                ? "Xbox Series S/X native UWP"
                : "Windows UWP desktop host";

            StorageStatusText.Text = snap.LocalStorageOk ? GetRes("StatusOk", "OK") : GetRes("StatusWarn", "Warn");
            StorageStatusText.Foreground = GetStatusBrush(snap.LocalStorageOk);
            StorageDetailText.Text = snap.LocalStorageDetail;

            VaultStatusText.Text = snap.PasswordVaultOk ? GetRes("StatusOk", "OK") : GetRes("StatusWarn", "Warn");
            VaultStatusText.Foreground = GetStatusBrush(snap.PasswordVaultOk);
            VaultDetailText.Text = snap.PasswordVaultDetail;

            NetworkStatusBadge.Text = snap.NetworkConnected ? "Gemini · API ready" : GetRes("GeminiStatusOffline", "Gemini · Offline");

            CoreCallResult rust = XenonCoreBridge.RunHealthCheck();
            RustStatusText.Text = rust.Ok ? GetRes("StatusOk", "OK") : GetRes("StatusWarn", "Warn");
            RustStatusText.Foreground = GetStatusBrush(rust.Ok);
            RustDetailText.Text = string.IsNullOrEmpty(rust.Error) ? rust.Summary : rust.Summary + " (" + rust.Error + ")";
            HealthJsonBox.Text = rust.RawJson ?? string.Empty;
        }

        private Brush GetStatusBrush(bool ok)
        {
            string key = ok ? "XenonSuccessBrush" : "XenonWarningBrush";
            return (Brush)Application.Current.Resources[key];
        }

        private string GetRes(string key, string fallback)
        {
            string value = _resources.GetString(key);
            return string.IsNullOrEmpty(value) ? fallback : value;
        }

        private void SwitchToTab(int index)
        {
            _activeTabIndex = ((index % 3) + 3) % 3;
            CockpitView.Visibility = _activeTabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            TerminalView.Visibility = _activeTabIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            CodeView.Visibility = _activeTabIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
            UpdateTabHighlight();
        }

        private void UpdateTabHighlight()
        {
            Brush activeBorder = (Brush)Application.Current.Resources["XenonAccentBlueBrush"];
            Brush transparent = new SolidColorBrush(Windows.UI.Colors.Transparent);
            Brush activeText = (Brush)Application.Current.Resources["XenonTextPrimaryBrush"];
            Brush mutedText = (Brush)Application.Current.Resources["XenonTextSecondaryBrush"];

            TabCockpitBtn.BorderBrush = _activeTabIndex == 0 ? activeBorder : transparent;
            TabCockpitBtn.Foreground = _activeTabIndex == 0 ? activeText : mutedText;
            TabTerminalBtn.BorderBrush = _activeTabIndex == 1 ? activeBorder : transparent;
            TabTerminalBtn.Foreground = _activeTabIndex == 1 ? activeText : mutedText;
            TabCodeBtn.BorderBrush = _activeTabIndex == 2 ? activeBorder : transparent;
            TabCodeBtn.Foreground = _activeTabIndex == 2 ? activeText : mutedText;
        }

        private void OnSelectCockpitTab(object sender, RoutedEventArgs e)
        {
            SwitchToTab(0);
        }

        private void OnSelectTerminalTab(object sender, RoutedEventArgs e)
        {
            SwitchToTab(1);
        }

        private void OnSelectCodeTab(object sender, RoutedEventArgs e)
        {
            SwitchToTab(2);
        }

        private void OnToggleContextPanel(object sender, RoutedEventArgs e)
        {
            _contextPanelVisible = !_contextPanelVisible;
            ContextPanel.Visibility = _contextPanelVisible ? Visibility.Visible : Visibility.Collapsed;
            ContextPanelColumn.Width = _contextPanelVisible ? new GridLength(284) : new GridLength(0);
        }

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

        private void OnPaletteCockpit(object sender, RoutedEventArgs e)
        {
            OnCloseOverlays(sender, e);
            SwitchToTab(0);
        }

        private void OnPaletteTerminal(object sender, RoutedEventArgs e)
        {
            OnCloseOverlays(sender, e);
            SwitchToTab(1);
        }

        private void OnPaletteCode(object sender, RoutedEventArgs e)
        {
            OnCloseOverlays(sender, e);
            SwitchToTab(2);
        }

        private async void OnPaletteRunChecks(object sender, RoutedEventArgs e)
        {
            OnCloseOverlays(sender, e);
            SwitchToTab(0);
            await RefreshDiagnosticsAsync();
        }

        private void OnTerminalRunClicked(object sender, RoutedEventArgs e)
        {
            RunTerminalLine();
        }

        private void OnTerminalInputKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                RunTerminalLine();
                e.Handled = true;
            }
        }

        private void RunTerminalLine()
        {
            string line = TerminalInputBox.Text;
            TerminalInputBox.Text = string.Empty;
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            CoreCallResult res = XenonCoreBridge.ExecuteInternalTerminal(line);
            if (string.Equals(res.Summary, "[internal:clear]", StringComparison.Ordinal))
            {
                TerminalOutputBox.Text = string.Empty;
                return;
            }
            TerminalOutputBox.Text += "\n> " + line + "\n" + res.Summary + "\n";
        }

        private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
        {
            // Ignore single-letter shortcuts while typing inside the terminal input box.
            if (e.OriginalSource is TextBox && e.Key != VirtualKey.Escape)
            {
                return;
            }

            CoreVirtualKeyStates ctrlState = Window.Current.CoreWindow.GetKeyState(VirtualKey.Control);
            bool ctrlDown = (ctrlState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

            switch (e.Key)
            {
                case VirtualKey.GamepadLeftShoulder:
                    SwitchToTab(_activeTabIndex - 1);
                    e.Handled = true;
                    break;
                case VirtualKey.GamepadRightShoulder:
                    SwitchToTab(_activeTabIndex + 1);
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
            }
        }
    }
}

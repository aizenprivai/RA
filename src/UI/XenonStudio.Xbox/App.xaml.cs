using System;
using System.IO;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Storage;
using Windows.System.Profile;
using Windows.UI;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using XenonStudio.Xbox.Services;

namespace XenonStudio.Xbox
{
    sealed partial class App : Application
    {
        public static Func<Task> FlushBeforeSuspendAsync;

        public App()
        {
            WriteBootLog("[BOOT 1] App.ctor start");
            try
            {
                this.InitializeComponent();
            }
            catch (Exception ex)
            {
                WriteBootLog("[CRASH App.InitializeComponent] " + ex);
                throw;
            }
            WriteBootLog("[BOOT 2] App.InitializeComponent OK");

            this.Suspending += OnSuspending;
            this.UnhandledException += OnUnhandledException;

            // True XYFocus navigation with gamepad + full native mouse/keyboard support.
            this.RequiresPointerMode = ApplicationRequiresPointerMode.WhenRequested;
        }

        public static void WriteBootLog(string message)
        {
            try
            {
                string logPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "boot_log.txt");
                string line = "[" + DateTimeOffset.UtcNow.ToString("O") + "] " + message + Environment.NewLine;
                File.AppendAllText(logPath, line);
            }
            catch
            {
                // Boot tracing must never itself crash startup.
            }
        }

        public static void ShowFatalFallback(string title, string detail)
        {
            try
            {
                Grid root = new Grid
                {
                    Background = new SolidColorBrush(Color.FromArgb(255, 11, 13, 18)),
                    Padding = new Thickness(40, 32, 40, 32)
                };
                ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                StackPanel stack = new StackPanel { Spacing = 14 };
                stack.Children.Add(new TextBlock
                {
                    Text = title ?? "XENON Startup Error",
                    FontSize = 26,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 224, 90, 102))
                });
                stack.Children.Add(new TextBlock
                {
                    Text = detail ?? string.Empty,
                    FontSize = 18,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 230, 234, 242))
                });
                scroll.Content = stack;
                root.Children.Add(scroll);
                Window.Current.Content = root;
                Window.Current.Activate();
            }
            catch
            {
                // Last-resort guard.
            }
        }

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            WriteBootLog("[BOOT 3] OnLaunched start");
            try
            {
                ConfigureXboxDisplay();
            }
            catch (Exception ex)
            {
                WriteBootLog("[WARN ConfigureXboxDisplay] " + ex.Message);
            }

            Frame rootFrame = Window.Current.Content as Frame;
            if (rootFrame == null)
            {
                rootFrame = new Frame();
                rootFrame.NavigationFailed += OnNavigationFailed;
                Window.Current.Content = rootFrame;
            }

            if (e.PrelaunchActivated == false)
            {
                if (rootFrame.Content == null)
                {
                    try
                    {
                        rootFrame.Navigate(typeof(MainPage), e.Arguments);
                    }
                    catch (Exception ex)
                    {
                        WriteBootLog("[CRASH Navigate(MainPage)] " + ex);
                        ShowFatalFallback("XENON Startup Error", ex.ToString());
                    }
                }
                Window.Current.Activate();
            }
        }

        private void ConfigureXboxDisplay()
        {
            if (string.Equals(AnalyticsInfo.VersionInfo.DeviceFamily, "Windows.Xbox", StringComparison.OrdinalIgnoreCase))
            {
                ApplicationViewScaling.TrySetDisableLayoutScaling(true);
                ApplicationView.GetForCurrentView().SetDesiredBoundsMode(ApplicationViewBoundsMode.UseCoreWindow);
            }
        }

        private async void OnUnhandledException(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs e)
        {
            string detail = e.Exception != null ? e.Exception.ToString() : "null";
            WriteBootLog("[UNHANDLED] " + e.Message + " | " + detail);
            e.Handled = true;
            if (Window.Current != null && Window.Current.Content == null)
            {
                ShowFatalFallback("Unhandled Exception", e.Message + "\n\n" + detail);
            }
            await LocalDiagnosticsService.LogErrorAsync("UnhandledException", e.Message);
        }

        private void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
        {
            string msg = "Failed to load Page " + e.SourcePageType.FullName;
            WriteBootLog("[CRASH OnNavigationFailed] " + msg);
            ShowFatalFallback("XENON Navigation Error", msg);
        }

        private async void OnSuspending(object sender, SuspendingEventArgs e)
        {
            SuspendingDeferral deferral = e.SuspendingOperation.GetDeferral();
            try
            {
                if (FlushBeforeSuspendAsync != null)
                {
                    await FlushBeforeSuspendAsync();
                }
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("OnSuspending", ex.Message);
            }
            finally
            {
                deferral.Complete();
            }
        }
    }
}

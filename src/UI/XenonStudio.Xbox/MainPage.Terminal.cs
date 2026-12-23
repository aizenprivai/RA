using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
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
        // ---- Terminal Pillar & Live Split Terminal Mirror ----

        private async void OnQuickTerminalCmdClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            if (btn != null && btn.Tag is string)
            {
                await ExecuteTerminalLineAsync((string)btn.Tag);
            }
        }

        private async void OnTerminalRunClick(object sender, RoutedEventArgs e)
        {
            string line = TerminalInputBox.Text;
            TerminalInputBox.Text = string.Empty;
            await ExecuteTerminalLineAsync(line);
        }

        private async void OnSplitTerminalRunClick(object sender, RoutedEventArgs e)
        {
            string line = SplitTerminalInputBox.Text;
            SplitTerminalInputBox.Text = string.Empty;
            await ExecuteTerminalLineAsync(line);
        }

        private async void OnSplitTerminalKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                string line = SplitTerminalInputBox.Text;
                SplitTerminalInputBox.Text = string.Empty;
                await ExecuteTerminalLineAsync(line);
            }
        }

        private async void OnTerminalInputKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                string line = TerminalInputBox.Text;
                TerminalInputBox.Text = string.Empty;
                await ExecuteTerminalLineAsync(line);
            }
            else if (e.Key == VirtualKey.Up && _terminalHistory.Count > 0)
            {
                e.Handled = true;
                if (_terminalHistoryIdx < _terminalHistory.Count - 1) _terminalHistoryIdx++;
                TerminalInputBox.Text = _terminalHistory[_terminalHistory.Count - 1 - _terminalHistoryIdx];
            }
            else if (e.Key == VirtualKey.Down && _terminalHistory.Count > 0)
            {
                e.Handled = true;
                if (_terminalHistoryIdx > 0)
                {
                    _terminalHistoryIdx--;
                    TerminalInputBox.Text = _terminalHistory[_terminalHistory.Count - 1 - _terminalHistoryIdx];
                }
                else
                {
                    _terminalHistoryIdx = -1;
                    TerminalInputBox.Text = string.Empty;
                }
            }
        }

        private async void OnTerminalInputChanged(object sender, TextChangedEventArgs e)
        {
            string prefix = TerminalInputBox.Text ?? string.Empty;
            if (prefix.Length == 0)
            {
                TerminalSuggestionsPanel.Children.Clear();
                return;
            }
            List<TaskViewModel> tasks = XenonCoreBridge.ListTasks();
            string stateJson = await WorkspaceService.BuildTerminalStateJsonAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, _terminalCwd, tasks);
            List<TerminalSuggestionView> suggestions = XenonCoreBridge.SuggestTerminalCommands(prefix, stateJson, 8);
            TerminalSuggestionsPanel.Children.Clear();
            for (int i = 0; i < suggestions.Count; i++)
            {
                TerminalSuggestionView sg = suggestions[i];
                Button chip = new Button
                {
                    Content = sg.Display,
                    Style = (Style)Application.Current.Resources["RaSubtleChipButtonStyle"],
                    Tag = sg.Text
                };
                chip.Click += (s, args) =>
                {
                    TerminalInputBox.Text = (string)((Button)s).Tag;
                    TerminalInputBox.SelectionStart = TerminalInputBox.Text.Length;
                };
                TerminalSuggestionsPanel.Children.Add(chip);
            }
        }

        private async Task ExecuteTerminalLineAsync(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            _terminalHistory.Add(line.Trim());
            _terminalHistoryIdx = -1;

            SetAgentPulseState(false, false, true, false, "Exec");
            try
            {
                List<TaskViewModel> tasks = XenonCoreBridge.ListTasks();
                string stateJson = await WorkspaceService.BuildTerminalStateJsonAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, _terminalCwd, tasks);
                TerminalExecResult res = XenonCoreBridge.ExecuteTerminalWithState(line, stateJson);

                if (res.Action == "clear")
                {
                    TerminalOutputRich.Blocks.Clear();
                    _terminalPlainText.Clear();
                    SyncSplitTerminalMirror();
                    return;
                }

                AppendTerminalPlainLine("ra:" + _terminalCwd + "$ " + line, "volt");

                if (res.Action == "mkdir" && !string.IsNullOrEmpty(res.TargetPath))
                {
                    if (await EnsurePermissionAsync("create_file", res.TargetPath,
                        "Créer le dossier via le terminal ?", "Create folder via terminal?"))
                    {
                        await WorkspaceService.CreateFolderAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, res.TargetPath);
                        await RefreshProjectFilesCacheAsync();
                    }
                    else
                    {
                        AppendTerminalPlainLine(Loc("[Permission refusée] mkdir bloqué.", "[Permission denied] mkdir blocked."), "warning");
                        ScrollTerminalsToEnd();
                        return;
                    }
                }
                else if (res.Action == "touch" && !string.IsNullOrEmpty(res.TargetPath))
                {
                    if (await EnsurePermissionAsync("create_file", res.TargetPath,
                        "Créer le fichier via le terminal ?", "Create file via terminal?"))
                    {
                        await WorkspaceService.WriteFileAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, res.TargetPath, string.Empty, false);
                        await RefreshProjectFilesCacheAsync();
                    }
                    else
                    {
                        AppendTerminalPlainLine(Loc("[Permission refusée] touch bloqué.", "[Permission denied] touch blocked."), "warning");
                        ScrollTerminalsToEnd();
                        return;
                    }
                }
                else if (res.Action == "cd" && !string.IsNullOrEmpty(res.TargetPath))
                {
                    _terminalCwd = res.TargetPath;
                    TerminalCwdText.Text = _terminalCwd;
                }
                else if (res.Action == "cat" && !string.IsNullOrEmpty(res.TargetPath))
                {
                    string fileText = await WorkspaceService.ReadFileAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, res.TargetPath);
                    if (fileText != null)
                    {
                        AppendTerminalPlainLine(fileText, "primary");
                        ScrollTerminalsToEnd();
                        return;
                    }
                }

                if (res.StyledLines != null && res.StyledLines.Count > 0)
                {
                    for (int i = 0; i < res.StyledLines.Count; i++)
                    {
                        AppendTerminalStyledRow(res.StyledLines[i]);
                    }
                }
                else if (!string.IsNullOrEmpty(res.Output))
                {
                    AppendTerminalPlainLine(res.Output, res.Ok ? "primary" : "danger");
                }

                ScrollTerminalsToEnd();
            }
            finally
            {
                SetAgentPulseState(false, false, false, false, string.Empty);
            }
        }

        private void AppendTerminalPlainLine(string text, string tone)
        {
            Paragraph p = new Paragraph();
            p.Inlines.Add(new Run { Text = text, Foreground = ResolveTerminalToneBrush(tone) });
            TerminalOutputRich.Blocks.Add(p);
            _terminalPlainText.AppendLine(text);
            SyncSplitTerminalMirror();
        }

        private void AppendTerminalStyledRow(List<StyledTerminalSpan> row)
        {
            Paragraph p = new Paragraph();
            StringBuilder lineBuf = new StringBuilder();
            for (int i = 0; i < row.Count; i++)
            {
                StyledTerminalSpan sp = row[i];
                p.Inlines.Add(new Run { Text = sp.Text, Foreground = ResolveTerminalToneBrush(sp.Tone) });
                lineBuf.Append(sp.Text);
            }
            TerminalOutputRich.Blocks.Add(p);
            _terminalPlainText.AppendLine(lineBuf.ToString());
            SyncSplitTerminalMirror();
        }

        private void SyncSplitTerminalMirror()
        {
            if (SplitTerminalOutputText != null)
            {
                string all = _terminalPlainText.ToString();
                if (all.Length > 12000) all = all.Substring(all.Length - 12000);
                SplitTerminalOutputText.Text = all;
            }
        }

        private void ScrollTerminalsToEnd()
        {
            TerminalScroll.UpdateLayout();
            TerminalScroll.ChangeView(null, TerminalScroll.ScrollableHeight, null);
            if (SplitTerminalScroll != null && _rightDockOpen)
            {
                SplitTerminalScroll.UpdateLayout();
                SplitTerminalScroll.ChangeView(null, SplitTerminalScroll.ScrollableHeight, null);
            }
        }

        private Brush ResolveTerminalToneBrush(string tone)
        {
            switch (tone)
            {
                case "volt":
                case "accent":
                case "blue": return GetResourceBrush("RaVoltBrush");
                case "indigo": return GetResourceBrush("RaIndigoTextBrush");
                case "muted": return GetResourceBrush("RaTextMutedBrush");
                case "secondary": return GetResourceBrush("RaTextSecondaryBrush");
                case "danger": return GetResourceBrush("RaDangerBrush");
                case "warning": return GetResourceBrush("RaWarningBrush");
                case "success": return GetResourceBrush("RaSuccessBrush");
                default: return GetResourceBrush("RaTextPrimaryBrush");
            }
        }
    }
}

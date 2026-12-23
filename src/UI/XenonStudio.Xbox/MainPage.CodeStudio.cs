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
        // ---- Code Studio ----

        private async Task OpenFileInEditorAsync(string wsId, string projName, string relPath, bool switchView)
        {
            string content = await WorkspaceService.ReadFileAsync(wsId, projName, relPath);
            if (content == null) return;

            EditorTabState existing = _tabs.FirstOrDefault(t =>
                string.Equals(t.WorkspaceId, wsId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(t.ProjectName, projName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(t.RelativePath, relPath, StringComparison.OrdinalIgnoreCase));

            if (existing == null)
            {
                existing = new EditorTabState
                {
                    WorkspaceId = wsId,
                    ProjectName = projName,
                    RelativePath = relPath,
                    DisplayName = relPath.Contains('/') ? relPath.Substring(relPath.LastIndexOf('/') + 1) : relPath,
                    Language = XenonCoreBridge.DetectLanguage(relPath),
                    Content = content,
                    IsDirty = false
                };
                _tabs.Add(existing);
            }
            else
            {
                existing.Content = content;
                existing.IsDirty = false;
            }

            _activeTab = existing;
            _settings.ActiveFilePath = relPath;
            await WorkspaceService.RecordRecentFileAsync(wsId, projName, relPath);
            await SettingsService.SaveAsync(_settings);

            LoadActiveTabIntoEditor();
            RebuildEditorTabsStrip();
            UpdateComposerSummary();
            if (switchView)
            {
                SwitchMode("pro", false);
                NavigateToSection("code", true);
            }
        }

        private void LoadActiveTabIntoEditor()
        {
            _suppressEditorChanged = true;
            try
            {
                string text = _activeTab != null ? _activeTab.Content : string.Empty;
                CodeEditorBox.Document.SetText(TextSetOptions.None, text);
                UpdateLineNumbers(text);
                ApplySyntaxHighlighting();
                UpdateEditorStatus();
            }
            finally
            {
                _suppressEditorChanged = false;
            }
        }

        private void RebuildEditorTabsStrip()
        {
            EditorTabsPanel.Children.Clear();
            Brush volt = GetResourceBrush("RaVoltBrush");
            Brush subtle = GetResourceBrush("RaBorderSubtleBrush");
            Brush primary = GetResourceBrush("RaTextPrimaryBrush");
            Brush secondary = GetResourceBrush("RaTextSecondaryBrush");

            for (int i = 0; i < _tabs.Count; i++)
            {
                EditorTabState tab = _tabs[i];
                bool isActive = tab == _activeTab;
                StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0 };
                Button selectBtn = new Button
                {
                    Content = (tab.IsDirty ? "● " : string.Empty) + tab.DisplayName,
                    Style = (Style)Application.Current.Resources["RaTabButtonStyle"],
                    BorderBrush = isActive ? volt : subtle,
                    Foreground = isActive ? primary : secondary,
                    Tag = tab
                };
                selectBtn.Click += (s, args) =>
                {
                    _activeTab = (EditorTabState)((Button)s).Tag;
                    LoadActiveTabIntoEditor();
                    RebuildEditorTabsStrip();
                    UpdateComposerSummary();
                };

                Button closeBtn = new Button
                {
                    Content = "×",
                    Style = (Style)Application.Current.Resources["RaTabButtonStyle"],
                    Padding = new Thickness(8, 7, 8, 7),
                    MinWidth = 34,
                    BorderBrush = isActive ? volt : subtle,
                    Foreground = secondary,
                    Tag = tab
                };
                closeBtn.Click += async (s, args) => await CloseTabAsync((EditorTabState)((Button)s).Tag);

                row.Children.Add(selectBtn);
                row.Children.Add(closeBtn);
                EditorTabsPanel.Children.Add(row);
            }
        }

        private async Task CloseTabAsync(EditorTabState tab)
        {
            if (tab == null) return;
            if (tab.IsDirty)
            {
                ContentDialog dlg = new ContentDialog
                {
                    Title = Loc("Modifications non enregistrées", "Unsaved changes"),
                    Content = tab.RelativePath,
                    PrimaryButtonText = Loc("Enregistrer", "Save"),
                    SecondaryButtonText = Loc("Fermer sans sauver", "Discard"),
                    CloseButtonText = Loc("Annuler", "Cancel")
                };
                ContentDialogResult res = await dlg.ShowAsync();
                if (res == ContentDialogResult.None) return;
                if (res == ContentDialogResult.Primary)
                {
                    _activeTab = tab;
                    await SaveActiveTabAsync();
                }
            }
            _tabs.Remove(tab);
            _activeTab = _tabs.LastOrDefault();
            LoadActiveTabIntoEditor();
            RebuildEditorTabsStrip();
            UpdateComposerSummary();
        }

        private void OnCodeEditorTextChanged(object sender, RoutedEventArgs e)
        {
            if (_suppressEditorChanged || _activeTab == null) return;
            string current;
            CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out current);
            _activeTab.Content = current;
            bool wasDirty = _activeTab.IsDirty;
            _activeTab.IsDirty = true;
            UpdateLineNumbers(current);
            if (!wasDirty)
            {
                UpdateEditorStatus();
                RebuildEditorTabsStrip();
            }
            ScheduleSyntaxHighlighting();
        }

        private void ScheduleSyntaxHighlighting()
        {
            if (_isUnloaded) return;
            if (_highlightDebounceTimer == null)
            {
                _highlightDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
                _highlightDebounceTimer.Tick += OnHighlightDebounceTick;
            }
            _highlightDebounceTimer.Stop();
            _highlightDebounceTimer.Start();
        }

        private void OnHighlightDebounceTick(object sender, object e)
        {
            if (_highlightDebounceTimer != null)
            {
                _highlightDebounceTimer.Stop();
            }
            if (_isUnloaded || _activeTab == null) return;
            ApplySyntaxHighlighting();
            if (_symbolsVisible)
            {
                string text;
                CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out text);
                SymbolsListView.ItemsSource = XenonCoreBridge.ExtractSymbols(_activeTab.Language, text);
            }
        }

        private void UpdateLineNumbers(string text)
        {
            int count = 1;
            if (!string.IsNullOrEmpty(text))
            {
                for (int i = 0; i < text.Length; i++)
                {
                    if (text[i] == '\n') count++;
                }
            }
            int capped = Math.Min(count, 2000);
            if (capped == _lastLineNumberCount)
            {
                return;
            }
            _lastLineNumberCount = capped;
            StringBuilder sb = new StringBuilder(capped * 4);
            for (int i = 1; i <= capped; i++)
            {
                if (i > 1) sb.Append('\n');
                sb.Append(i);
            }
            LineNumbersBlock.Text = sb.ToString();
        }

        private void UpdateEditorStatus()
        {
            if (_activeTab == null)
            {
                EditorStatusText.Text = Loc("Aucun fichier ouvert", "No file open");
                return;
            }
            EditorStatusText.Text = string.Format(
                "{0} | {1} | {2} | UTF-8",
                _activeTab.RelativePath,
                _activeTab.Language,
                _activeTab.IsDirty ? Loc("Modifié", "Modified") : Loc("Enregistré", "Saved"));
        }

        private void ApplySyntaxHighlighting()
        {
            if (_activeTab == null) return;
            string text;
            CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out text);
            if (string.IsNullOrEmpty(text) || text.Length > 40000) return;

            bool prevSuppress = _suppressEditorChanged;
            _suppressEditorChanged = true;
            try
            {
                ITextRange all = CodeEditorBox.Document.GetRange(0, text.Length);
                all.CharacterFormat.ForegroundColor = GetResourceColor("RaTextPrimaryBrush", Colors.White);

                List<SyntaxTokenInfo> tokens = XenonCoreBridge.TokenizeSource(_activeTab.Language, text);
                for (int i = 0; i < tokens.Count; i++)
                {
                    SyntaxTokenInfo t = tokens[i];
                    if (t.Utf16Len <= 0 || t.Utf16Start < 0 || t.Utf16Start + t.Utf16Len > text.Length) continue;
                    ITextRange range = CodeEditorBox.Document.GetRange(t.Utf16Start, t.Utf16Start + t.Utf16Len);
                    range.CharacterFormat.ForegroundColor = ResolveTokenColor(t.Kind);
                }
            }
            finally
            {
                _suppressEditorChanged = prevSuppress;
            }
        }

        private Color ResolveTokenColor(string kind)
        {
            switch (kind)
            {
                case "keyword": return GetResourceColor("RaSyntaxKeywordBrush", Color.FromArgb(255, 181, 255, 0));
                case "type": return GetResourceColor("RaSyntaxTypeBrush", Color.FromArgb(255, 142, 197, 255));
                case "string_literal": return GetResourceColor("RaSyntaxStringBrush", Color.FromArgb(255, 232, 226, 184));
                case "comment": return GetResourceColor("RaSyntaxCommentBrush", Color.FromArgb(255, 109, 115, 145));
                case "number": return GetResourceColor("RaSyntaxNumberBrush", Colors.White);
                case "punctuation": return GetResourceColor("RaSyntaxPunctBrush", Color.FromArgb(255, 168, 174, 196));
                default: return GetResourceColor("RaTextPrimaryBrush", Color.FromArgb(255, 242, 244, 248));
            }
        }

        private async void OnSaveFileClick(object sender, RoutedEventArgs e)
        {
            await SaveActiveTabAsync();
        }

        private async Task SaveActiveTabAsync()
        {
            if (_activeTab == null) return;
            if (string.Equals(_settings.PermissionPosture, "readonly", StringComparison.OrdinalIgnoreCase))
            {
                bool allowed = await EnsurePermissionAsync(
                    "modify_file",
                    _activeTab.RelativePath,
                    "Enregistrer les modifications dans le fichier actif ?",
                    "Save changes to the active file?");
                if (!allowed) return;
            }
            string text;
            CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out text);
            _activeTab.Content = text;
            bool ok = await WorkspaceService.WriteFileAsync(
                _activeTab.WorkspaceId,
                _activeTab.ProjectName,
                _activeTab.RelativePath,
                text,
                true);
            if (ok)
            {
                _activeTab.IsDirty = false;
                await WorkspaceService.ClearRecoveryDraftAsync(_activeTab.WorkspaceId, _activeTab.ProjectName, _activeTab.RelativePath);
                UpdateEditorStatus();
                RebuildEditorTabsStrip();
                await RefreshCheckpointsListAsync();
                await RefreshTelemetryStripAsync();
                SetHorizonState("ok", Loc("Enregistré (checkpoint SHA-256)", "Saved (SHA-256 checkpoint)"));
            }
        }

        private void OnUndoClick(object sender, RoutedEventArgs e)
        {
            if (CodeEditorBox.Document.CanUndo()) CodeEditorBox.Document.Undo();
        }

        private void OnRedoClick(object sender, RoutedEventArgs e)
        {
            if (CodeEditorBox.Document.CanRedo()) CodeEditorBox.Document.Redo();
        }

        private void OnHighlightNowClick(object sender, RoutedEventArgs e)
        {
            ApplySyntaxHighlighting();
        }

        private void OnToggleFindBarClick(object sender, RoutedEventArgs e)
        {
            bool show = FindReplaceBar.Visibility != Visibility.Visible;
            FindReplaceBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) FindBox.Focus(FocusState.Programmatic);
        }

        private void OnFindNextClick(object sender, RoutedEventArgs e)
        {
            string q = FindBox.Text;
            if (string.IsNullOrEmpty(q)) return;
            string text;
            CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out text);
            int start = Math.Min(CodeEditorBox.Document.Selection.EndPosition, text.Length);
            int idx = text.IndexOf(q, start, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) idx = text.IndexOf(q, 0, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                CodeEditorBox.Document.Selection.SetRange(idx, idx + q.Length);
                CodeEditorBox.Document.Selection.ScrollIntoView(PointOptions.Start);
            }
        }

        private void OnReplaceAllClick(object sender, RoutedEventArgs e)
        {
            string q = FindBox.Text;
            string r = ReplaceBox.Text ?? string.Empty;
            if (string.IsNullOrEmpty(q) || _activeTab == null) return;
            string text;
            CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out text);
            string updated = text.Replace(q, r);
            CodeEditorBox.Document.SetText(TextSetOptions.None, updated);
            _activeTab.Content = updated;
            _activeTab.IsDirty = true;
            ApplySyntaxHighlighting();
            UpdateLineNumbers(updated);
        }

        private void OnFormatCodeClick(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null) return;
            string text;
            CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out text);
            FormatCodeResult res = XenonCoreBridge.FormatCode(_activeTab.Language, text, 4, false);
            if (res.Ok && res.Changed)
            {
                CodeEditorBox.Document.SetText(TextSetOptions.None, res.Formatted);
                _activeTab.Content = res.Formatted;
                _activeTab.IsDirty = true;
                ApplySyntaxHighlighting();
                UpdateLineNumbers(res.Formatted);
                EditorStatusText.Text = string.Format(Loc("Formaté ({0} ligne(s) modifiée(s)).", "Formatted ({0} line(s) changed)."), res.LinesModified);
            }
            else
            {
                EditorStatusText.Text = Loc("Code déjà proprement formaté.", "Code already cleanly formatted.");
            }
        }

        private void OnToggleSymbolsClick(object sender, RoutedEventArgs e)
        {
            _symbolsVisible = !_symbolsVisible;
            SymbolsPane.Visibility = _symbolsVisible ? Visibility.Visible : Visibility.Collapsed;
            SymbolsPaneCol.Width = _symbolsVisible ? new GridLength(250) : new GridLength(0);
            if (_symbolsVisible && _activeTab != null)
            {
                string text;
                CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out text);
                SymbolsListView.ItemsSource = XenonCoreBridge.ExtractSymbols(_activeTab.Language, text);
            }
        }

        private void OnSymbolItemClick(object sender, ItemClickEventArgs e)
        {
            SymbolInfoView sym = e.ClickedItem as SymbolInfoView;
            if (sym == null) return;
            CodeEditorBox.Document.Selection.SetRange(sym.Utf16Start, sym.Utf16Start + sym.Name.Length);
            CodeEditorBox.Document.Selection.ScrollIntoView(PointOptions.Start);
        }

        private void OnMatchBracketClick(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null) return;
            string text;
            CodeEditorBox.Document.GetText(TextGetOptions.UseLf, out text);
            int cursor = CodeEditorBox.Document.Selection.StartPosition;
            BracketMatchView m = XenonCoreBridge.MatchBracket(_activeTab.Language, text, cursor, false);
            if (m.Matched)
            {
                int target = Math.Abs(cursor - m.OpenUtf16) <= 1 ? m.CloseUtf16 : m.OpenUtf16;
                CodeEditorBox.Document.Selection.SetRange(target, target + 1);
                CodeEditorBox.Document.Selection.ScrollIntoView(PointOptions.Start);
                EditorStatusText.Text = string.Format("Parenthèse '{0}' : L{1} ↔ L{2}", m.Bracket, m.OpenLine, m.CloseLine);
            }
            else
            {
                EditorStatusText.Text = m.Unbalanced
                    ? Loc("Parenthèse non équilibrée !", "Unbalanced bracket!")
                    : Loc("Placez le curseur sur (, [, ou {.", "Place cursor on (, [, or {.");
            }
        }

        private async void OnRestoreRecoveryClick(object sender, RoutedEventArgs e)
        {
            if (_pendingRecovery == null) return;
            await OpenFileInEditorAsync(_pendingRecovery.WorkspaceId, _pendingRecovery.ProjectName, _pendingRecovery.RelativePath, true);
            CodeEditorBox.Document.SetText(TextSetOptions.None, _pendingRecovery.Content);
            if (_activeTab != null)
            {
                _activeTab.Content = _pendingRecovery.Content;
                _activeTab.IsDirty = true;
            }
            RecoveryBanner.Visibility = Visibility.Collapsed;
            _pendingRecovery = null;
        }

        private async void OnDismissRecoveryClick(object sender, RoutedEventArgs e)
        {
            await WorkspaceService.ClearAllRecoveryDraftsAsync();
            RecoveryBanner.Visibility = Visibility.Collapsed;
            _pendingRecovery = null;
        }

    }

}


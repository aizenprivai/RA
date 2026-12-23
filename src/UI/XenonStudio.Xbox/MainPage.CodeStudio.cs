using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Media;
using XenonStudio.Xbox.Models;
using XenonStudio.Xbox.Services;

namespace XenonStudio.Xbox
{
    public sealed partial class MainPage : Page
    {
        // ---- Contextual Read-Only Code & Diff Viewer ----

        private async Task RefreshProjectFilesCacheAsync()
        {
            _projectFiles = await WorkspaceService.ListProjectFilesAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
            List<WorkspaceFileEntry> filesOnly = _projectFiles.Where(f => !f.IsDirectory).ToList();
            _suppressCodeViewerChanged = true;
            try
            {
                CodeViewerFileCombo.ItemsSource = filesOnly;
                if (!string.IsNullOrEmpty(_activeCodeViewerPath))
                {
                    CodeViewerFileCombo.SelectedItem = filesOnly.FirstOrDefault(
                        f => string.Equals(f.RelativePath, _activeCodeViewerPath, StringComparison.OrdinalIgnoreCase));
                }
            }
            finally
            {
                _suppressCodeViewerChanged = false;
            }
        }

        private async void OnCodeViewerFileChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressCodeViewerChanged) return;
            WorkspaceFileEntry entry = CodeViewerFileCombo.SelectedItem as WorkspaceFileEntry;
            if (entry != null && !entry.IsDirectory)
            {
                await OpenFileInCodeViewerAsync(entry.RelativePath);
            }
        }

        private async Task OpenFileInCodeViewerAsync(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return;
            string content = await WorkspaceService.ReadFileAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, relativePath);
            _activeCodeViewerPath = relativePath;
            _activeCodeViewerContent = content ?? string.Empty;
            _settings.ActiveFilePath = relativePath;

            ShowCodeInReadOnlyViewer(relativePath, _activeCodeViewerContent, false);
            if (_activePillar != "chat") SelectPillar("chat", false);
            _rightDockOpen = true;
            _rightDockTab = "code";
            ApplyChatChromeLayout();
            CompositionEffects.AnimateEntrance(RightDockPane, _settings.ReducedMotion, 8f, 150);
        }

        private void ShowCodeInReadOnlyViewer(string title, string code, bool isAiProposal)
        {
            _activeCodeViewerContent = code ?? string.Empty;
            CodeViewerMetaText.Text = (isAiProposal ? Loc("Proposition IA (lecture seule) · ", "AI proposal (read-only) · ") : Loc("Lecture seule · ", "Read-only · ")) + (title ?? "code");
            AiDiffApplyBar.Visibility = isAiProposal ? Visibility.Visible : Visibility.Collapsed;

            CodeViewerRich.Blocks.Clear();
            Paragraph p = new Paragraph();
            Brush defaultBrush = GetResourceBrush("RaTextPrimaryBrush");
            Brush kwBrush = GetResourceBrush("RaSyntaxKeywordBrush");
            Brush commentBrush = GetResourceBrush("RaSyntaxCommentBrush");
            Brush addBrush = GetResourceBrush("RaSuccessBrush");
            Brush remBrush = GetResourceBrush("RaDangerBrush");
            Brush numBrush = GetResourceBrush("RaTextMutedBrush");

            string[] lines = (_activeCodeViewerContent ?? string.Empty).Replace("\r\n", "\n").Split('\n');
            int maxLines = Math.Min(lines.Length, 400);
            for (int i = 0; i < maxLines; i++)
            {
                string line = lines[i];
                p.Inlines.Add(new Run { Text = (i + 1).ToString().PadLeft(3) + "  ", Foreground = numBrush });

                string trimmed = line.TrimStart();
                Brush lineBrush = defaultBrush;
                if (trimmed.StartsWith("+") && !trimmed.StartsWith("+++")) lineBrush = addBrush;
                else if (trimmed.StartsWith("-") && !trimmed.StartsWith("---")) lineBrush = remBrush;
                else if (trimmed.StartsWith("//") || trimmed.StartsWith("#") || trimmed.StartsWith("/*")) lineBrush = commentBrush;
                else if (trimmed.StartsWith("using ") || trimmed.StartsWith("fn ") || trimmed.StartsWith("pub ") ||
                         trimmed.StartsWith("public ") || trimmed.StartsWith("private ") || trimmed.StartsWith("def ") ||
                         trimmed.StartsWith("class ") || trimmed.StartsWith("struct ") || trimmed.StartsWith("import "))
                {
                    lineBrush = kwBrush;
                }

                p.Inlines.Add(new Run { Text = line + "\n", Foreground = lineBrush });
            }
            if (lines.Length > maxLines)
            {
                p.Inlines.Add(new Run { Text = string.Format("\n… ({0} lignes supplémentaires)", lines.Length - maxLines), Foreground = numBrush });
            }
            CodeViewerRich.Blocks.Add(p);
        }

        private void OnCopyCodeViewerClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_activeCodeViewerContent)) return;
            DataPackage dp = new DataPackage();
            dp.SetText(_activeCodeViewerContent);
            Clipboard.SetContent(dp);
            SetHorizonState("ok", Loc("Code copié dans le presse-papiers.", "Code copied to clipboard."));
        }

        private async void OnApplyAiProposalClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_lastProposedCode)) return;
            string targetPath = !string.IsNullOrEmpty(_activeCodeViewerPath) ? _activeCodeViewerPath : "ai_output.txt";

            if (!await EnsurePermissionAsync(
                "modify_file",
                _settings.ActiveProjectName + "/" + targetPath,
                "Appliquer la proposition de code IA dans ce fichier ?",
                "Apply the AI code proposal to this file?"))
            {
                return;
            }

            bool saved = await WorkspaceService.WriteFileAsync(
                _settings.ActiveWorkspaceId, _settings.ActiveProjectName, targetPath, _lastProposedCode, true);
            if (saved)
            {
                _activeCodeViewerPath = targetPath;
                AiDiffApplyBar.Visibility = Visibility.Collapsed;
                await RefreshProjectFilesCacheAsync();
                ShowCodeInReadOnlyViewer(targetPath, _lastProposedCode, false);
                SetHorizonState("ok", Loc("Code appliqué : ", "Code applied: ") + targetPath);
            }
            else
            {
                SetHorizonState("error", Loc("Échec d'écriture du fichier.", "Failed to write file."));
            }
        }
    }
}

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
        // ---- Telemetry & Projects ----

        private async Task RefreshTelemetryStripAsync()
        {
            int ckCount = await WorkspaceService.CountCheckpointsAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
            MeterCheckpointsLabel.Text = ckCount + " / 50";
            MeterCheckpointsBar.Value = Math.Min(50, ckCount);
            SheetCheckpointsText.Text = Loc("Checkpoints : ", "Checkpoints: ") + ckCount + " / 50";

            List<TaskViewModel> tasks = XenonCoreBridge.ListTasks();
            SheetTasksList.ItemsSource = tasks;
            UpdateAgentBeacon(tasks);
            int readyCount = tasks.Count(t => t.IsReady);
            int blockedCount = tasks.Count(t => t.IsBlocked);

            List<GeminiHistoryEntry> hist = await GeminiChatService.LoadHistoryAsync();
            long totalTok = hist.Sum(x => x.TotalTokenCount);
            MeterGeminiLabel.Text = totalTok + " tok · " + hist.Count + " req";
            MeterGeminiBar.Value = Math.Min(100000, totalTok);

            string rustLabel = _lastRustTotal > 0 ? (_lastRustPassed + "/" + _lastRustTotal) : _lastRustSummary;
            string netLabel = _lastNetworkOk ? Loc("En ligne", "Online") : Loc("Hors ligne", "Offline");
            SheetMetaText.Text = string.Format("Rust : {0} · DAG : {1} prêt/{2} blq · {3}", rustLabel, readyCount, blockedCount, netLabel);
            UpdateComposerSummary();
        }

        private void ApplyActiveWorkspaceHeader()
        {
            ActiveProjectHeader.Text = _settings.ActiveWorkspaceId + " / " + _settings.ActiveProjectName;
            _terminalCwd = "/workspaces/" + _settings.ActiveWorkspaceId + "/" + _settings.ActiveProjectName;
            TerminalCwdText.Text = _terminalCwd;
            UpdateComposerSummary();
        }

        private async Task RefreshWorkspaceListsAsync()
        {
            _suppressWorkspaceChanged = true;
            try
            {
                List<WorkspaceInfo> wsList = await WorkspaceService.ListWorkspacesAsync();
                WorkspaceCombo.ItemsSource = wsList.Select(w => w.Id).ToList();
                WorkspaceCombo.SelectedItem = _settings.ActiveWorkspaceId;
            }
            finally
            {
                _suppressWorkspaceChanged = false;
            }

            TemplateCombo.ItemsSource = XenonCoreBridge.ListTemplates();
            if (TemplateCombo.Items.Count > 0 && TemplateCombo.SelectedIndex < 0)
            {
                TemplateCombo.SelectedIndex = 0;
            }

            await RefreshProjectsListAsync();
            await RefreshFilesListAsync();
            await RefreshCheckpointsListAsync();
        }

        private async Task RefreshProjectsListAsync()
        {
            _suppressProjectChanged = true;
            try
            {
                List<ProjectInfo> projects = await WorkspaceService.ListProjectsAsync(_settings.ActiveWorkspaceId);
                ProjectListView.ItemsSource = projects;
                ProjectInfo active = projects.FirstOrDefault(p => string.Equals(p.Name, _settings.ActiveProjectName, StringComparison.OrdinalIgnoreCase));
                ProjectListView.SelectedItem = active ?? projects.FirstOrDefault();
            }
            finally
            {
                _suppressProjectChanged = false;
            }
        }

        private async Task RefreshFilesListAsync()
        {
            List<WorkspaceFileEntry> files = await WorkspaceService.ListProjectFilesAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
            FileExplorerList.ItemsSource = files;
            SheetFilesList.ItemsSource = files;
        }

        private async Task RefreshCheckpointsListAsync()
        {
            CheckpointListView.ItemsSource = await WorkspaceService.ListCheckpointsAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
        }

        private async void OnRefreshWorkspaceClick(object sender, RoutedEventArgs e)
        {
            await RefreshWorkspaceListsAsync();
            await RefreshTelemetryStripAsync();
        }

        private async void OnWorkspaceSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressWorkspaceChanged || WorkspaceCombo.SelectedItem == null) return;
            _settings.ActiveWorkspaceId = WorkspaceCombo.SelectedItem.ToString();
            await SettingsService.SaveAsync(_settings);
            await RefreshProjectsListAsync();
            ProjectInfo first = ProjectListView.SelectedItem as ProjectInfo;
            _settings.ActiveProjectName = first != null ? first.Name : string.Empty;
            ApplyActiveWorkspaceHeader();
            await RefreshFilesListAsync();
            await RefreshCheckpointsListAsync();
            await RefreshTelemetryStripAsync();
        }

        private async void OnCreateWorkspaceClick(object sender, RoutedEventArgs e)
        {
            string name = NewWorkspaceBox.Text;
            if (await WorkspaceService.CreateWorkspaceAsync(name))
            {
                NewWorkspaceBox.Text = string.Empty;
                _settings.ActiveWorkspaceId = WorkspaceService.SanitizeSegment(name);
                await RefreshWorkspaceListsAsync();
                ApplyActiveWorkspaceHeader();
                WorkspaceStatusText.Text = Loc("Workspace créé.", "Workspace created.");
            }
        }

        private async void OnProjectSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressProjectChanged) return;
            ProjectInfo proj = ProjectListView.SelectedItem as ProjectInfo;
            if (proj == null) return;
            _settings.ActiveProjectName = proj.Name;
            await SettingsService.SaveAsync(_settings);
            ApplyActiveWorkspaceHeader();
            await RefreshFilesListAsync();
            await RefreshCheckpointsListAsync();
            await RefreshTelemetryStripAsync();
        }

        private async void OnCreateProjectClick(object sender, RoutedEventArgs e)
        {
            string projName = NewProjectNameBox.Text;
            TemplateInfoView tpl = TemplateCombo.SelectedItem as TemplateInfoView;
            string tid = tpl != null ? tpl.Id : "rust-crate";
            if (await WorkspaceService.CreateProjectFromTemplateAsync(_settings.ActiveWorkspaceId, projName, tid))
            {
                _settings.ActiveProjectName = WorkspaceService.SanitizeSegment(projName);
                NewProjectNameBox.Text = string.Empty;
                await RefreshWorkspaceListsAsync();
                ApplyActiveWorkspaceHeader();
                await ActivityService.RecordAsync("workspace", "ok", "Projet créé", _settings.ActiveProjectName, "projects");
                await RefreshTelemetryStripAsync();
                WorkspaceStatusText.Text = Loc("Projet créé : ", "Project created: ") + _settings.ActiveProjectName;
            }
        }

        private async void OnDeleteProjectClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_settings.ActiveProjectName)) return;
            if (!await EnsurePermissionAsync(
                "delete_file",
                _settings.ActiveWorkspaceId + "/" + _settings.ActiveProjectName,
                "Supprimer définitivement le projet actif ?",
                "Permanently delete the active project?"))
            {
                return;
            }
            if (await WorkspaceService.DeleteProjectAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName))
            {
                await RefreshWorkspaceListsAsync();
                await RefreshTelemetryStripAsync();
                WorkspaceStatusText.Text = Loc("Projet supprimé.", "Project deleted.");
            }
        }

        private async void OnCreateFileClick(object sender, RoutedEventArgs e)
        {
            string rel = NewEntryPathBox.Text;
            if (string.IsNullOrWhiteSpace(rel)) return;
            if (!await EnsurePermissionAsync(
                "create_file",
                rel,
                "Créer un nouveau fichier dans le projet actif ?",
                "Create a new file in the active project?"))
            {
                return;
            }
            if (await WorkspaceService.WriteFileAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, rel, string.Empty, false))
            {
                NewEntryPathBox.Text = string.Empty;
                await RefreshFilesListAsync();
                WorkspaceStatusText.Text = Loc("Fichier créé : ", "File created: ") + rel;
            }
        }

        private async void OnCreateFolderClick(object sender, RoutedEventArgs e)
        {
            string rel = NewEntryPathBox.Text;
            if (string.IsNullOrWhiteSpace(rel)) return;
            if (!await EnsurePermissionAsync(
                "create_file",
                rel,
                "Créer un nouveau dossier dans le projet actif ?",
                "Create a new folder in the active project?"))
            {
                return;
            }
            if (await WorkspaceService.CreateFolderAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, rel))
            {
                NewEntryPathBox.Text = string.Empty;
                await RefreshFilesListAsync();
                WorkspaceStatusText.Text = Loc("Dossier créé : ", "Folder created: ") + rel;
            }
        }

        private async void OnOpenSelectedFileClick(object sender, RoutedEventArgs e)
        {
            WorkspaceFileEntry entry = FileExplorerList.SelectedItem as WorkspaceFileEntry;
            if (entry == null || entry.IsDirectory) return;
            await OpenFileInEditorAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, entry.RelativePath, true);
        }

        private async void OnFileExplorerDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            WorkspaceFileEntry entry = FileExplorerList.SelectedItem as WorkspaceFileEntry;
            if (entry == null || entry.IsDirectory) return;
            await OpenFileInEditorAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, entry.RelativePath, true);
        }

        private async void OnToggleFavoriteClick(object sender, RoutedEventArgs e)
        {
            WorkspaceFileEntry entry = FileExplorerList.SelectedItem as WorkspaceFileEntry;
            if (entry == null) return;
            bool fav = await WorkspaceService.ToggleFavoriteAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, entry.RelativePath);
            await RefreshFilesListAsync();
            WorkspaceStatusText.Text = fav ? "★ Favori ajouté" : "Favori retiré";
        }

        private async void OnRenameMoveEntryClick(object sender, RoutedEventArgs e)
        {
            WorkspaceFileEntry entry = FileExplorerList.SelectedItem as WorkspaceFileEntry;
            string dest = NewEntryPathBox.Text;
            if (entry == null || string.IsNullOrWhiteSpace(dest))
            {
                WorkspaceStatusText.Text = Loc("Sélectionnez un élément et indiquez le nouveau chemin.", "Select an item and type the new path.");
                return;
            }
            if (!await EnsurePermissionAsync(
                "modify_file",
                entry.RelativePath + " -> " + dest,
                "Renommer ou déplacer cet élément ?",
                "Rename or move this item?"))
            {
                return;
            }
            WorkspaceOpResult res = await WorkspaceService.MoveOrRenameEntryAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, entry.RelativePath, dest);
            WorkspaceStatusText.Text = res.Message;
            if (res.Ok)
            {
                NewEntryPathBox.Text = string.Empty;
                await RefreshFilesListAsync();
                await RefreshCheckpointsListAsync();
            }
        }

        private async void OnDeleteSelectedEntryClick(object sender, RoutedEventArgs e)
        {
            WorkspaceFileEntry entry = FileExplorerList.SelectedItem as WorkspaceFileEntry;
            if (entry == null) return;
            if (!await EnsurePermissionAsync(
                "delete_file",
                entry.RelativePath,
                "Supprimer cet élément ? (un checkpoint SHA-256 sera créé pour les fichiers)",
                "Delete this item? (a SHA-256 checkpoint will be created for files)"))
            {
                return;
            }
            if (await WorkspaceService.DeleteEntryAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, entry.RelativePath))
            {
                await RefreshFilesListAsync();
                await RefreshCheckpointsListAsync();
                await RefreshTelemetryStripAsync();
                WorkspaceStatusText.Text = Loc("Supprimé : ", "Deleted: ") + entry.RelativePath;
            }
        }

        private async void OnSearchProjectClick(object sender, RoutedEventArgs e)
        {
            List<string> hits = await WorkspaceService.SearchProjectAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, SearchQueryBox.Text);
            SearchResultText.Text = hits.Count == 0
                ? Loc("Aucun résultat.", "No matches.")
                : string.Join("\n", hits.Take(12));
        }

        private async void OnExportZipClick(object sender, RoutedEventArgs e)
        {
            BeginBusy("Export ZIP…");
            try
            {
                string msg = await PortabilityService.ExportProjectAsZipAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
                WorkspaceStatusText.Text = msg;
                await ActivityService.RecordAsync("backup", "ok", "Export ZIP", msg, "projects");
            }
            finally
            {
                EndBusy();
            }
        }

        private async void OnImportZipClick(object sender, RoutedEventArgs e)
        {
            BeginBusy("Import ZIP…");
            try
            {
                string msg = await PortabilityService.ImportLatestExportOrUsbZipAsync(_settings.ActiveWorkspaceId);
                WorkspaceStatusText.Text = msg;
                await RefreshWorkspaceListsAsync();
                await RefreshTelemetryStripAsync();
                await ActivityService.RecordAsync("backup", "info", "Import ZIP", msg, "projects");
            }
            finally
            {
                EndBusy();
            }
        }

        private async void OnDiffCheckpointClick(object sender, RoutedEventArgs e)
        {
            CheckpointInfo ck = CheckpointListView.SelectedItem as CheckpointInfo;
            if (ck == null) return;
            string oldText = await WorkspaceService.ReadCheckpointContentAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, ck.Id);
            if (oldText == null)
            {
                DiffCodeExtractor.RenderColorizedUnifiedDiff(DiffViewerRich, "- Erreur : intégrité SHA-256 invalide ou blob absent.");
                return;
            }
            string currentText = (await WorkspaceService.ReadFileAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, ck.RelativePath)) ?? string.Empty;
            DiffComputeResult diff = XenonCoreBridge.ComputeDiff(oldText, currentText, 3);
            if (diff.Ok)
            {
                string header = string.Format("@@ +{0} -{1} (={2}) @@\n", diff.Added, diff.Removed, diff.Unchanged);
                DiffCodeExtractor.RenderColorizedUnifiedDiff(DiffViewerRich, header + diff.Unified);
            }
        }

        private async void OnRestoreCheckpointClick(object sender, RoutedEventArgs e)
        {
            CheckpointInfo ck = CheckpointListView.SelectedItem as CheckpointInfo;
            if (ck == null) return;
            WorkspaceOpResult res = await WorkspaceService.RestoreCheckpointAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, ck.Id);
            WorkspaceStatusText.Text = res.Message;
            if (res.Ok)
            {
                await RefreshCheckpointsListAsync();
                await RefreshTelemetryStripAsync();
                await ActivityService.RecordAsync("backup", "ok", "Checkpoint restauré", res.Message, "projects");
                if (_activeTab != null && string.Equals(_activeTab.RelativePath, ck.RelativePath, StringComparison.OrdinalIgnoreCase))
                {
                    await OpenFileInEditorAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName, ck.RelativePath, false);
                }
            }
        }

    }

}


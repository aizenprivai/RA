using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using XenonStudio.Xbox.Models;
using XenonStudio.Xbox.Services;

namespace XenonStudio.Xbox
{
    public sealed partial class MainPage : Page
    {
        // ---- Lightweight Contextual Project Switcher ----

        private void ApplyActiveWorkspaceHeader()
        {
            ActiveProjectHeader.Text = string.IsNullOrWhiteSpace(_settings.ActiveProjectName)
                ? "RA-Starter"
                : _settings.ActiveProjectName;
        }

        private async void OnActiveProjectHeaderClick(object sender, RoutedEventArgs e)
        {
            List<ProjectInfo> projects = await WorkspaceService.ListProjectsAsync(_settings.ActiveWorkspaceId);
            _suppressProjectPickerChanged = true;
            try
            {
                ProjectPickerList.ItemsSource = projects;
                ProjectPickerList.SelectedItem = projects.FirstOrDefault(
                    p => string.Equals(p.Name, _settings.ActiveProjectName, StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                _suppressProjectPickerChanged = false;
            }
            OpenOverlay(ProjectPickerOverlay, ProjectPickerList, ProjectPickerCard);
        }

        private async void OnProjectPickerSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressProjectPickerChanged) return;
            ProjectInfo picked = ProjectPickerList.SelectedItem as ProjectInfo;
            if (picked == null) return;

            _settings.ActiveProjectName = picked.Name;
            _terminalCwd = "/workspaces/" + _settings.ActiveWorkspaceId + "/" + _settings.ActiveProjectName;
            TerminalCwdText.Text = _terminalCwd;
            ApplyActiveWorkspaceHeader();
            await RefreshProjectFilesCacheAsync();
            await RefreshProjectsConversationsSidebarAsync();
            await SettingsService.SaveAsync(_settings);
            CloseOverlays();
            SetHorizonState("ok", Loc("Projet actif : ", "Active project: ") + picked.Name);
        }

        private async void OnCreateProjectQuickClick(object sender, RoutedEventArgs e)
        {
            string name = (NewProjectNameBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(name)) return;

            if (!await EnsurePermissionAsync(
                "create_file",
                _settings.ActiveWorkspaceId + "/" + name,
                "Créer un nouveau projet dans le workspace local ?",
                "Create a new project in the local workspace?"))
            {
                return;
            }

            bool created = await WorkspaceService.CreateProjectFromTemplateAsync(_settings.ActiveWorkspaceId, name, "Starter");
            if (created)
            {
                NewProjectNameBox.Text = string.Empty;
                _settings.ActiveProjectName = name;
                _terminalCwd = "/workspaces/" + _settings.ActiveWorkspaceId + "/" + name;
                TerminalCwdText.Text = _terminalCwd;
                ApplyActiveWorkspaceHeader();
                await RefreshProjectFilesCacheAsync();
                await SettingsService.SaveAsync(_settings);
                CloseOverlays();
                SetHorizonState("ok", Loc("Projet créé : ", "Project created: ") + name);
            }
            else
            {
                SetHorizonState("warn", Loc("Impossible de créer le projet.", "Could not create project."));
            }
        }

        private async void OnExportZipClick(object sender, RoutedEventArgs e)
        {
            BeginBusy(Loc("Export ZIP…", "Exporting ZIP…"));
            try
            {
                string msg = await PortabilityService.ExportProjectAsZipAsync(_settings.ActiveWorkspaceId, _settings.ActiveProjectName);
                SetHorizonState("ok", msg);
                CloseOverlays();
            }
            finally
            {
                EndBusy();
            }
        }
    }
}

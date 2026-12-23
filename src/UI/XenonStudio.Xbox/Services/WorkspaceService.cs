using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;
using Windows.Storage.FileProperties;
using XenonStudio.Xbox.Interop;
using XenonStudio.Xbox.Models;

namespace XenonStudio.Xbox.Services
{
    /// <summary>
    /// Real LocalFolder workspace, project, file CRUD, search, and checkpoint manager.
    /// Respects the Xbox UWP AppContainer sandbox (no broadFileSystemAccess).
    /// </summary>
    public static class WorkspaceService
    {
        private const string WorkspacesRootName = "workspaces";
        private const string CheckpointsRootName = "checkpoints";
        private const string RecoveryRootName = "recovery";

        public static string SanitizeSegment(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }
            string trimmed = raw.Trim();
            if (trimmed.Contains("..") || trimmed.Contains("/") || trimmed.Contains("\\"))
            {
                return string.Empty;
            }
            char[] invalid = System.IO.Path.GetInvalidFileNameChars();
            string cleaned = new string(trimmed.Where(c => !invalid.Contains(c)).ToArray());
            return cleaned.Trim();
        }

        private static async Task<StorageFolder> GetWorkspacesRootAsync()
        {
            return await ApplicationData.Current.LocalFolder.CreateFolderAsync(
                WorkspacesRootName,
                CreationCollisionOption.OpenIfExists);
        }

        private static async Task<StorageFolder> GetCheckpointsRootAsync()
        {
            return await ApplicationData.Current.LocalFolder.CreateFolderAsync(
                CheckpointsRootName,
                CreationCollisionOption.OpenIfExists);
        }

        private static async Task<StorageFolder> GetRecoveryRootAsync()
        {
            return await ApplicationData.Current.LocalFolder.CreateFolderAsync(
                RecoveryRootName,
                CreationCollisionOption.OpenIfExists);
        }

        public static async Task EnsureDefaultWorkspaceAsync()
        {
            List<WorkspaceInfo> existing = await ListWorkspacesAsync();
            if (existing.Count == 0)
            {
                await CreateWorkspaceAsync("default");
            }
            List<ProjectInfo> projects = await ListProjectsAsync("default");
            if (projects.Count == 0)
            {
                await CreateProjectFromTemplateAsync("default", "XENON-Starter", "rust-crate");
            }
        }

        public static async Task<List<WorkspaceInfo>> ListWorkspacesAsync()
        {
            List<WorkspaceInfo> result = new List<WorkspaceInfo>();
            StorageFolder root = await GetWorkspacesRootAsync();
            IReadOnlyList<StorageFolder> folders = await root.GetFoldersAsync();
            for (int i = 0; i < folders.Count; i++)
            {
                StorageFolder ws = folders[i];
                IReadOnlyList<StorageFolder> projs = await ws.GetFoldersAsync();
                result.Add(new WorkspaceInfo
                {
                    Id = ws.Name,
                    DisplayName = ws.Name,
                    ProjectCount = projs.Count
                });
            }
            return result.OrderBy(w => w.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static async Task<bool> CreateWorkspaceAsync(string name)
        {
            string safe = SanitizeSegment(name);
            if (string.IsNullOrEmpty(safe))
            {
                return false;
            }
            StorageFolder root = await GetWorkspacesRootAsync();
            await root.CreateFolderAsync(safe, CreationCollisionOption.OpenIfExists);
            return true;
        }

        public static async Task<bool> DeleteWorkspaceAsync(string workspaceId)
        {
            string safe = SanitizeSegment(workspaceId);
            if (string.IsNullOrEmpty(safe))
            {
                return false;
            }
            StorageFolder root = await GetWorkspacesRootAsync();
            IStorageItem item = await root.TryGetItemAsync(safe);
            StorageFolder folder = item as StorageFolder;
            if (folder == null)
            {
                return false;
            }
            await folder.DeleteAsync(StorageDeleteOption.Default);
            return true;
        }

        public static async Task<StorageFolder> GetProjectFolderAsync(string workspaceId, string projectName, bool create)
        {
            string safeWs = SanitizeSegment(workspaceId);
            string safeProj = SanitizeSegment(projectName);
            if (string.IsNullOrEmpty(safeWs) || string.IsNullOrEmpty(safeProj))
            {
                return null;
            }
            StorageFolder root = await GetWorkspacesRootAsync();
            StorageFolder wsFolder = await root.CreateFolderAsync(safeWs, CreationCollisionOption.OpenIfExists);
            if (create)
            {
                return await wsFolder.CreateFolderAsync(safeProj, CreationCollisionOption.OpenIfExists);
            }
            IStorageItem item = await wsFolder.TryGetItemAsync(safeProj);
            return item as StorageFolder;
        }

        public static async Task<List<ProjectInfo>> ListProjectsAsync(string workspaceId)
        {
            List<ProjectInfo> result = new List<ProjectInfo>();
            string safeWs = SanitizeSegment(workspaceId);
            if (string.IsNullOrEmpty(safeWs))
            {
                return result;
            }
            StorageFolder root = await GetWorkspacesRootAsync();
            IStorageItem item = await root.TryGetItemAsync(safeWs);
            StorageFolder wsFolder = item as StorageFolder;
            if (wsFolder == null)
            {
                return result;
            }
            IReadOnlyList<StorageFolder> folders = await wsFolder.GetFoldersAsync();
            for (int i = 0; i < folders.Count; i++)
            {
                List<WorkspaceFileEntry> files = await CollectEntriesRecursiveAsync(folders[i], string.Empty);
                int fileCount = files.Count(f => !f.IsDirectory);
                result.Add(new ProjectInfo
                {
                    Name = folders[i].Name,
                    WorkspaceId = safeWs,
                    FileCount = fileCount
                });
            }
            return result.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static async Task<bool> CreateProjectFromTemplateAsync(string workspaceId, string projectName, string templateId)
        {
            string safeProj = SanitizeSegment(projectName);
            if (string.IsNullOrEmpty(safeProj))
            {
                return false;
            }
            StorageFolder projFolder = await GetProjectFolderAsync(workspaceId, safeProj, true);
            if (projFolder == null)
            {
                return false;
            }

            List<TemplateFileItem> files = XenonCoreBridge.GenerateTemplate(templateId, safeProj);
            if (files.Count == 0)
            {
                // Fallback if native Rust DLL is unavailable.
                files.Add(new TemplateFileItem
                {
                    RelativePath = "README.md",
                    Content = "# " + safeProj + "\n\nCreated in XENON Studio.\n"
                });
            }

            for (int i = 0; i < files.Count; i++)
            {
                await WriteFileAsync(workspaceId, safeProj, files[i].RelativePath, files[i].Content, false);
            }
            return true;
        }

        public static async Task<List<WorkspaceFileEntry>> ListProjectFilesAsync(string workspaceId, string projectName)
        {
            StorageFolder proj = await GetProjectFolderAsync(workspaceId, projectName, false);
            if (proj == null)
            {
                return new List<WorkspaceFileEntry>();
            }
            List<WorkspaceFileEntry> entries = await CollectEntriesRecursiveAsync(proj, string.Empty);
            return entries
                .OrderByDescending(e => e.IsDirectory)
                .ThenBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static async Task<List<WorkspaceFileEntry>> CollectEntriesRecursiveAsync(StorageFolder folder, string prefix)
        {
            List<WorkspaceFileEntry> list = new List<WorkspaceFileEntry>();
            IReadOnlyList<IStorageItem> items = await folder.GetItemsAsync();
            for (int i = 0; i < items.Count; i++)
            {
                IStorageItem item = items[i];
                string rel = string.IsNullOrEmpty(prefix) ? item.Name : prefix + "/" + item.Name;
                StorageFolder sub = item as StorageFolder;
                if (sub != null)
                {
                    list.Add(new WorkspaceFileEntry
                    {
                        RelativePath = rel,
                        IsDirectory = true,
                        SizeBytes = 0
                    });
                    List<WorkspaceFileEntry> nested = await CollectEntriesRecursiveAsync(sub, rel);
                    list.AddRange(nested);
                }
                else
                {
                    StorageFile file = item as StorageFile;
                    if (file != null)
                    {
                        BasicProperties props = await file.GetBasicPropertiesAsync();
                        list.Add(new WorkspaceFileEntry
                        {
                            RelativePath = rel,
                            IsDirectory = false,
                            SizeBytes = props.Size
                        });
                    }
                }
            }
            return list;
        }

        public static async Task<string> ReadFileAsync(string workspaceId, string projectName, string relativePath)
        {
            StorageFile file = await GetFileByRelativePathAsync(workspaceId, projectName, relativePath, false);
            if (file == null)
            {
                return null;
            }
            return await FileIO.ReadTextAsync(file);
        }

        public static async Task<bool> WriteFileAsync(
            string workspaceId,
            string projectName,
            string relativePath,
            string content,
            bool createCheckpoint)
        {
            if (createCheckpoint)
            {
                await CreateCheckpointAsync(workspaceId, projectName, relativePath);
            }
            StorageFolder parent = await GetParentFolderForRelativePathAsync(workspaceId, projectName, relativePath, true);
            string safeFile = GetSafeLeafFileName(relativePath);
            if (parent == null || string.IsNullOrEmpty(safeFile))
            {
                return false;
            }

            string tmpName = safeFile + ".xenon.tmp";
            StorageFile tmpFile = null;
            try
            {
                // Atomic sibling temp-file write prevents truncating live user files on interruption.
                tmpFile = await parent.CreateFileAsync(tmpName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(tmpFile, content ?? string.Empty);
                await tmpFile.RenameAsync(safeFile, NameCollisionOption.ReplaceExisting);
                return true;
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("WorkspaceService.WriteFile", ex.Message);
                if (tmpFile != null)
                {
                    try
                    {
                        await tmpFile.DeleteAsync(StorageDeleteOption.Default);
                    }
                    catch
                    {
                        // Safe cleanup ignore.
                    }
                }
                return false;
            }
        }

        public static async Task SaveRecoveryDraftAsync(
            string workspaceId,
            string projectName,
            string relativePath,
            string content)
        {
            if (string.IsNullOrWhiteSpace(workspaceId) ||
                string.IsNullOrWhiteSpace(projectName) ||
                string.IsNullOrWhiteSpace(relativePath))
            {
                return;
            }
            try
            {
                StorageFolder root = await GetRecoveryRootAsync();
                string key = BuildRecoveryKey(workspaceId, projectName, relativePath);
                JsonObject obj = new JsonObject();
                obj.SetNamedValue("workspace_id", JsonValue.CreateStringValue(workspaceId));
                obj.SetNamedValue("project_name", JsonValue.CreateStringValue(projectName));
                obj.SetNamedValue("relative_path", JsonValue.CreateStringValue(relativePath));
                obj.SetNamedValue("content", JsonValue.CreateStringValue(content ?? string.Empty));
                obj.SetNamedValue("saved_at_utc", JsonValue.CreateStringValue(DateTimeOffset.UtcNow.ToString("O")));

                StorageFile tmpFile = await root.CreateFileAsync(key + ".tmp", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(tmpFile, obj.Stringify());
                await tmpFile.RenameAsync(key + ".json", NameCollisionOption.ReplaceExisting);
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("WorkspaceService.SaveDraft", ex.Message);
            }
        }

        public static async Task ClearRecoveryDraftAsync(string workspaceId, string projectName, string relativePath)
        {
            try
            {
                StorageFolder root = await GetRecoveryRootAsync();
                string key = BuildRecoveryKey(workspaceId, projectName, relativePath);
                IStorageItem item = await root.TryGetItemAsync(key + ".json");
                StorageFile file = item as StorageFile;
                if (file != null)
                {
                    await file.DeleteAsync(StorageDeleteOption.Default);
                }
            }
            catch
            {
                // Safe ignore.
            }
        }

        public static async Task<List<RecoveryDraftInfo>> ListRecoveryDraftsAsync()
        {
            List<RecoveryDraftInfo> drafts = new List<RecoveryDraftInfo>();
            try
            {
                StorageFolder root = await GetRecoveryRootAsync();
                IReadOnlyList<StorageFile> files = await root.GetFilesAsync();
                for (int i = 0; i < files.Count; i++)
                {
                    if (!files[i].Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    string raw = await FileIO.ReadTextAsync(files[i]);
                    JsonObject obj;
                    if (!JsonObject.TryParse(raw, out obj))
                    {
                        continue;
                    }
                    drafts.Add(new RecoveryDraftInfo
                    {
                        WorkspaceId = obj.GetNamedString("workspace_id", string.Empty),
                        ProjectName = obj.GetNamedString("project_name", string.Empty),
                        RelativePath = obj.GetNamedString("relative_path", string.Empty),
                        Content = obj.GetNamedString("content", string.Empty),
                        SavedAtUtc = obj.GetNamedString("saved_at_utc", string.Empty)
                    });
                }
            }
            catch
            {
                // Never block startup on recovery scan.
            }
            return drafts;
        }

        public static async Task ClearAllRecoveryDraftsAsync()
        {
            try
            {
                StorageFolder root = await GetRecoveryRootAsync();
                IReadOnlyList<StorageFile> files = await root.GetFilesAsync();
                for (int i = 0; i < files.Count; i++)
                {
                    await files[i].DeleteAsync(StorageDeleteOption.Default);
                }
            }
            catch
            {
                // Safe ignore.
            }
        }

        private static string BuildRecoveryKey(string workspaceId, string projectName, string relativePath)
        {
            string raw = (workspaceId + "__" + projectName + "__" + relativePath)
                .Replace('/', '_')
                .Replace('\\', '_')
                .Replace(':', '_')
                .Replace(' ', '_');
            string safe = SanitizeSegment(raw);
            return string.IsNullOrEmpty(safe) ? "draft" : safe;
        }

        public static async Task<bool> CreateFolderAsync(string workspaceId, string projectName, string relativePath)
        {
            StorageFolder proj = await GetProjectFolderAsync(workspaceId, projectName, false);
            if (proj == null || string.IsNullOrWhiteSpace(relativePath))
            {
                return false;
            }
            string[] parts = relativePath.Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            StorageFolder current = proj;
            for (int i = 0; i < parts.Length; i++)
            {
                string safe = SanitizeSegment(parts[i]);
                if (string.IsNullOrEmpty(safe))
                {
                    return false;
                }
                current = await current.CreateFolderAsync(safe, CreationCollisionOption.OpenIfExists);
            }
            return true;
        }

        public static async Task<bool> DeleteEntryAsync(string workspaceId, string projectName, string relativePath)
        {
            StorageFolder proj = await GetProjectFolderAsync(workspaceId, projectName, false);
            if (proj == null || string.IsNullOrWhiteSpace(relativePath))
            {
                return false;
            }
            StorageFile existingFile = await GetFileByRelativePathAsync(workspaceId, projectName, relativePath, false);
            if (existingFile != null)
            {
                await CreateCheckpointAsync(workspaceId, projectName, relativePath);
                await existingFile.DeleteAsync(StorageDeleteOption.Default);
                return true;
            }
            string winPath = relativePath.Replace('/', '\\');
            IStorageItem item = await proj.TryGetItemAsync(winPath);
            StorageFolder folder = item as StorageFolder;
            if (folder != null)
            {
                await folder.DeleteAsync(StorageDeleteOption.Default);
                return true;
            }
            return false;
        }

        public static async Task<List<string>> SearchProjectAsync(string workspaceId, string projectName, string query)
        {
            List<string> matches = new List<string>();
            if (string.IsNullOrWhiteSpace(query))
            {
                return matches;
            }
            string q = query.Trim();
            List<WorkspaceFileEntry> files = await ListProjectFilesAsync(workspaceId, projectName);
            for (int i = 0; i < files.Count; i++)
            {
                WorkspaceFileEntry entry = files[i];
                if (entry.RelativePath.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    matches.Add("[path] " + entry.RelativePath);
                }
                if (!entry.IsDirectory && entry.SizeBytes < 262144)
                {
                    string text = await ReadFileAsync(workspaceId, projectName, entry.RelativePath);
                    if (!string.IsNullOrEmpty(text) && text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        matches.Add("[text] " + entry.RelativePath);
                    }
                }
            }
            return matches.Distinct().ToList();
        }

        public static async Task CreateCheckpointAsync(string workspaceId, string projectName, string relativePath)
        {
            try
            {
                StorageFile source = await GetFileByRelativePathAsync(workspaceId, projectName, relativePath, false);
                if (source == null)
                {
                    return;
                }
                StorageFolder root = await GetCheckpointsRootAsync();
                string safeProj = SanitizeSegment(projectName);
                if (string.IsNullOrEmpty(safeProj))
                {
                    safeProj = "default";
                }
                StorageFolder projCk = await root.CreateFolderAsync(safeProj, CreationCollisionOption.OpenIfExists);
                string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd_HHmmss_fff");
                string flatName = relativePath.Replace('/', '_').Replace('\\', '_');
                await source.CopyAsync(projCk, stamp + "_" + flatName, NameCollisionOption.ReplaceExisting);
            }
            catch
            {
                // Checkpoint failure must not block user recovery/diagnostics.
            }
        }

        public static async Task<int> CountCheckpointsAsync(string projectName)
        {
            try
            {
                string safeProj = SanitizeSegment(projectName);
                if (string.IsNullOrEmpty(safeProj))
                {
                    return 0;
                }
                StorageFolder root = await GetCheckpointsRootAsync();
                IStorageItem item = await root.TryGetItemAsync(safeProj);
                StorageFolder projCk = item as StorageFolder;
                if (projCk == null)
                {
                    return 0;
                }
                IReadOnlyList<StorageFile> files = await projCk.GetFilesAsync();
                return files.Count;
            }
            catch
            {
                return 0;
            }
        }

        public static async Task<string> BuildTerminalStateJsonAsync(string workspaceId, string projectName, string cwd)
        {
            JsonObject state = new JsonObject();
            string safeCwd = string.IsNullOrWhiteSpace(cwd) ? "/workspaces/" + workspaceId + "/" + projectName : cwd;
            state.SetNamedValue("cwd", JsonValue.CreateStringValue(safeCwd));
            state.SetNamedValue("project_name", JsonValue.CreateStringValue(projectName ?? "none"));
            state.SetNamedValue("branch", JsonValue.CreateStringValue("main"));

            JsonArray entriesArr = new JsonArray();
            List<WorkspaceFileEntry> entries = await ListProjectFilesAsync(workspaceId, projectName);
            for (int i = 0; i < entries.Count; i++)
            {
                WorkspaceFileEntry e = entries[i];
                JsonObject obj = new JsonObject();
                obj.SetNamedValue("path", JsonValue.CreateStringValue(e.RelativePath));
                obj.SetNamedValue("is_dir", JsonValue.CreateBooleanValue(e.IsDirectory));
                string content = string.Empty;
                if (!e.IsDirectory && e.SizeBytes < 65536)
                {
                    content = (await ReadFileAsync(workspaceId, projectName, e.RelativePath)) ?? string.Empty;
                }
                obj.SetNamedValue("content", JsonValue.CreateStringValue(content));
                entriesArr.Add(obj);
            }
            state.SetNamedValue("entries", entriesArr);
            return state.Stringify();
        }

        private static string GetSafeLeafFileName(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                return string.Empty;
            }
            string[] parts = relativePath.Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                return string.Empty;
            }
            return SanitizeSegment(parts[parts.Length - 1]);
        }

        private static async Task<StorageFolder> GetParentFolderForRelativePathAsync(
            string workspaceId,
            string projectName,
            string relativePath,
            bool create)
        {
            StorageFolder proj = await GetProjectFolderAsync(workspaceId, projectName, create);
            if (proj == null || string.IsNullOrWhiteSpace(relativePath))
            {
                return null;
            }
            string[] parts = relativePath.Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                return null;
            }
            StorageFolder current = proj;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                string safeDir = SanitizeSegment(parts[i]);
                if (string.IsNullOrEmpty(safeDir))
                {
                    return null;
                }
                if (create)
                {
                    current = await current.CreateFolderAsync(safeDir, CreationCollisionOption.OpenIfExists);
                }
                else
                {
                    IStorageItem next = await current.TryGetItemAsync(safeDir);
                    current = next as StorageFolder;
                    if (current == null)
                    {
                        return null;
                    }
                }
            }
            return current;
        }

        private static async Task<StorageFile> GetFileByRelativePathAsync(
            string workspaceId,
            string projectName,
            string relativePath,
            bool create)
        {
            StorageFolder parent = await GetParentFolderForRelativePathAsync(workspaceId, projectName, relativePath, create);
            string safeFile = GetSafeLeafFileName(relativePath);
            if (parent == null || string.IsNullOrEmpty(safeFile))
            {
                return null;
            }
            if (create)
            {
                return await parent.CreateFileAsync(safeFile, CreationCollisionOption.OpenIfExists);
            }
            IStorageItem item = await parent.TryGetItemAsync(safeFile);
            return item as StorageFile;
        }
    }
}

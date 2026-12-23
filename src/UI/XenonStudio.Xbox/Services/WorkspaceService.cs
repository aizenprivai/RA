using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;
using XenonStudio.Xbox.Interop;
using XenonStudio.Xbox.Models;

namespace XenonStudio.Xbox.Services
{
    /// <summary>
    /// Real LocalFolder workspace, project, file CRUD, move/rename, favorites/recents,
    /// SHA-256 verified checkpoint history &amp; restore, and orchestration snapshot storage.
    /// Respects the Xbox UWP AppContainer sandbox (no broadFileSystemAccess).
    /// </summary>
    public static class WorkspaceService
    {
        private const string WorkspacesRootName = "workspaces";
        private const string CheckpointsRootName = "checkpoints";
        private const string RecoveryRootName = "recovery";
        private const string MetaFileName = "workspace_meta.json";
        private const string MetaBackupFileName = "workspace_meta.json.bak";
        private const string MetaTempFileName = "workspace_meta.json.tmp";
        private const string OrchestrationFileName = "xenon_orchestration.json";
        private const string OrchestrationBackupFileName = "xenon_orchestration.json.bak";
        private const string OrchestrationTempFileName = "xenon_orchestration.json.tmp";
        private const int MaxCheckpointsPerProject = 50;
        private const int MaxRecentFiles = 30;

        private static readonly SemaphoreSlim MetaLock = new SemaphoreSlim(1, 1);
        private static readonly SemaphoreSlim CheckpointLock = new SemaphoreSlim(1, 1);
        private static readonly SemaphoreSlim OrchestrationLock = new SemaphoreSlim(1, 1);

        public static string SanitizeSegment(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }
            string trimmed = raw.Trim();
            if (trimmed.Contains("..") || trimmed.Contains("/") || trimmed.Contains("\\") || trimmed.Contains(":"))
            {
                return string.Empty;
            }
            char[] invalid = System.IO.Path.GetInvalidFileNameChars();
            string cleaned = new string(trimmed.Where(c => !invalid.Contains(c)).ToArray());
            return cleaned.Trim();
        }

        public static string NormalizeRelativePath(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }
            string normalized = raw.Trim().Replace('\\', '/').Trim('/');
            if (string.IsNullOrEmpty(normalized))
            {
                return string.Empty;
            }
            string[] parts = normalized.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            List<string> safeParts = new List<string>();
            for (int i = 0; i < parts.Length; i++)
            {
                string seg = SanitizeSegment(parts[i]);
                if (string.IsNullOrEmpty(seg) || seg == ".")
                {
                    return string.Empty;
                }
                safeParts.Add(seg);
            }
            return string.Join("/", safeParts);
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
                List<WorkspaceFileEntry> files = await CollectEntriesRecursiveAsync(folders[i], string.Empty, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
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

        public static async Task<bool> DeleteProjectAsync(string workspaceId, string projectName)
        {
            StorageFolder proj = await GetProjectFolderAsync(workspaceId, projectName, false);
            if (proj == null)
            {
                return false;
            }
            try
            {
                await proj.DeleteAsync(StorageDeleteOption.Default);
                await RemoveMetaForProjectAsync(workspaceId, projectName);
                return true;
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("WorkspaceService.DeleteProject", ex.Message);
                return false;
            }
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
                files.Add(new TemplateFileItem
                {
                    RelativePath = "README.md",
                    Content = "# " + safeProj + "\n\nCréé dans XENON Studio.\n"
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
            HashSet<string> favSet = await GetFavoritePathSetAsync(workspaceId, projectName);
            List<WorkspaceFileEntry> entries = await CollectEntriesRecursiveAsync(proj, string.Empty, favSet);
            return entries
                .OrderByDescending(e => e.IsFavorite)
                .ThenByDescending(e => e.IsDirectory)
                .ThenBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static async Task<List<WorkspaceFileEntry>> CollectEntriesRecursiveAsync(
            StorageFolder folder,
            string prefix,
            HashSet<string> favorites)
        {
            List<WorkspaceFileEntry> list = new List<WorkspaceFileEntry>();
            IReadOnlyList<IStorageItem> items = await folder.GetItemsAsync();
            for (int i = 0; i < items.Count; i++)
            {
                IStorageItem item = items[i];
                if (item.Name.EndsWith(".xenon.tmp", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string rel = string.IsNullOrEmpty(prefix) ? item.Name : prefix + "/" + item.Name;
                StorageFolder sub = item as StorageFolder;
                if (sub != null)
                {
                    list.Add(new WorkspaceFileEntry
                    {
                        RelativePath = rel,
                        IsDirectory = true,
                        SizeBytes = 0,
                        IsFavorite = favorites.Contains(rel)
                    });
                    List<WorkspaceFileEntry> nested = await CollectEntriesRecursiveAsync(sub, rel, favorites);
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
                            SizeBytes = props.Size,
                            IsFavorite = favorites.Contains(rel)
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
            string norm = NormalizeRelativePath(relativePath);
            if (string.IsNullOrEmpty(norm))
            {
                return false;
            }
            if (createCheckpoint)
            {
                await CreateCheckpointAsync(workspaceId, projectName, norm);
            }
            StorageFolder parent = await GetParentFolderForRelativePathAsync(workspaceId, projectName, norm, true);
            string safeFile = GetSafeLeafFileName(norm);
            if (parent == null || string.IsNullOrEmpty(safeFile))
            {
                return false;
            }

            string tmpName = safeFile + ".xenon.tmp";
            StorageFile tmpFile = null;
            try
            {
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

        public static async Task<WorkspaceOpResult> MoveOrRenameEntryAsync(
            string workspaceId,
            string projectName,
            string oldRelativePath,
            string newRelativePath)
        {
            string oldNorm = NormalizeRelativePath(oldRelativePath);
            string newNorm = NormalizeRelativePath(newRelativePath);
            if (string.IsNullOrEmpty(oldNorm) || string.IsNullOrEmpty(newNorm))
            {
                return new WorkspaceOpResult { Ok = false, Message = "Chemin invalide ou interdit." };
            }
            if (string.Equals(oldNorm, newNorm, StringComparison.OrdinalIgnoreCase))
            {
                return new WorkspaceOpResult { Ok = true, Message = "Chemin inchangé.", NewRelativePath = newNorm };
            }

            StorageFolder proj = await GetProjectFolderAsync(workspaceId, projectName, false);
            if (proj == null)
            {
                return new WorkspaceOpResult { Ok = false, Message = "Projet introuvable." };
            }

            try
            {
                // Check destination does not already exist
                IStorageItem destExisting = await TryGetEntryAsync(proj, newNorm);
                if (destExisting != null)
                {
                    return new WorkspaceOpResult { Ok = false, Message = "La destination existe déjà : " + newNorm };
                }

                IStorageItem srcItem = await TryGetEntryAsync(proj, oldNorm);
                if (srcItem == null)
                {
                    return new WorkspaceOpResult { Ok = false, Message = "Source introuvable : " + oldNorm };
                }

                StorageFile srcFile = srcItem as StorageFile;
                if (srcFile != null)
                {
                    string safetyCk = await CreateCheckpointAsync(workspaceId, projectName, oldNorm);
                    StorageFolder destParent = await GetParentFolderForRelativePathAsync(workspaceId, projectName, newNorm, true);
                    string newLeaf = GetSafeLeafFileName(newNorm);
                    await srcFile.MoveAsync(destParent, newLeaf, NameCollisionOption.FailIfExists);
                    await UpdateMetaPathAsync(workspaceId, projectName, oldNorm, newNorm, false);
                    return new WorkspaceOpResult
                    {
                        Ok = true,
                        Message = "Déplacé : " + oldNorm + " → " + newNorm,
                        NewRelativePath = newNorm,
                        SafetyCheckpointId = safetyCk
                    };
                }

                StorageFolder srcFolder = srcItem as StorageFolder;
                if (srcFolder != null)
                {
                    if (newNorm.StartsWith(oldNorm + "/", StringComparison.OrdinalIgnoreCase))
                    {
                        return new WorkspaceOpResult { Ok = false, Message = "Impossible de déplacer un dossier dans lui-même." };
                    }

                    // WinRT StorageFolder has no MoveAsync: copy recursively, verify file count, then delete source.
                    StorageFolder destFolder = await CreateFolderRecursiveAsync(proj, newNorm);
                    int srcCount = await CopyFolderRecursiveAsync(srcFolder, destFolder);
                    int dstCount = await CountFilesRecursiveAsync(destFolder);
                    if (dstCount < srcCount)
                    {
                        return new WorkspaceOpResult { Ok = false, Message = "Échec de vérification après copie du dossier." };
                    }
                    await srcFolder.DeleteAsync(StorageDeleteOption.Default);
                    await UpdateMetaPathAsync(workspaceId, projectName, oldNorm, newNorm, true);
                    return new WorkspaceOpResult
                    {
                        Ok = true,
                        Message = "Dossier déplacé (" + srcCount + " fichier(s)) : " + oldNorm + " → " + newNorm,
                        NewRelativePath = newNorm
                    };
                }

                return new WorkspaceOpResult { Ok = false, Message = "Type d'élément non pris en charge." };
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("WorkspaceService.MoveOrRename", ex.Message);
                return new WorkspaceOpResult { Ok = false, Message = "Erreur : " + ex.Message };
            }
        }

        private static async Task<IStorageItem> TryGetEntryAsync(StorageFolder proj, string relativePath)
        {
            string winPath = relativePath.Replace('/', '\\');
            return await proj.TryGetItemAsync(winPath);
        }

        private static async Task<StorageFolder> CreateFolderRecursiveAsync(StorageFolder root, string relativePath)
        {
            string[] parts = relativePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            StorageFolder current = root;
            for (int i = 0; i < parts.Length; i++)
            {
                current = await current.CreateFolderAsync(parts[i], CreationCollisionOption.OpenIfExists);
            }
            return current;
        }

        private static async Task<int> CopyFolderRecursiveAsync(StorageFolder source, StorageFolder target)
        {
            int copied = 0;
            IReadOnlyList<IStorageItem> items = await source.GetItemsAsync();
            for (int i = 0; i < items.Count; i++)
            {
                StorageFile file = items[i] as StorageFile;
                if (file != null)
                {
                    await file.CopyAsync(target, file.Name, NameCollisionOption.ReplaceExisting);
                    copied++;
                    continue;
                }
                StorageFolder sub = items[i] as StorageFolder;
                if (sub != null)
                {
                    StorageFolder targetSub = await target.CreateFolderAsync(sub.Name, CreationCollisionOption.OpenIfExists);
                    copied += await CopyFolderRecursiveAsync(sub, targetSub);
                }
            }
            return copied;
        }

        private static async Task<int> CountFilesRecursiveAsync(StorageFolder folder)
        {
            int count = 0;
            IReadOnlyList<IStorageItem> items = await folder.GetItemsAsync();
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] is StorageFile)
                {
                    count++;
                }
                else
                {
                    StorageFolder sub = items[i] as StorageFolder;
                    if (sub != null)
                    {
                        count += await CountFilesRecursiveAsync(sub);
                    }
                }
            }
            return count;
        }

        // ---- Favorites & Recents (atomic workspace_meta.json) ----

        public static async Task<bool> ToggleFavoriteAsync(string workspaceId, string projectName, string relativePath)
        {
            string norm = NormalizeRelativePath(relativePath);
            if (string.IsNullOrEmpty(norm))
            {
                return false;
            }
            await MetaLock.WaitAsync();
            try
            {
                JsonObject meta = await ReadMetaUnlockedAsync();
                JsonArray favs;
                if (!JsonHelpers.TryGetArray(meta, "favorites", out favs))
                {
                    favs = new JsonArray();
                    meta.SetNamedValue("favorites", favs);
                }
                int existingIdx = -1;
                for (uint i = 0; i < favs.Count; i++)
                {
                    if (favs[(int)i].ValueType != JsonValueType.Object) continue;
                    JsonObject f = favs.GetObjectAt(i);
                    if (string.Equals(JsonHelpers.GetString(f, "ws"), workspaceId, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(JsonHelpers.GetString(f, "proj"), projectName, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(JsonHelpers.GetString(f, "path"), norm, StringComparison.OrdinalIgnoreCase))
                    {
                        existingIdx = (int)i;
                        break;
                    }
                }
                bool nowFav;
                if (existingIdx >= 0)
                {
                    favs.RemoveAt(existingIdx);
                    nowFav = false;
                }
                else
                {
                    JsonObject entry = new JsonObject();
                    JsonHelpers.SetSafeString(entry, "ws", workspaceId);
                    JsonHelpers.SetSafeString(entry, "proj", projectName);
                    JsonHelpers.SetSafeString(entry, "path", norm);
                    JsonHelpers.SetSafeString(entry, "utc", DateTimeOffset.UtcNow.ToString("O"));
                    favs.Add(entry);
                    nowFav = true;
                }
                await WriteMetaUnlockedAsync(meta);
                return nowFav;
            }
            finally
            {
                MetaLock.Release();
            }
        }

        public static async Task<bool> IsFavoriteAsync(string workspaceId, string projectName, string relativePath)
        {
            HashSet<string> set = await GetFavoritePathSetAsync(workspaceId, projectName);
            return set.Contains(NormalizeRelativePath(relativePath));
        }

        private static async Task<HashSet<string>> GetFavoritePathSetAsync(string workspaceId, string projectName)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<WorkspaceFileRef> all = await ListFavoritesAsync();
            for (int i = 0; i < all.Count; i++)
            {
                if (string.Equals(all[i].WorkspaceId, workspaceId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(all[i].ProjectName, projectName, StringComparison.OrdinalIgnoreCase))
                {
                    set.Add(all[i].RelativePath);
                }
            }
            return set;
        }

        public static async Task<List<WorkspaceFileRef>> ListFavoritesAsync()
        {
            await MetaLock.WaitAsync();
            try
            {
                JsonObject meta = await ReadMetaUnlockedAsync();
                return ParseFileRefArray(meta, "favorites");
            }
            finally
            {
                MetaLock.Release();
            }
        }

        public static async Task RecordRecentFileAsync(string workspaceId, string projectName, string relativePath)
        {
            string norm = NormalizeRelativePath(relativePath);
            if (string.IsNullOrEmpty(workspaceId) || string.IsNullOrEmpty(projectName) || string.IsNullOrEmpty(norm))
            {
                return;
            }
            await MetaLock.WaitAsync();
            try
            {
                JsonObject meta = await ReadMetaUnlockedAsync();
                JsonArray recents;
                if (!JsonHelpers.TryGetArray(meta, "recents", out recents))
                {
                    recents = new JsonArray();
                    meta.SetNamedValue("recents", recents);
                }

                JsonArray rebuilt = new JsonArray();
                JsonObject newest = new JsonObject();
                JsonHelpers.SetSafeString(newest, "ws", workspaceId);
                JsonHelpers.SetSafeString(newest, "proj", projectName);
                JsonHelpers.SetSafeString(newest, "path", norm);
                JsonHelpers.SetSafeString(newest, "utc", DateTimeOffset.UtcNow.ToString("O"));
                rebuilt.Add(newest);

                for (uint i = 0; i < recents.Count && rebuilt.Count < MaxRecentFiles; i++)
                {
                    if (recents[(int)i].ValueType != JsonValueType.Object) continue;
                    JsonObject r = recents.GetObjectAt(i);
                    if (string.Equals(JsonHelpers.GetString(r, "ws"), workspaceId, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(JsonHelpers.GetString(r, "proj"), projectName, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(JsonHelpers.GetString(r, "path"), norm, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    rebuilt.Add(r);
                }
                meta.SetNamedValue("recents", rebuilt);
                await WriteMetaUnlockedAsync(meta);
            }
            finally
            {
                MetaLock.Release();
            }
        }

        public static async Task<List<WorkspaceFileRef>> ListRecentFilesAsync()
        {
            await MetaLock.WaitAsync();
            try
            {
                JsonObject meta = await ReadMetaUnlockedAsync();
                return ParseFileRefArray(meta, "recents");
            }
            finally
            {
                MetaLock.Release();
            }
        }

        private static List<WorkspaceFileRef> ParseFileRefArray(JsonObject meta, string key)
        {
            List<WorkspaceFileRef> list = new List<WorkspaceFileRef>();
            JsonArray arr;
            if (!JsonHelpers.TryGetArray(meta, key, out arr))
            {
                return list;
            }
            for (uint i = 0; i < arr.Count; i++)
            {
                if (arr[(int)i].ValueType != JsonValueType.Object) continue;
                JsonObject o = arr.GetObjectAt(i);
                list.Add(new WorkspaceFileRef
                {
                    WorkspaceId = JsonHelpers.GetString(o, "ws"),
                    ProjectName = JsonHelpers.GetString(o, "proj"),
                    RelativePath = JsonHelpers.GetString(o, "path"),
                    LastOpenedUtc = JsonHelpers.GetString(o, "utc")
                });
            }
            return list;
        }

        private static async Task UpdateMetaPathAsync(string ws, string proj, string oldRel, string newRel, bool isFolder)
        {
            await MetaLock.WaitAsync();
            try
            {
                JsonObject meta = await ReadMetaUnlockedAsync();
                UpdateRefArrayPath(meta, "favorites", ws, proj, oldRel, newRel, isFolder);
                UpdateRefArrayPath(meta, "recents", ws, proj, oldRel, newRel, isFolder);
                await WriteMetaUnlockedAsync(meta);
            }
            finally
            {
                MetaLock.Release();
            }
        }

        private static void UpdateRefArrayPath(JsonObject meta, string key, string ws, string proj, string oldRel, string newRel, bool isFolder)
        {
            JsonArray arr;
            if (!JsonHelpers.TryGetArray(meta, key, out arr)) return;
            for (uint i = 0; i < arr.Count; i++)
            {
                if (arr[(int)i].ValueType != JsonValueType.Object) continue;
                JsonObject o = arr.GetObjectAt(i);
                if (!string.Equals(JsonHelpers.GetString(o, "ws"), ws, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(JsonHelpers.GetString(o, "proj"), proj, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string p = JsonHelpers.GetString(o, "path");
                if (string.Equals(p, oldRel, StringComparison.OrdinalIgnoreCase))
                {
                    JsonHelpers.SetSafeString(o, "path", newRel);
                }
                else if (isFolder && p.StartsWith(oldRel + "/", StringComparison.OrdinalIgnoreCase))
                {
                    JsonHelpers.SetSafeString(o, "path", newRel + p.Substring(oldRel.Length));
                }
            }
        }

        private static async Task RemoveMetaForProjectAsync(string ws, string proj)
        {
            await MetaLock.WaitAsync();
            try
            {
                JsonObject meta = await ReadMetaUnlockedAsync();
                FilterOutProject(meta, "favorites", ws, proj);
                FilterOutProject(meta, "recents", ws, proj);
                await WriteMetaUnlockedAsync(meta);
            }
            finally
            {
                MetaLock.Release();
            }
        }

        private static void FilterOutProject(JsonObject meta, string key, string ws, string proj)
        {
            JsonArray arr;
            if (!JsonHelpers.TryGetArray(meta, key, out arr)) return;
            JsonArray kept = new JsonArray();
            for (uint i = 0; i < arr.Count; i++)
            {
                if (arr[(int)i].ValueType != JsonValueType.Object) continue;
                JsonObject o = arr.GetObjectAt(i);
                if (string.Equals(JsonHelpers.GetString(o, "ws"), ws, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(JsonHelpers.GetString(o, "proj"), proj, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                kept.Add(o);
            }
            meta.SetNamedValue(key, kept);
        }

        private static async Task<JsonObject> ReadMetaUnlockedAsync()
        {
            JsonObject primary = await TryReadJsonFileAsync(MetaFileName);
            if (primary != null) return primary;
            JsonObject backup = await TryReadJsonFileAsync(MetaBackupFileName);
            if (backup != null) return backup;
            return new JsonObject();
        }

        private static async Task WriteMetaUnlockedAsync(JsonObject meta)
        {
            await WriteAtomicJsonAsync(MetaFileName, MetaBackupFileName, MetaTempFileName, meta.Stringify());
        }

        // ---- Crash Recovery Drafts ----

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
                JsonHelpers.SetSafeString(obj, "workspace_id", workspaceId);
                JsonHelpers.SetSafeString(obj, "project_name", projectName);
                JsonHelpers.SetSafeString(obj, "relative_path", relativePath);
                JsonHelpers.SetSafeString(obj, "content", content ?? string.Empty);
                JsonHelpers.SetSafeString(obj, "saved_at_utc", DateTimeOffset.UtcNow.ToString("O"));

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
                        WorkspaceId = JsonHelpers.GetString(obj, "workspace_id"),
                        ProjectName = JsonHelpers.GetString(obj, "project_name"),
                        RelativePath = JsonHelpers.GetString(obj, "relative_path"),
                        Content = JsonHelpers.GetString(obj, "content"),
                        SavedAtUtc = JsonHelpers.GetString(obj, "saved_at_utc")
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
            string norm = NormalizeRelativePath(relativePath);
            StorageFolder proj = await GetProjectFolderAsync(workspaceId, projectName, false);
            if (proj == null || string.IsNullOrEmpty(norm))
            {
                return false;
            }
            await CreateFolderRecursiveAsync(proj, norm);
            return true;
        }

        public static async Task<bool> DeleteEntryAsync(string workspaceId, string projectName, string relativePath)
        {
            string norm = NormalizeRelativePath(relativePath);
            StorageFolder proj = await GetProjectFolderAsync(workspaceId, projectName, false);
            if (proj == null || string.IsNullOrEmpty(norm))
            {
                return false;
            }
            StorageFile existingFile = await GetFileByRelativePathAsync(workspaceId, projectName, norm, false);
            if (existingFile != null)
            {
                await CreateCheckpointAsync(workspaceId, projectName, norm);
                await existingFile.DeleteAsync(StorageDeleteOption.Default);
                return true;
            }
            IStorageItem item = await TryGetEntryAsync(proj, norm);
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

        // ---- Indexed SHA-256 Checkpoints (capped at 50 per project) ----

        private static string GetCheckpointBucketName(string workspaceId, string projectName)
        {
            string ws = SanitizeSegment(workspaceId);
            string proj = SanitizeSegment(projectName);
            if (string.IsNullOrEmpty(ws)) ws = "default";
            if (string.IsNullOrEmpty(proj)) proj = "default";
            return ws + "__" + proj;
        }

        public static async Task<string> CreateCheckpointAsync(string workspaceId, string projectName, string relativePath)
        {
            string norm = NormalizeRelativePath(relativePath);
            if (string.IsNullOrEmpty(norm))
            {
                return string.Empty;
            }
            await CheckpointLock.WaitAsync();
            try
            {
                StorageFile source = await GetFileByRelativePathAsync(workspaceId, projectName, norm, false);
                if (source == null)
                {
                    return string.Empty;
                }

                IBuffer buffer = await FileIO.ReadBufferAsync(source);
                byte[] bytes = new byte[buffer.Length];
                using (DataReader reader = DataReader.FromBuffer(buffer))
                {
                    reader.ReadBytes(bytes);
                }
                string sha = ComputeSha256Hex(bytes);

                StorageFolder root = await GetCheckpointsRootAsync();
                StorageFolder bucket = await root.CreateFolderAsync(
                    GetCheckpointBucketName(workspaceId, projectName),
                    CreationCollisionOption.OpenIfExists);

                string id = "ck_" + DateTimeOffset.UtcNow.ToString("yyyyMMdd_HHmmss_fff");
                string blobName = id + ".blob";
                StorageFile tmpBlob = await bucket.CreateFileAsync(blobName + ".tmp", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteBytesAsync(tmpBlob, bytes);
                await tmpBlob.RenameAsync(blobName, NameCollisionOption.ReplaceExisting);

                List<CheckpointInfo> index = await ReadCheckpointIndexUnlockedAsync(bucket);
                index.Insert(0, new CheckpointInfo
                {
                    Id = id,
                    WorkspaceId = workspaceId,
                    ProjectName = projectName,
                    RelativePath = norm,
                    CreatedAtUtc = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm:ss UTC"),
                    SizeBytes = (ulong)bytes.LongLength,
                    Sha256 = sha,
                    BlobFileName = blobName,
                    HasIntegrityHash = true
                });

                while (index.Count > MaxCheckpointsPerProject)
                {
                    CheckpointInfo evicted = index[index.Count - 1];
                    index.RemoveAt(index.Count - 1);
                    try
                    {
                        IStorageItem oldBlob = await bucket.TryGetItemAsync(evicted.BlobFileName);
                        if (oldBlob != null)
                        {
                            await oldBlob.DeleteAsync(StorageDeleteOption.Default);
                        }
                    }
                    catch
                    {
                        // Ignore cleanup error.
                    }
                }

                await WriteCheckpointIndexUnlockedAsync(bucket, index);
                return id;
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("WorkspaceService.CreateCheckpoint", ex.Message);
                return string.Empty;
            }
            finally
            {
                CheckpointLock.Release();
            }
        }

        public static async Task<List<CheckpointInfo>> ListCheckpointsAsync(
            string workspaceId,
            string projectName,
            string filterRelativePath = null)
        {
            await CheckpointLock.WaitAsync();
            try
            {
                StorageFolder root = await GetCheckpointsRootAsync();
                IStorageItem item = await root.TryGetItemAsync(GetCheckpointBucketName(workspaceId, projectName));
                StorageFolder bucket = item as StorageFolder;
                if (bucket == null)
                {
                    return new List<CheckpointInfo>();
                }
                List<CheckpointInfo> index = await ReadCheckpointIndexUnlockedAsync(bucket);
                if (!string.IsNullOrWhiteSpace(filterRelativePath))
                {
                    string norm = NormalizeRelativePath(filterRelativePath);
                    return index.Where(c => string.Equals(c.RelativePath, norm, StringComparison.OrdinalIgnoreCase)).ToList();
                }
                return index;
            }
            finally
            {
                CheckpointLock.Release();
            }
        }

        public static async Task<string> ReadCheckpointContentAsync(string workspaceId, string projectName, string checkpointId)
        {
            List<CheckpointInfo> list = await ListCheckpointsAsync(workspaceId, projectName);
            CheckpointInfo target = list.FirstOrDefault(c => string.Equals(c.Id, checkpointId, StringComparison.OrdinalIgnoreCase));
            if (target == null)
            {
                return null;
            }
            try
            {
                StorageFolder root = await GetCheckpointsRootAsync();
                IStorageItem bItem = await root.TryGetItemAsync(GetCheckpointBucketName(workspaceId, projectName));
                StorageFolder bucket = bItem as StorageFolder;
                if (bucket == null) return null;
                IStorageItem fItem = await bucket.TryGetItemAsync(target.BlobFileName);
                StorageFile blob = fItem as StorageFile;
                if (blob == null) return null;
                byte[] bytes = await ReadAllBytesAsync(blob);
                if (target.HasIntegrityHash && !string.IsNullOrEmpty(target.Sha256))
                {
                    string actual = ComputeSha256Hex(bytes);
                    if (!string.Equals(actual, target.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }
                }
                return Encoding.UTF8.GetString(bytes);
            }
            catch
            {
                return null;
            }
        }

        public static async Task<WorkspaceOpResult> RestoreCheckpointAsync(
            string workspaceId,
            string projectName,
            string checkpointId)
        {
            List<CheckpointInfo> list = await ListCheckpointsAsync(workspaceId, projectName);
            CheckpointInfo target = list.FirstOrDefault(c => string.Equals(c.Id, checkpointId, StringComparison.OrdinalIgnoreCase));
            if (target == null)
            {
                return new WorkspaceOpResult { Ok = false, Message = "Checkpoint introuvable : " + checkpointId };
            }

            try
            {
                StorageFolder root = await GetCheckpointsRootAsync();
                IStorageItem bItem = await root.TryGetItemAsync(GetCheckpointBucketName(workspaceId, projectName));
                StorageFolder bucket = bItem as StorageFolder;
                if (bucket == null)
                {
                    return new WorkspaceOpResult { Ok = false, Message = "Dossier de checkpoints introuvable." };
                }
                IStorageItem fItem = await bucket.TryGetItemAsync(target.BlobFileName);
                StorageFile blob = fItem as StorageFile;
                if (blob == null)
                {
                    return new WorkspaceOpResult { Ok = false, Message = "Fichier snapshot manquant : " + target.BlobFileName };
                }

                byte[] bytes = await ReadAllBytesAsync(blob);
                if (target.HasIntegrityHash && !string.IsNullOrEmpty(target.Sha256))
                {
                    string actualHash = ComputeSha256Hex(bytes);
                    if (!string.Equals(actualHash, target.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        return new WorkspaceOpResult { Ok = false, Message = "Échec d'intégrité SHA-256 : restauration annulée." };
                    }
                }

                // Validate UTF-8 strictly before touching the live file.
                UTF8Encoding strictUtf8 = new UTF8Encoding(false, true);
                string restoredText = strictUtf8.GetString(bytes);

                // Always create a safety checkpoint of the current version before restoring.
                string safetyId = await CreateCheckpointAsync(workspaceId, projectName, target.RelativePath);
                bool ok = await WriteFileAsync(workspaceId, projectName, target.RelativePath, restoredText, false);
                if (!ok)
                {
                    return new WorkspaceOpResult { Ok = false, Message = "Échec d'écriture atomique lors de la restauration." };
                }
                return new WorkspaceOpResult
                {
                    Ok = true,
                    Message = "Restauré " + target.RelativePath + " depuis " + target.Id + " (intégrité SHA-256 vérifiée).",
                    NewRelativePath = target.RelativePath,
                    SafetyCheckpointId = safetyId
                };
            }
            catch (DecoderFallbackException)
            {
                return new WorkspaceOpResult { Ok = false, Message = "Contenu UTF-8 invalide : restauration refusée." };
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("WorkspaceService.RestoreCheckpoint", ex.Message);
                return new WorkspaceOpResult { Ok = false, Message = "Erreur de restauration : " + ex.Message };
            }
        }

        public static async Task<int> CountCheckpointsAsync(string workspaceId, string projectName)
        {
            List<CheckpointInfo> list = await ListCheckpointsAsync(workspaceId, projectName);
            return list.Count;
        }

        public static async Task<int> CountCheckpointsAsync(string projectName)
        {
            return await CountCheckpointsAsync("default", projectName);
        }

        private static async Task<List<CheckpointInfo>> ReadCheckpointIndexUnlockedAsync(StorageFolder bucket)
        {
            List<CheckpointInfo> list = new List<CheckpointInfo>();
            try
            {
                IStorageItem item = await bucket.TryGetItemAsync("index.json");
                StorageFile file = item as StorageFile;
                if (file == null) return list;
                string raw = await FileIO.ReadTextAsync(file);
                JsonObject root;
                if (!JsonObject.TryParse(raw, out root)) return list;
                JsonArray arr;
                if (!JsonHelpers.TryGetArray(root, "items", out arr)) return list;
                for (uint i = 0; i < arr.Count; i++)
                {
                    if (arr[(int)i].ValueType != JsonValueType.Object) continue;
                    JsonObject o = arr.GetObjectAt(i);
                    list.Add(new CheckpointInfo
                    {
                        Id = JsonHelpers.GetString(o, "id"),
                        WorkspaceId = JsonHelpers.GetString(o, "ws"),
                        ProjectName = JsonHelpers.GetString(o, "proj"),
                        RelativePath = JsonHelpers.GetString(o, "path"),
                        CreatedAtUtc = JsonHelpers.GetString(o, "created_at_utc"),
                        SizeBytes = (ulong)Math.Max(0, JsonHelpers.GetInt64(o, "size_bytes")),
                        Sha256 = JsonHelpers.GetString(o, "sha256"),
                        BlobFileName = JsonHelpers.GetString(o, "blob"),
                        HasIntegrityHash = JsonHelpers.GetBool(o, "has_hash", false)
                    });
                }
            }
            catch
            {
                // Return empty if index unreadable.
            }
            return list;
        }

        private static async Task WriteCheckpointIndexUnlockedAsync(StorageFolder bucket, List<CheckpointInfo> index)
        {
            JsonObject root = new JsonObject();
            JsonArray arr = new JsonArray();
            for (int i = 0; i < index.Count; i++)
            {
                CheckpointInfo c = index[i];
                JsonObject o = new JsonObject();
                JsonHelpers.SetSafeString(o, "id", c.Id);
                JsonHelpers.SetSafeString(o, "ws", c.WorkspaceId);
                JsonHelpers.SetSafeString(o, "proj", c.ProjectName);
                JsonHelpers.SetSafeString(o, "path", c.RelativePath);
                JsonHelpers.SetSafeString(o, "created_at_utc", c.CreatedAtUtc);
                JsonHelpers.SetSafeNumber(o, "size_bytes", c.SizeBytes);
                JsonHelpers.SetSafeString(o, "sha256", c.Sha256);
                JsonHelpers.SetSafeString(o, "blob", c.BlobFileName);
                o.SetNamedValue("has_hash", JsonValue.CreateBooleanValue(c.HasIntegrityHash));
                arr.Add(o);
            }
            root.SetNamedValue("items", arr);

            StorageFile tmp = await bucket.CreateFileAsync("index.json.tmp", CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(tmp, root.Stringify());
            await tmp.RenameAsync("index.json", NameCollisionOption.ReplaceExisting);
        }

        // ---- Orchestration Snapshot Persistence ----

        public static async Task SaveOrchestrationSnapshotAsync(string snapshotJson)
        {
            if (string.IsNullOrWhiteSpace(snapshotJson))
            {
                return;
            }
            await OrchestrationLock.WaitAsync();
            try
            {
                await WriteAtomicJsonAsync(
                    OrchestrationFileName,
                    OrchestrationBackupFileName,
                    OrchestrationTempFileName,
                    snapshotJson);
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("WorkspaceService.SaveOrchestration", ex.Message);
            }
            finally
            {
                OrchestrationLock.Release();
            }
        }

        public static async Task<string> LoadOrchestrationSnapshotAsync()
        {
            await OrchestrationLock.WaitAsync();
            try
            {
                JsonObject primary = await TryReadJsonFileAsync(OrchestrationFileName);
                if (primary != null) return primary.Stringify();
                JsonObject backup = await TryReadJsonFileAsync(OrchestrationBackupFileName);
                if (backup != null) return backup.Stringify();
                return null;
            }
            finally
            {
                OrchestrationLock.Release();
            }
        }

        // ---- Terminal State Snapshot ----

        public static async Task<string> BuildTerminalStateJsonAsync(
            string workspaceId,
            string projectName,
            string cwd,
            List<TaskViewModel> tasks = null)
        {
            JsonObject state = new JsonObject();
            string safeCwd = string.IsNullOrWhiteSpace(cwd) ? "/workspaces/" + workspaceId + "/" + projectName : cwd;
            JsonHelpers.SetSafeString(state, "cwd", safeCwd);
            JsonHelpers.SetSafeString(state, "project_name", projectName ?? "none");
            JsonHelpers.SetSafeString(state, "branch", "main");

            JsonArray entriesArr = new JsonArray();
            List<WorkspaceFileEntry> entries = await ListProjectFilesAsync(workspaceId, projectName);
            for (int i = 0; i < entries.Count; i++)
            {
                WorkspaceFileEntry e = entries[i];
                JsonObject obj = new JsonObject();
                JsonHelpers.SetSafeString(obj, "path", e.RelativePath);
                obj.SetNamedValue("is_dir", JsonValue.CreateBooleanValue(e.IsDirectory));
                string content = string.Empty;
                if (!e.IsDirectory && e.SizeBytes < 65536)
                {
                    content = (await ReadFileAsync(workspaceId, projectName, e.RelativePath)) ?? string.Empty;
                }
                JsonHelpers.SetSafeString(obj, "content", content);
                entriesArr.Add(obj);
            }
            state.SetNamedValue("entries", entriesArr);

            JsonArray ckArr = new JsonArray();
            List<CheckpointInfo> cks = await ListCheckpointsAsync(workspaceId, projectName);
            for (int i = 0; i < Math.Min(cks.Count, 20); i++)
            {
                CheckpointInfo ck = cks[i];
                JsonObject obj = new JsonObject();
                JsonHelpers.SetSafeString(obj, "id", ck.Id);
                JsonHelpers.SetSafeString(obj, "file_path", ck.RelativePath);
                JsonHelpers.SetSafeString(obj, "created_at_utc", ck.CreatedAtUtc);
                JsonHelpers.SetSafeNumber(obj, "size_bytes", ck.SizeBytes);
                ckArr.Add(obj);
            }
            state.SetNamedValue("checkpoints", ckArr);

            JsonArray tasksArr = new JsonArray();
            if (tasks != null)
            {
                for (int i = 0; i < tasks.Count; i++)
                {
                    TaskViewModel t = tasks[i];
                    JsonObject obj = new JsonObject();
                    JsonHelpers.SetSafeString(obj, "id", t.Id);
                    JsonHelpers.SetSafeString(obj, "title", t.Title);
                    JsonHelpers.SetSafeString(obj, "assigned_agent", t.AssignedAgent);
                    JsonHelpers.SetSafeString(obj, "status", t.Status);
                    JsonArray deps = new JsonArray();
                    if (t.BlockedBy != null)
                    {
                        for (int j = 0; j < t.BlockedBy.Count; j++)
                        {
                            deps.Add(JsonValue.CreateStringValue(t.BlockedBy[j]));
                        }
                    }
                    obj.SetNamedValue("blocked_by", deps);
                    tasksArr.Add(obj);
                }
            }
            state.SetNamedValue("tasks", tasksArr);

            return state.Stringify();
        }

        // ---- Private Storage Helpers ----

        private static async Task<JsonObject> TryReadJsonFileAsync(string fileName)
        {
            try
            {
                IStorageItem item = await ApplicationData.Current.LocalFolder.TryGetItemAsync(fileName);
                StorageFile file = item as StorageFile;
                if (file == null) return null;
                string raw = await FileIO.ReadTextAsync(file);
                JsonObject obj;
                return JsonObject.TryParse(raw, out obj) ? obj : null;
            }
            catch
            {
                return null;
            }
        }

        private static async Task WriteAtomicJsonAsync(string fileName, string backupName, string tempName, string content)
        {
            StorageFolder folder = ApplicationData.Current.LocalFolder;
            StorageFile tmpFile = await folder.CreateFileAsync(tempName, CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(tmpFile, content);

            IStorageItem currentItem = await folder.TryGetItemAsync(fileName);
            StorageFile currentFile = currentItem as StorageFile;
            if (currentFile != null)
            {
                await currentFile.CopyAsync(folder, backupName, NameCollisionOption.ReplaceExisting);
            }
            await tmpFile.RenameAsync(fileName, NameCollisionOption.ReplaceExisting);
        }

        private static async Task<byte[]> ReadAllBytesAsync(StorageFile file)
        {
            IBuffer buffer = await FileIO.ReadBufferAsync(file);
            byte[] bytes = new byte[buffer.Length];
            using (DataReader reader = DataReader.FromBuffer(buffer))
            {
                reader.ReadBytes(bytes);
            }
            return bytes;
        }

        private static string ComputeSha256Hex(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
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

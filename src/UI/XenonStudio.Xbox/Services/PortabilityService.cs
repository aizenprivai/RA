using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;
using Windows.Storage.Streams;
using XenonStudio.Xbox.Models;

namespace XenonStudio.Xbox.Services
{
    /// <summary>
    /// Xbox-native, gamepad-friendly ZIP import/export service.
    /// Avoids legacy desktop FileOpenPicker/FolderPicker limitations on Xbox by
    /// writing atomically to LocalFolder/exports and optionally mirroring to
    /// removable USB storage via KnownFolders.RemovableDevices.
    /// Validates zip-slip path safety and SHA-256 checksums on import.
    /// </summary>
    public static class PortabilityService
    {
        private const string ExportsFolderName = "exports";
        private const string BackupMetaFile = "xenon-backup.json";

        private static async Task<StorageFolder> GetExportsFolderAsync()
        {
            return await ApplicationData.Current.LocalFolder.CreateFolderAsync(
                ExportsFolderName,
                CreationCollisionOption.OpenIfExists);
        }

        public static async Task<string> ExportProjectAsZipAsync(string workspaceId, string projectName)
        {
            List<WorkspaceFileEntry> entries = await WorkspaceService.ListProjectFilesAsync(workspaceId, projectName);
            List<WorkspaceFileEntry> filesOnly = entries.FindAll(e => !e.IsDirectory);
            if (filesOnly.Count == 0)
            {
                return "Export skipped: project has no files.";
            }

            string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd_HHmmss");
            string safeProj = WorkspaceService.SanitizeSegment(projectName);
            if (string.IsNullOrEmpty(safeProj))
            {
                safeProj = "project";
            }
            string zipName = safeProj + "_" + stamp + ".zip";
            string tmpName = zipName + ".tmp";

            byte[] zipBytes;
            using (MemoryStream ms = new MemoryStream())
            {
                JsonArray checksums = new JsonArray();
                using (ZipArchive archive = new ZipArchive(ms, ZipArchiveMode.Create, true))
                {
                    for (int i = 0; i < filesOnly.Count; i++)
                    {
                        string rel = filesOnly[i].RelativePath;
                        string content = (await WorkspaceService.ReadFileAsync(workspaceId, projectName, rel)) ?? string.Empty;
                        byte[] bytes = Encoding.UTF8.GetBytes(content);
                        string hash = ComputeSha256Hex(bytes);

                        ZipArchiveEntry zipEntry = archive.CreateEntry(rel, CompressionLevel.Optimal);
                        using (Stream entryStream = zipEntry.Open())
                        {
                            entryStream.Write(bytes, 0, bytes.Length);
                        }

                        JsonObject sum = new JsonObject();
                        sum.SetNamedValue("path", JsonValue.CreateStringValue(rel));
                        sum.SetNamedValue("sha256", JsonValue.CreateStringValue(hash));
                        checksums.Add(sum);
                    }

                    JsonObject meta = new JsonObject();
                    meta.SetNamedValue("project_name", JsonValue.CreateStringValue(projectName));
                    meta.SetNamedValue("version", JsonValue.CreateStringValue("0.3.0"));
                    meta.SetNamedValue("exported_at_utc", JsonValue.CreateStringValue(DateTimeOffset.UtcNow.ToString("O")));
                    meta.SetNamedValue("file_count", JsonValue.CreateNumberValue(filesOnly.Count));
                    meta.SetNamedValue("files", checksums);

                    ZipArchiveEntry metaEntry = archive.CreateEntry(BackupMetaFile, CompressionLevel.Optimal);
                    using (Stream mStream = metaEntry.Open())
                    {
                        byte[] metaBytes = Encoding.UTF8.GetBytes(meta.Stringify());
                        mStream.Write(metaBytes, 0, metaBytes.Length);
                    }
                }

                zipBytes = ms.ToArray();
            }

            if (zipBytes.Length == 0)
            {
                return "Export failed: empty archive.";
            }

            StorageFolder exports = await GetExportsFolderAsync();
            StorageFile tmpFile = await exports.CreateFileAsync(tmpName, CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteBytesAsync(tmpFile, zipBytes);
            await tmpFile.RenameAsync(zipName, NameCollisionOption.ReplaceExisting);

            string resultMsg = string.Format("Exported {0} file(s) -> LocalFolder/exports/{1}", filesOnly.Count, zipName);

            // Optional mirror to attached USB drive if permitted by Xbox Dev Mode.
            try
            {
                IReadOnlyList<StorageFolder> usbDrives = await KnownFolders.RemovableDevices.GetFoldersAsync();
                if (usbDrives != null && usbDrives.Count > 0)
                {
                    StorageFolder usbExport = await usbDrives[0].CreateFolderAsync("XENON-Exports", CreationCollisionOption.OpenIfExists);
                    StorageFile localZip = await exports.GetFileAsync(zipName);
                    await localZip.CopyAsync(usbExport, zipName, NameCollisionOption.ReplaceExisting);
                    resultMsg += " (+ USB mirror)";
                }
            }
            catch
            {
                // Removable storage may be absent or restricted by file-type filters; local export succeeded.
            }

            return resultMsg;
        }

        public static async Task<string> ImportLatestExportOrUsbZipAsync(string workspaceId)
        {
            List<StorageFile> candidates = new List<StorageFile>();

            try
            {
                IReadOnlyList<StorageFolder> usbDrives = await KnownFolders.RemovableDevices.GetFoldersAsync();
                if (usbDrives != null)
                {
                    for (int i = 0; i < usbDrives.Count; i++)
                    {
                        IStorageItem sub = await usbDrives[i].TryGetItemAsync("XENON-Exports");
                        StorageFolder usbExp = sub as StorageFolder;
                        if (usbExp != null)
                        {
                            IReadOnlyList<StorageFile> usbFiles = await usbExp.GetFilesAsync();
                            candidates.AddRange(usbFiles.Where(f => f.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)));
                        }
                    }
                }
            }
            catch
            {
                // Safe fallback to LocalFolder/exports.
            }

            StorageFolder exports = await GetExportsFolderAsync();
            IReadOnlyList<StorageFile> localFiles = await exports.GetFilesAsync();
            candidates.AddRange(localFiles.Where(f => f.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)));

            if (candidates.Count == 0)
            {
                return "No .zip backup found in LocalFolder/exports or USB XENON-Exports.";
            }

            StorageFile sourceFile = candidates
                .OrderByDescending(f => f.DateCreated)
                .First();

            IBuffer buffer = await FileIO.ReadBufferAsync(sourceFile);
            byte[] zipBytes = new byte[buffer.Length];
            using (DataReader reader = DataReader.FromBuffer(buffer))
            {
                reader.ReadBytes(zipBytes);
            }

            string baseName = WorkspaceService.SanitizeSegment(Path.GetFileNameWithoutExtension(sourceFile.Name));
            if (string.IsNullOrEmpty(baseName))
            {
                baseName = "ImportedProject";
            }

            // Avoid silently overwriting an existing project.
            StorageFolder existing = await WorkspaceService.GetProjectFolderAsync(workspaceId, baseName, false);
            string targetProject = existing == null
                ? baseName
                : baseName + "_imp_" + DateTimeOffset.UtcNow.ToString("HHmmss");

            int importedCount = 0;
            bool shaVerified = false;
            Dictionary<string, string> expectedHashes = new Dictionary<string, string>(StringComparer.Ordinal);
            List<KeyValuePair<string, string>> stagedFiles = new List<KeyValuePair<string, string>>();

            using (MemoryStream ms = new MemoryStream(zipBytes))
            using (ZipArchive archive = new ZipArchive(ms, ZipArchiveMode.Read))
            {
                // 1. Zip-slip check & read backup metadata first.
                for (int i = 0; i < archive.Entries.Count; i++)
                {
                    string name = archive.Entries[i].FullName;
                    if (name.Contains("..") || name.StartsWith("/") || name.StartsWith("\\"))
                    {
                        return "Import rejected: unsafe path inside archive (" + name + ").";
                    }
                    if (string.Equals(name, BackupMetaFile, StringComparison.OrdinalIgnoreCase))
                    {
                        using (Stream metaStream = archive.Entries[i].Open())
                        using (StreamReader sr = new StreamReader(metaStream, Encoding.UTF8))
                        {
                            JsonObject metaObj;
                            if (JsonObject.TryParse(sr.ReadToEnd(), out metaObj) &&
                                metaObj.ContainsKey("files") &&
                                metaObj["files"].ValueType == JsonValueType.Array)
                            {
                                JsonArray filesArr = metaObj.GetNamedArray("files");
                                for (uint j = 0; j < filesArr.Count; j++)
                                {
                                    JsonObject fo = filesArr.GetObjectAt(j);
                                    string p = fo.GetNamedString("path", string.Empty);
                                    string h = fo.GetNamedString("sha256", string.Empty);
                                    if (!string.IsNullOrEmpty(p) && !string.IsNullOrEmpty(h))
                                    {
                                        expectedHashes[p] = h;
                                    }
                                }
                            }
                        }
                    }
                }

                // 2. Stage & verify SHA-256 checksums before writing anything to workspace.
                for (int i = 0; i < archive.Entries.Count; i++)
                {
                    ZipArchiveEntry entry = archive.Entries[i];
                    if (string.IsNullOrEmpty(entry.Name) ||
                        string.Equals(entry.FullName, BackupMetaFile, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    using (Stream stream = entry.Open())
                    using (MemoryStream entryMs = new MemoryStream())
                    {
                        stream.CopyTo(entryMs);
                        byte[] data = entryMs.ToArray();
                        string expected;
                        if (expectedHashes.TryGetValue(entry.FullName, out expected))
                        {
                            string actual = ComputeSha256Hex(data);
                            if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                            {
                                return "Import aborted: SHA-256 mismatch on '" + entry.FullName + "'.";
                            }
                            shaVerified = true;
                        }
                        stagedFiles.Add(new KeyValuePair<string, string>(
                            entry.FullName,
                            Encoding.UTF8.GetString(data)));
                    }
                }
            }

            for (int i = 0; i < stagedFiles.Count; i++)
            {
                await WorkspaceService.WriteFileAsync(
                    workspaceId,
                    targetProject,
                    stagedFiles[i].Key,
                    stagedFiles[i].Value,
                    false);
                importedCount++;
            }

            string verifyNote = shaVerified ? " (SHA-256 verified)" : " (no manifest hashes)";
            return string.Format("Imported {0} file(s) from {1} -> '{2}'{3}.", importedCount, sourceFile.Name, targetProject, verifyNote);
        }

        private static string ComputeSha256Hex(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }
    }
}

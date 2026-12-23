using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;
using Windows.Storage.Pickers;
using XenonStudio.Xbox.Models;

namespace XenonStudio.Xbox.Services
{
    /// <summary>
    /// Validated ZIP import/export for project portability without a PC (compatible with USB via pickers).
    /// Protects against zip-slip path traversal and embeds SHA-256 backup metadata.
    /// </summary>
    public static class PortabilityService
    {
        private const string BackupMetaFile = "xenon-backup.json";

        public static async Task<string> ExportProjectAsZipAsync(string workspaceId, string projectName)
        {
            List<WorkspaceFileEntry> entries = await WorkspaceService.ListProjectFilesAsync(workspaceId, projectName);
            List<WorkspaceFileEntry> filesOnly = entries.FindAll(e => !e.IsDirectory);
            if (filesOnly.Count == 0)
            {
                return "Export skipped: project has no files.";
            }

            FileSavePicker picker = new FileSavePicker();
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
            picker.SuggestedFileName = projectName + "_backup";
            picker.FileTypeChoices.Add("ZIP Archive", new List<string>() { ".zip" });
            StorageFile targetFile = await picker.PickSaveFileAsync();
            if (targetFile == null)
            {
                return "Export cancelled.";
            }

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
                    meta.SetNamedValue("version", JsonValue.CreateStringValue("0.2.0"));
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

                byte[] zipBytes = ms.ToArray();
                if (zipBytes.Length == 0)
                {
                    return "Export failed: empty archive.";
                }
                await FileIO.WriteBytesAsync(targetFile, zipBytes);
            }

            return string.Format("Exported {0} file(s) to {1}", filesOnly.Count, targetFile.Name);
        }

        public static async Task<string> ImportProjectFromZipAsync(string workspaceId)
        {
            FileOpenPicker picker = new FileOpenPicker();
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
            picker.FileTypeFilter.Add(".zip");
            StorageFile sourceFile = await picker.PickSingleFileAsync();
            if (sourceFile == null)
            {
                return "Import cancelled.";
            }

            Windows.Storage.Streams.IBuffer buffer = await FileIO.ReadBufferAsync(sourceFile);
            byte[] zipBytes = new byte[buffer.Length];
            using (Windows.Storage.Streams.DataReader reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer))
            {
                reader.ReadBytes(zipBytes);
            }

            string baseName = WorkspaceService.SanitizeSegment(Path.GetFileNameWithoutExtension(sourceFile.Name));
            if (string.IsNullOrEmpty(baseName))
            {
                baseName = "ImportedProject";
            }

            int importedCount = 0;
            using (MemoryStream ms = new MemoryStream(zipBytes))
            using (ZipArchive archive = new ZipArchive(ms, ZipArchiveMode.Read))
            {
                // Validate every entry path BEFORE writing anything (zip-slip protection).
                for (int i = 0; i < archive.Entries.Count; i++)
                {
                    string name = archive.Entries[i].FullName;
                    if (name.Contains("..") || name.StartsWith("/") || name.StartsWith("\\"))
                    {
                        return "Import rejected: unsafe path inside archive (" + name + ").";
                    }
                }

                for (int i = 0; i < archive.Entries.Count; i++)
                {
                    ZipArchiveEntry entry = archive.Entries[i];
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        continue;
                    }
                    if (string.Equals(entry.FullName, BackupMetaFile, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    using (Stream stream = entry.Open())
                    using (StreamReader sr = new StreamReader(stream, Encoding.UTF8))
                    {
                        string text = sr.ReadToEnd();
                        await WorkspaceService.WriteFileAsync(workspaceId, baseName, entry.FullName, text, false);
                        importedCount++;
                    }
                }
            }

            return string.Format("Imported {0} file(s) into project '{1}'.", importedCount, baseName);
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

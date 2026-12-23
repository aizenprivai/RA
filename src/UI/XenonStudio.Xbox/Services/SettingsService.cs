using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Globalization;
using Windows.Storage;
using XenonStudio.Xbox.Models;

namespace XenonStudio.Xbox.Services
{
    /// <summary>
    /// Persists non-secret application state and preferences to LocalFolder/xenon_state.json
    /// using serialized atomic temp-file writes and automatic backup recovery.
    /// Never stores API keys, tokens, or Device Portal passwords.
    /// </summary>
    public static class SettingsService
    {
        private const string StateFileName = "xenon_state.json";
        private const string BackupFileName = "xenon_state.json.bak";
        private const string TempFileName = "xenon_state.json.tmp";
        private static readonly SemaphoreSlim SaveLock = new SemaphoreSlim(1, 1);

        public static async Task<AppSettings> LoadAsync()
        {
            AppSettings loaded = await TryReadFileAsync(StateFileName);
            if (loaded != null)
            {
                return loaded;
            }

            AppSettings recovered = await TryReadFileAsync(BackupFileName);
            if (recovered != null)
            {
                await LocalDiagnosticsService.LogErrorAsync(
                    "SettingsService.Load",
                    "Recovered settings from xenon_state.json.bak after primary file error.");
                return recovered;
            }

            return new AppSettings();
        }

        private static async Task<AppSettings> TryReadFileAsync(string fileName)
        {
            try
            {
                StorageFolder folder = ApplicationData.Current.LocalFolder;
                IStorageItem item = await folder.TryGetItemAsync(fileName);
                StorageFile file = item as StorageFile;
                if (file == null)
                {
                    return null;
                }

                string raw = await FileIO.ReadTextAsync(file);
                JsonObject obj;
                if (!JsonObject.TryParse(raw, out obj))
                {
                    return null;
                }

                AppSettings settings = new AppSettings();
                settings.Language = GetString(obj, "language", settings.Language);
                settings.Density = GetString(obj, "density", settings.Density);
                settings.AcrylicEnabled = obj.GetNamedBoolean("acrylic_enabled", settings.AcrylicEnabled);
                settings.DevicePortalUrl = GetString(obj, "device_portal_url", settings.DevicePortalUrl);
                settings.ActiveWorkspaceId = GetString(obj, "active_workspace_id", settings.ActiveWorkspaceId);
                settings.ActiveProjectName = GetString(obj, "active_project_name", settings.ActiveProjectName);
                settings.ActiveFilePath = GetString(obj, "active_file_path", string.Empty);
                settings.ActiveSection = GetString(obj, "active_section", settings.ActiveSection);
                settings.SelectedGeminiModel = GetString(obj, "selected_gemini_model", string.Empty);

                if (obj.ContainsKey("open_file_paths") && obj["open_file_paths"].ValueType == JsonValueType.Array)
                {
                    JsonArray arr = obj.GetNamedArray("open_file_paths");
                    for (uint i = 0; i < arr.Count; i++)
                    {
                        string path = arr.GetStringAt(i);
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            settings.OpenFilePaths.Add(path);
                        }
                    }
                }
                return settings;
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("SettingsService.TryRead(" + fileName + ")", ex.Message);
                return null;
            }
        }

        public static async Task SaveAsync(AppSettings settings)
        {
            if (settings == null)
            {
                return;
            }

            await SaveLock.WaitAsync();
            try
            {
                JsonObject obj = new JsonObject();
                obj.SetNamedValue("language", JsonValue.CreateStringValue(settings.Language ?? "fr-FR"));
                obj.SetNamedValue("density", JsonValue.CreateStringValue(settings.Density ?? "TV"));
                obj.SetNamedValue("acrylic_enabled", JsonValue.CreateBooleanValue(settings.AcrylicEnabled));
                obj.SetNamedValue("device_portal_url", JsonValue.CreateStringValue(settings.DevicePortalUrl ?? "https://192.168.1.16:11443"));
                obj.SetNamedValue("active_workspace_id", JsonValue.CreateStringValue(settings.ActiveWorkspaceId ?? "default"));
                obj.SetNamedValue("active_project_name", JsonValue.CreateStringValue(settings.ActiveProjectName ?? string.Empty));
                obj.SetNamedValue("active_file_path", JsonValue.CreateStringValue(settings.ActiveFilePath ?? string.Empty));
                obj.SetNamedValue("active_section", JsonValue.CreateStringValue(settings.ActiveSection ?? "home"));
                obj.SetNamedValue("selected_gemini_model", JsonValue.CreateStringValue(settings.SelectedGeminiModel ?? string.Empty));

                JsonArray tabs = new JsonArray();
                if (settings.OpenFilePaths != null)
                {
                    for (int i = 0; i < settings.OpenFilePaths.Count; i++)
                    {
                        tabs.Add(JsonValue.CreateStringValue(settings.OpenFilePaths[i]));
                    }
                }
                obj.SetNamedValue("open_file_paths", tabs);

                StorageFolder folder = ApplicationData.Current.LocalFolder;
                // Write completely to temp file first, keep last good copy as .bak, then replace atomically.
                StorageFile tmpFile = await folder.CreateFileAsync(TempFileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(tmpFile, obj.Stringify());

                IStorageItem currentItem = await folder.TryGetItemAsync(StateFileName);
                StorageFile currentFile = currentItem as StorageFile;
                if (currentFile != null)
                {
                    await currentFile.CopyAsync(folder, BackupFileName, NameCollisionOption.ReplaceExisting);
                }

                await tmpFile.RenameAsync(StateFileName, NameCollisionOption.ReplaceExisting);
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("SettingsService.Save", ex.Message);
            }
            finally
            {
                SaveLock.Release();
            }
        }

        public static void ApplyLanguage(string languageTag)
        {
            try
            {
                if (string.Equals(languageTag, "en-US", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(languageTag, "fr-FR", StringComparison.OrdinalIgnoreCase))
                {
                    ApplicationLanguages.PrimaryLanguageOverride = languageTag;
                }
            }
            catch
            {
                // Ignore unsupported override errors on restricted hosts.
            }
        }

        private static string GetString(JsonObject obj, string key, string fallback)
        {
            if (obj.ContainsKey(key) && obj[key].ValueType == JsonValueType.String)
            {
                return obj.GetNamedString(key);
            }
            return fallback;
        }
    }
}

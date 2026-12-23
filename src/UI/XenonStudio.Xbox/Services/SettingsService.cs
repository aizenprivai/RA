using System;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Globalization;
using Windows.Storage;
using XenonStudio.Xbox.Models;

namespace XenonStudio.Xbox.Services
{
    /// <summary>
    /// Persists non-secret application state and preferences to LocalFolder/xenon_state.json.
    /// Never stores API keys, tokens, or Device Portal passwords.
    /// </summary>
    public static class SettingsService
    {
        private const string StateFileName = "xenon_state.json";

        public static async Task<AppSettings> LoadAsync()
        {
            AppSettings defaults = new AppSettings();
            try
            {
                StorageFolder folder = ApplicationData.Current.LocalFolder;
                IStorageItem item = await folder.TryGetItemAsync(StateFileName);
                StorageFile file = item as StorageFile;
                if (file == null)
                {
                    return defaults;
                }

                string raw = await FileIO.ReadTextAsync(file);
                JsonObject obj;
                if (!JsonObject.TryParse(raw, out obj))
                {
                    return defaults;
                }

                defaults.Language = GetString(obj, "language", defaults.Language);
                defaults.Density = GetString(obj, "density", defaults.Density);
                defaults.AcrylicEnabled = obj.GetNamedBoolean("acrylic_enabled", defaults.AcrylicEnabled);
                defaults.DevicePortalUrl = GetString(obj, "device_portal_url", defaults.DevicePortalUrl);
                defaults.ActiveWorkspaceId = GetString(obj, "active_workspace_id", defaults.ActiveWorkspaceId);
                defaults.ActiveProjectName = GetString(obj, "active_project_name", defaults.ActiveProjectName);
                defaults.ActiveFilePath = GetString(obj, "active_file_path", string.Empty);
                defaults.ActiveSection = GetString(obj, "active_section", defaults.ActiveSection);
                defaults.SelectedGeminiModel = GetString(obj, "selected_gemini_model", string.Empty);

                if (obj.ContainsKey("open_file_paths") && obj["open_file_paths"].ValueType == JsonValueType.Array)
                {
                    JsonArray arr = obj.GetNamedArray("open_file_paths");
                    for (uint i = 0; i < arr.Count; i++)
                    {
                        string path = arr.GetStringAt(i);
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            defaults.OpenFilePaths.Add(path);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("SettingsService.Load", ex.Message);
            }
            return defaults;
        }

        public static async Task SaveAsync(AppSettings settings)
        {
            if (settings == null)
            {
                return;
            }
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
                StorageFile file = await folder.CreateFileAsync(StateFileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, obj.Stringify());
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("SettingsService.Save", ex.Message);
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

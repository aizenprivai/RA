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
                settings.Language = JsonHelpers.GetString(obj, "language", settings.Language);
                settings.Density = JsonHelpers.GetString(obj, "density", settings.Density);
                settings.WorkspacePreset = JsonHelpers.GetString(obj, "workspace_preset", settings.WorkspacePreset);
                settings.ReducedMotion = JsonHelpers.GetBool(obj, "reduced_motion", settings.ReducedMotion);
                settings.AcrylicEnabled = JsonHelpers.GetBool(obj, "acrylic_enabled", settings.AcrylicEnabled);
                settings.DevicePortalUrl = JsonHelpers.GetString(obj, "device_portal_url", settings.DevicePortalUrl);
                settings.DevicePortalAllowSelfSignedCert = JsonHelpers.GetBool(
                    obj,
                    "device_portal_allow_self_signed_cert",
                    settings.DevicePortalAllowSelfSignedCert);
                settings.ActiveWorkspaceId = JsonHelpers.GetString(obj, "active_workspace_id", settings.ActiveWorkspaceId);
                settings.ActiveProjectName = JsonHelpers.GetString(obj, "active_project_name", settings.ActiveProjectName);
                settings.ActiveFilePath = JsonHelpers.GetString(obj, "active_file_path", string.Empty);
                settings.ActiveSection = JsonHelpers.GetString(obj, "active_section", settings.ActiveSection);
                settings.ActiveMode = JsonHelpers.GetString(obj, "active_mode", settings.ActiveMode);
                settings.ActiveConversationId = JsonHelpers.GetString(obj, "active_conversation_id", string.Empty);
                settings.SelectedGeminiModel = JsonHelpers.GetString(obj, "selected_gemini_model", string.Empty);
                settings.ActiveAiProvider = JsonHelpers.GetString(obj, "active_ai_provider", "local_rax");
                settings.SelectedLocalModel = JsonHelpers.GetString(obj, "selected_local_model", string.Empty);
                settings.LocalExecutionMode = JsonHelpers.GetString(obj, "local_execution_mode", "auto");
                settings.LocalContextLength = JsonHelpers.GetInt32(obj, "local_context_length", 2048);
                if (settings.LocalContextLength < 512 || settings.LocalContextLength > 4096)
                {
                    settings.LocalContextLength = 2048;
                }
                settings.AutoLoadLastModelOnStartup = JsonHelpers.GetBool(obj, "auto_load_last_model_on_startup", false);
                settings.SplitTerminalOpen = JsonHelpers.GetBool(obj, "split_terminal_open", false);
                settings.SelectedAgentId = JsonHelpers.GetString(obj, "selected_agent_id", "main");
                settings.PermissionPosture = JsonHelpers.GetString(obj, "permission_posture", "ask");
                settings.GeminiTemperature = JsonHelpers.GetDouble(obj, "gemini_temperature", settings.GeminiTemperature);
                settings.GeminiMaxOutputTokens = JsonHelpers.GetInt32(obj, "gemini_max_output_tokens", settings.GeminiMaxOutputTokens);
                settings.GeminiSystemInstruction = JsonHelpers.GetString(obj, "gemini_system_instruction", string.Empty);
                settings.GeminiStreamingEnabled = JsonHelpers.GetBool(obj, "gemini_streaming_enabled", settings.GeminiStreamingEnabled);
                settings.GitHubOAuthClientId = JsonHelpers.GetString(obj, "github_oauth_client_id", string.Empty);
                settings.GitHubOwner = JsonHelpers.GetString(obj, "github_owner", settings.GitHubOwner);
                settings.GitHubRepo = JsonHelpers.GetString(obj, "github_repo", settings.GitHubRepo);

                if (settings.GeminiTemperature < 0.0 || settings.GeminiTemperature > 2.0)
                {
                    settings.GeminiTemperature = 0.7;
                }
                if (settings.GeminiMaxOutputTokens < 64 || settings.GeminiMaxOutputTokens > 8192)
                {
                    settings.GeminiMaxOutputTokens = 2048;
                }

                JsonArray arr;
                if (JsonHelpers.TryGetArray(obj, "open_file_paths", out arr))
                {
                    for (uint i = 0; i < arr.Count; i++)
                    {
                        if (arr[(int)i].ValueType == JsonValueType.String)
                        {
                            string path = arr.GetStringAt(i);
                            if (!string.IsNullOrWhiteSpace(path))
                            {
                                settings.OpenFilePaths.Add(path);
                            }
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
                JsonHelpers.SetSafeString(obj, "language", settings.Language ?? "fr-FR");
                JsonHelpers.SetSafeString(obj, "density", settings.Density ?? "TV");
                JsonHelpers.SetSafeString(obj, "workspace_preset", settings.WorkspacePreset ?? "Mission");
                obj.SetNamedValue("reduced_motion", JsonValue.CreateBooleanValue(settings.ReducedMotion));
                obj.SetNamedValue("acrylic_enabled", JsonValue.CreateBooleanValue(settings.AcrylicEnabled));
                JsonHelpers.SetSafeString(obj, "device_portal_url", settings.DevicePortalUrl ?? string.Empty);
                obj.SetNamedValue("device_portal_allow_self_signed_cert", JsonValue.CreateBooleanValue(settings.DevicePortalAllowSelfSignedCert));
                JsonHelpers.SetSafeString(obj, "active_workspace_id", settings.ActiveWorkspaceId ?? "default");
                JsonHelpers.SetSafeString(obj, "active_project_name", settings.ActiveProjectName ?? string.Empty);
                JsonHelpers.SetSafeString(obj, "active_file_path", settings.ActiveFilePath ?? string.Empty);
                JsonHelpers.SetSafeString(obj, "active_section", settings.ActiveSection ?? "projects");
                JsonHelpers.SetSafeString(obj, "active_mode", settings.ActiveMode ?? "chat");
                JsonHelpers.SetSafeString(obj, "active_conversation_id", settings.ActiveConversationId ?? string.Empty);
                JsonHelpers.SetSafeString(obj, "selected_gemini_model", settings.SelectedGeminiModel ?? string.Empty);
                JsonHelpers.SetSafeString(obj, "active_ai_provider", settings.ActiveAiProvider ?? "local_rax");
                JsonHelpers.SetSafeString(obj, "selected_local_model", settings.SelectedLocalModel ?? string.Empty);
                JsonHelpers.SetSafeString(obj, "local_execution_mode", settings.LocalExecutionMode ?? "auto");
                JsonHelpers.SetSafeNumber(obj, "local_context_length", settings.LocalContextLength);
                obj.SetNamedValue("auto_load_last_model_on_startup", JsonValue.CreateBooleanValue(settings.AutoLoadLastModelOnStartup));
                obj.SetNamedValue("split_terminal_open", JsonValue.CreateBooleanValue(settings.SplitTerminalOpen));
                JsonHelpers.SetSafeString(obj, "selected_agent_id", settings.SelectedAgentId ?? "main");
                JsonHelpers.SetSafeString(obj, "permission_posture", settings.PermissionPosture ?? "ask");
                JsonHelpers.SetSafeNumber(obj, "gemini_temperature", settings.GeminiTemperature);
                JsonHelpers.SetSafeNumber(obj, "gemini_max_output_tokens", settings.GeminiMaxOutputTokens);
                JsonHelpers.SetSafeString(obj, "gemini_system_instruction", settings.GeminiSystemInstruction ?? string.Empty);
                obj.SetNamedValue("gemini_streaming_enabled", JsonValue.CreateBooleanValue(settings.GeminiStreamingEnabled));
                JsonHelpers.SetSafeString(obj, "github_oauth_client_id", settings.GitHubOAuthClientId ?? string.Empty);
                JsonHelpers.SetSafeString(obj, "github_owner", settings.GitHubOwner ?? "aizenprivai");
                JsonHelpers.SetSafeString(obj, "github_repo", settings.GitHubRepo ?? "XENON-Studio");

                JsonArray tabs = new JsonArray();
                if (settings.OpenFilePaths != null)
                {
                    for (int i = 0; i < settings.OpenFilePaths.Count; i++)
                    {
                        if (!string.IsNullOrWhiteSpace(settings.OpenFilePaths[i]))
                        {
                            tabs.Add(JsonValue.CreateStringValue(settings.OpenFilePaths[i]));
                        }
                    }
                }
                obj.SetNamedValue("open_file_paths", tabs);

                StorageFolder folder = ApplicationData.Current.LocalFolder;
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
    }
}

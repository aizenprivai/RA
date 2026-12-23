using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;
using Windows.Web.Http;
using XenonStudio.Xbox.Models;

namespace XenonStudio.Xbox.Services
{
    public sealed class GeminiDiscoveryResult
    {
        public bool Ok { get; set; }
        public long ElapsedMs { get; set; }
        public string StatusMessage { get; set; }
        public List<GeminiModelInfo> Models { get; set; } = new List<GeminiModelInfo>();
    }

    /// <summary>
    /// Official Google Gemini REST API model discovery (no hardcoded stale model IDs)
    /// with atomic LocalFolder cache persistence for restarts and offline inspection.
    /// Reads the API key directly from PasswordVault and never logs it.
    /// </summary>
    public static class GeminiDiscoveryService
    {
        private const string ModelsEndpoint = "https://generativelanguage.googleapis.com/v1beta/models";
        private const string CacheFileName = "gemini_models_cache.json";
        private const string CacheBackupName = "gemini_models_cache.json.bak";
        private const string CacheTempName = "gemini_models_cache.json.tmp";
        private static readonly SemaphoreSlim CacheLock = new SemaphoreSlim(1, 1);

        public static async Task<GeminiDiscoveryResult> FetchAvailableModelsAsync()
        {
            GeminiDiscoveryResult result = new GeminiDiscoveryResult();
            string apiKey = SecretsService.GetSecret(SecretsService.ResourceGemini);
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                result.Ok = false;
                result.StatusMessage = "No Gemini API key stored in PasswordVault.";
                return result;
            }

            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                using (HttpClient client = new HttpClient())
                {
                    client.DefaultRequestHeaders.Add("x-goog-api-key", apiKey);
                    Uri uri = new Uri(ModelsEndpoint);
                    HttpResponseMessage response = await client.GetAsync(uri);
                    sw.Stop();
                    result.ElapsedMs = sw.ElapsedMilliseconds;

                    if (!response.IsSuccessStatusCode)
                    {
                        result.Ok = false;
                        result.StatusMessage = string.Format("HTTP {0} {1}", (int)response.StatusCode, response.ReasonPhrase);
                        return result;
                    }

                    string body = await response.Content.ReadAsStringAsync();
                    JsonObject root;
                    if (!JsonObject.TryParse(body, out root) || !root.ContainsKey("models"))
                    {
                        result.Ok = false;
                        result.StatusMessage = "Unexpected response format from Gemini API.";
                        return result;
                    }

                    JsonArray modelsArr = root.GetNamedArray("models");
                    for (uint i = 0; i < modelsArr.Count; i++)
                    {
                        JsonObject m = modelsArr.GetObjectAt(i);
                        if (!SupportsGenerateContent(m))
                        {
                            continue;
                        }
                        GeminiModelInfo info = new GeminiModelInfo
                        {
                            Name = m.GetNamedString("name", string.Empty),
                            DisplayName = m.GetNamedString("displayName", string.Empty),
                            Description = m.GetNamedString("description", string.Empty),
                            InputTokenLimit = (long)m.GetNamedNumber("inputTokenLimit", 0),
                            OutputTokenLimit = (long)m.GetNamedNumber("outputTokenLimit", 0)
                        };
                        if (!string.IsNullOrEmpty(info.Name))
                        {
                            result.Models.Add(info);
                        }
                    }

                    result.Ok = true;
                    result.StatusMessage = string.Format("{0} models discovered in {1} ms", result.Models.Count, result.ElapsedMs);
                    await SaveCachedModelsAsync(result.Models);
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                result.ElapsedMs = sw.ElapsedMilliseconds;
                result.Ok = false;
                result.StatusMessage = ex.GetType().Name + ": " + ex.Message;
                await LocalDiagnosticsService.LogErrorAsync("GeminiDiscovery", ex.GetType().Name);
            }
            return result;
        }

        public static async Task<List<GeminiModelInfo>> LoadCachedModelsAsync()
        {
            await CacheLock.WaitAsync();
            try
            {
                List<GeminiModelInfo> primary = await TryReadCacheAsync(CacheFileName);
                if (primary != null)
                {
                    return primary;
                }
                List<GeminiModelInfo> backup = await TryReadCacheAsync(CacheBackupName);
                return backup ?? new List<GeminiModelInfo>();
            }
            finally
            {
                CacheLock.Release();
            }
        }

        public static async Task SaveCachedModelsAsync(List<GeminiModelInfo> models)
        {
            if (models == null)
            {
                return;
            }
            await CacheLock.WaitAsync();
            try
            {
                JsonObject root = new JsonObject();
                JsonHelpers.SetSafeString(root, "cached_at_utc", DateTimeOffset.UtcNow.ToString("O"));
                JsonArray arr = new JsonArray();
                for (int i = 0; i < models.Count; i++)
                {
                    GeminiModelInfo m = models[i];
                    if (m == null || string.IsNullOrWhiteSpace(m.Name))
                    {
                        continue;
                    }
                    JsonObject obj = new JsonObject();
                    JsonHelpers.SetSafeString(obj, "name", m.Name);
                    JsonHelpers.SetSafeString(obj, "display_name", m.DisplayName ?? string.Empty);
                    JsonHelpers.SetSafeString(obj, "description", m.Description ?? string.Empty);
                    JsonHelpers.SetSafeNumber(obj, "input_token_limit", m.InputTokenLimit);
                    JsonHelpers.SetSafeNumber(obj, "output_token_limit", m.OutputTokenLimit);
                    arr.Add(obj);
                }
                root.SetNamedValue("models", arr);

                StorageFolder folder = ApplicationData.Current.LocalFolder;
                StorageFile tmp = await folder.CreateFileAsync(CacheTempName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(tmp, root.Stringify());
                IStorageItem cur = await folder.TryGetItemAsync(CacheFileName);
                StorageFile curFile = cur as StorageFile;
                if (curFile != null)
                {
                    await curFile.CopyAsync(folder, CacheBackupName, NameCollisionOption.ReplaceExisting);
                }
                await tmp.RenameAsync(CacheFileName, NameCollisionOption.ReplaceExisting);
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("GeminiDiscovery.SaveCache", ex.Message);
            }
            finally
            {
                CacheLock.Release();
            }
        }

        private static async Task<List<GeminiModelInfo>> TryReadCacheAsync(string fileName)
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
                JsonObject root;
                JsonArray arr;
                if (!JsonObject.TryParse(raw, out root) || !JsonHelpers.TryGetArray(root, "models", out arr))
                {
                    return null;
                }
                List<GeminiModelInfo> list = new List<GeminiModelInfo>();
                for (uint i = 0; i < arr.Count; i++)
                {
                    if (arr[(int)i].ValueType != JsonValueType.Object)
                    {
                        continue;
                    }
                    JsonObject o = arr.GetObjectAt(i);
                    string name = JsonHelpers.GetString(o, "name");
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }
                    list.Add(new GeminiModelInfo
                    {
                        Name = name,
                        DisplayName = JsonHelpers.GetString(o, "display_name"),
                        Description = JsonHelpers.GetString(o, "description"),
                        InputTokenLimit = JsonHelpers.GetInt64(o, "input_token_limit"),
                        OutputTokenLimit = JsonHelpers.GetInt64(o, "output_token_limit")
                    });
                }
                return list;
            }
            catch
            {
                return null;
            }
        }

        private static bool SupportsGenerateContent(JsonObject modelObj)
        {
            if (!modelObj.ContainsKey("supportedGenerationMethods"))
            {
                return false;
            }
            JsonArray methods = modelObj.GetNamedArray("supportedGenerationMethods");
            for (uint i = 0; i < methods.Count; i++)
            {
                if (string.Equals(methods.GetStringAt(i), "generateContent", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }
    }
}

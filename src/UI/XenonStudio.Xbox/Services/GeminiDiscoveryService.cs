using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Windows.Data.Json;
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
    /// Official Google Gemini REST API model discovery (no hardcoded stale model IDs).
    /// Reads the API key directly from PasswordVault and never logs it.
    /// </summary>
    public static class GeminiDiscoveryService
    {
        private const string ModelsEndpoint = "https://generativelanguage.googleapis.com/v1beta/models";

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

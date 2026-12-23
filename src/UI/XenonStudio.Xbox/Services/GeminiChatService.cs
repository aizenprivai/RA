using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.Web.Http;
using Windows.Web.Http.Filters;
using XenonStudio.Xbox.Models;

namespace XenonStudio.Xbox.Services
{
    /// <summary>
    /// Official Google Gemini REST client (unary generateContent + cancellable SSE streaming).
    /// Enforces explicit user disclosure before attaching workspace files, tracks real
    /// usageMetadata token counts, and stores request history atomically in LocalFolder.
    /// </summary>
    public static class GeminiChatService
    {
        private const string BaseUrl = "https://generativelanguage.googleapis.com/v1beta/";
        private const string HistoryFileName = "gemini_history.json";
        private const string HistoryBackupName = "gemini_history.json.bak";
        private const string HistoryTempName = "gemini_history.json.tmp";
        private const int MaxHistoryEntries = 100;
        private const int MaxAttachedBytes = 131072; // 128 KB safeguard

        private static readonly Regex ModelNameRegex = new Regex("^[A-Za-z0-9._/-]+$");
        private static readonly SemaphoreSlim HistoryLock = new SemaphoreSlim(1, 1);

        public static string BuildDisclosureSummary(string model, List<GeminiFileContextItem> files)
        {
            int totalBytes = files.Sum(f => f.ByteSize);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Destination : generativelanguage.googleapis.com");
            sb.AppendLine("Modèle      : " + NormalizeModelName(model));
            sb.AppendLine("Volume      : " + totalBytes + " octets (" + files.Count + " fichier(s))");
            for (int i = 0; i < files.Count; i++)
            {
                sb.AppendLine("  - " + files[i].RelativePath + " (" + files[i].ByteSize + " o)");
            }
            return sb.ToString().TrimEnd();
        }

        private static string NormalizeModelName(string raw)
        {
            string trimmed = (raw ?? string.Empty).Trim();
            if (!trimmed.StartsWith("models/", StringComparison.Ordinal))
            {
                trimmed = "models/" + trimmed;
            }
            return trimmed;
        }

        private static string BuildPayloadJson(GeminiChatRequest req)
        {
            JsonObject root = new JsonObject();

            if (!string.IsNullOrWhiteSpace(req.SystemInstruction))
            {
                JsonObject sysInst = new JsonObject();
                JsonArray sysParts = new JsonArray();
                JsonObject sysPart = new JsonObject();
                JsonHelpers.SetSafeString(sysPart, "text", req.SystemInstruction.Trim());
                sysParts.Add(sysPart);
                sysInst.SetNamedValue("parts", sysParts);
                root.SetNamedValue("systemInstruction", sysInst);
            }

            StringBuilder userText = new StringBuilder();
            if (req.AttachedFiles != null && req.AttachedFiles.Count > 0)
            {
                userText.AppendLine("--- Contexte projet autorisé ---");
                for (int i = 0; i < req.AttachedFiles.Count; i++)
                {
                    GeminiFileContextItem f = req.AttachedFiles[i];
                    userText.AppendLine("### Fichier : " + f.RelativePath);
                    userText.AppendLine(f.Content ?? string.Empty);
                    userText.AppendLine();
                }
                userText.AppendLine("--- Demande ---");
            }
            userText.Append(req.Prompt ?? string.Empty);

            JsonArray contents = new JsonArray();

            // Emit prior multi-turn conversation history with clean user/model alternation.
            string lastRole = null;
            if (req.HistoryTurns != null && req.HistoryTurns.Count > 0)
            {
                for (int i = 0; i < req.HistoryTurns.Count; i++)
                {
                    GeminiMessageTurn h = req.HistoryTurns[i];
                    if (h == null || string.IsNullOrWhiteSpace(h.Text)) continue;
                    string role = string.Equals(h.Role, "model", StringComparison.OrdinalIgnoreCase) ? "model" : "user";
                    if (string.Equals(lastRole, role, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    JsonObject hTurn = new JsonObject();
                    JsonHelpers.SetSafeString(hTurn, "role", role);
                    JsonArray hParts = new JsonArray();
                    JsonObject hPart = new JsonObject();
                    JsonHelpers.SetSafeString(hPart, "text", h.Text);
                    hParts.Add(hPart);
                    hTurn.SetNamedValue("parts", hParts);
                    contents.Add(hTurn);
                    lastRole = role;
                }
            }

            // If history ended on a user turn (e.g. previous failure), merge cleanly or trim trailing user turn
            // so the new user prompt never violates Gemini's alternating turn contract.
            if (string.Equals(lastRole, "user", StringComparison.Ordinal) && contents.Count > 0)
            {
                contents.RemoveAt((int)contents.Count - 1);
            }

            JsonObject turn = new JsonObject();
            JsonHelpers.SetSafeString(turn, "role", "user");
            JsonArray parts = new JsonArray();
            JsonObject part = new JsonObject();
            JsonHelpers.SetSafeString(part, "text", userText.ToString());
            parts.Add(part);
            turn.SetNamedValue("parts", parts);
            contents.Add(turn);
            root.SetNamedValue("contents", contents);

            double temp = req.Temperature;
            if (double.IsNaN(temp) || double.IsInfinity(temp) || temp < 0.0) temp = 0.0;
            if (temp > 2.0) temp = 2.0;
            int maxTok = req.MaxOutputTokens < 1 ? 1024 : req.MaxOutputTokens;

            JsonObject genCfg = new JsonObject();
            JsonHelpers.SetSafeNumber(genCfg, "temperature", temp);
            JsonHelpers.SetSafeNumber(genCfg, "maxOutputTokens", maxTok);
            root.SetNamedValue("generationConfig", genCfg);

            return root.Stringify();
        }

        private static GeminiChatResult ValidateRequest(GeminiChatRequest req, out string apiKey, out string modelName)
        {
            apiKey = SecretsService.GetSecret(SecretsService.ResourceGemini);
            modelName = NormalizeModelName(req != null ? req.Model : string.Empty);

            if (req == null || string.IsNullOrWhiteSpace(req.Prompt))
            {
                return new GeminiChatResult { Ok = false, ErrorMessage = "Le prompt est vide." };
            }
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                return new GeminiChatResult { Ok = false, ErrorMessage = "Aucune clé API Gemini dans PasswordVault." };
            }
            if (string.IsNullOrWhiteSpace(req.Model) || !ModelNameRegex.IsMatch(modelName))
            {
                return new GeminiChatResult { Ok = false, ErrorMessage = "Sélectionnez d'abord un modèle Gemini valide." };
            }
            if (req.AttachedFiles != null && req.AttachedFiles.Count > 0)
            {
                int total = req.AttachedFiles.Sum(f => f.ByteSize);
                if (total > MaxAttachedBytes)
                {
                    return new GeminiChatResult
                    {
                        Ok = false,
                        ErrorMessage = "Contexte joint trop volumineux (" + total + " o > 128 Ko)."
                    };
                }
                if (!req.UserApprovedContextDisclosure)
                {
                    return new GeminiChatResult
                    {
                        Ok = false,
                        RequiresContextDisclosure = true,
                        DisclosureSummary = BuildDisclosureSummary(modelName, req.AttachedFiles)
                    };
                }
            }
            return null;
        }

        public static async Task<GeminiChatResult> GenerateAsync(GeminiChatRequest req, CancellationToken ct)
        {
            string apiKey;
            string modelName;
            GeminiChatResult validationError = ValidateRequest(req, out apiKey, out modelName);
            if (validationError != null)
            {
                return validationError;
            }

            GeminiChatResult result = new GeminiChatResult();
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                using (HttpBaseProtocolFilter filter = new HttpBaseProtocolFilter())
                using (HttpClient client = new HttpClient(filter))
                {
                    filter.AllowUI = false;
                    Uri uri = new Uri(BaseUrl + modelName + ":generateContent");
                    HttpRequestMessage httpReq = new HttpRequestMessage(HttpMethod.Post, uri);
                    httpReq.Headers.Add("x-goog-api-key", apiKey);
                    httpReq.Content = new HttpStringContent(
                        BuildPayloadJson(req),
                        Windows.Storage.Streams.UnicodeEncoding.Utf8,
                        "application/json");

                    using (HttpResponseMessage resp = await client.SendRequestAsync(httpReq).AsTask(ct))
                    {
                        sw.Stop();
                        result.ElapsedMs = sw.ElapsedMilliseconds;
                        string body = await resp.Content.ReadAsStringAsync().AsTask(ct);
                        if (!resp.IsSuccessStatusCode)
                        {
                            result.Ok = false;
                            result.ErrorMessage = ExtractErrorMessage(body, (int)resp.StatusCode, resp.ReasonPhrase);
                        }
                        else
                        {
                            ParseChunkJson(body, result, null);
                            result.Ok = true;
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                sw.Stop();
                result.ElapsedMs = sw.ElapsedMilliseconds;
                result.Cancelled = true;
                result.ErrorMessage = "Requête annulée.";
            }
            catch (Exception ex)
            {
                sw.Stop();
                result.ElapsedMs = sw.ElapsedMilliseconds;
                result.Ok = false;
                result.ErrorMessage = ex.GetType().Name + ": " + ex.Message;
            }

            await AppendHistoryAsync(req, modelName, result);
            return result;
        }

        public static async Task<GeminiChatResult> StreamGenerateAsync(
            GeminiChatRequest req,
            Action<string> onDelta,
            CancellationToken ct)
        {
            string apiKey;
            string modelName;
            GeminiChatResult validationError = ValidateRequest(req, out apiKey, out modelName);
            if (validationError != null)
            {
                return validationError;
            }

            GeminiChatResult result = new GeminiChatResult();
            StringBuilder fullText = new StringBuilder();
            Stopwatch sw = Stopwatch.StartNew();

            try
            {
                using (HttpBaseProtocolFilter filter = new HttpBaseProtocolFilter())
                using (HttpClient client = new HttpClient(filter))
                {
                    filter.AllowUI = false;
                    Uri uri = new Uri(BaseUrl + modelName + ":streamGenerateContent?alt=sse");
                    HttpRequestMessage httpReq = new HttpRequestMessage(HttpMethod.Post, uri);
                    httpReq.Headers.Add("x-goog-api-key", apiKey);
                    httpReq.Content = new HttpStringContent(
                        BuildPayloadJson(req),
                        Windows.Storage.Streams.UnicodeEncoding.Utf8,
                        "application/json");

                    using (HttpResponseMessage resp = await client
                        .SendRequestAsync(httpReq, HttpCompletionOption.ResponseHeadersRead)
                        .AsTask(ct))
                    {
                        if (!resp.IsSuccessStatusCode)
                        {
                            sw.Stop();
                            result.ElapsedMs = sw.ElapsedMilliseconds;
                            string errBody = await resp.Content.ReadAsStringAsync().AsTask(ct);
                            result.Ok = false;
                            result.ErrorMessage = ExtractErrorMessage(errBody, (int)resp.StatusCode, resp.ReasonPhrase);
                        }
                        else
                        {
                            using (IInputStream input = await resp.Content.ReadAsInputStreamAsync().AsTask(ct))
                            {
                                Windows.Storage.Streams.Buffer chunkBuf = new Windows.Storage.Streams.Buffer(4096);
                                Decoder decoder = Encoding.UTF8.GetDecoder();
                                StringBuilder lineAccum = new StringBuilder();

                                while (true)
                                {
                                    ct.ThrowIfCancellationRequested();
                                    IBuffer readBuf = await input.ReadAsync(chunkBuf, 4096, InputStreamOptions.Partial).AsTask(ct);
                                    if (readBuf == null || readBuf.Length == 0)
                                    {
                                        break;
                                    }

                                    byte[] raw = new byte[readBuf.Length];
                                    using (DataReader dr = DataReader.FromBuffer(readBuf))
                                    {
                                        dr.ReadBytes(raw);
                                    }
                                    char[] chars = new char[decoder.GetCharCount(raw, 0, raw.Length)];
                                    int decoded = decoder.GetChars(raw, 0, raw.Length, chars, 0);
                                    lineAccum.Append(chars, 0, decoded);

                                    string current = lineAccum.ToString();
                                    int nlIdx;
                                    while ((nlIdx = current.IndexOf('\n')) >= 0)
                                    {
                                        string line = current.Substring(0, nlIdx).TrimEnd('\r');
                                        current = current.Substring(nlIdx + 1);
                                        if (line.StartsWith("data:", StringComparison.Ordinal))
                                        {
                                            string jsonPart = line.Substring(5).Trim();
                                            if (jsonPart.Length > 0 && jsonPart != "[DONE]")
                                            {
                                                string delta = ParseChunkJson(jsonPart, result, onDelta);
                                                if (!string.IsNullOrEmpty(delta))
                                                {
                                                    fullText.Append(delta);
                                                }
                                            }
                                        }
                                    }
                                    lineAccum.Clear();
                                    lineAccum.Append(current);
                                }

                                // Flush trailing SSE line if present
                                string tail = lineAccum.ToString().Trim();
                                if (tail.StartsWith("data:", StringComparison.Ordinal))
                                {
                                    string jsonPart = tail.Substring(5).Trim();
                                    if (jsonPart.Length > 0 && jsonPart != "[DONE]")
                                    {
                                        string delta = ParseChunkJson(jsonPart, result, onDelta);
                                        if (!string.IsNullOrEmpty(delta))
                                        {
                                            fullText.Append(delta);
                                        }
                                    }
                                }
                            }

                            sw.Stop();
                            result.ElapsedMs = sw.ElapsedMilliseconds;
                            result.ResponseText = fullText.ToString();
                            result.Ok = true;
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                sw.Stop();
                result.ElapsedMs = sw.ElapsedMilliseconds;
                result.ResponseText = fullText.ToString();
                result.Cancelled = true;
                result.ErrorMessage = "Streaming annulé.";
            }
            catch (Exception ex)
            {
                sw.Stop();
                result.ElapsedMs = sw.ElapsedMilliseconds;
                result.ResponseText = fullText.ToString();
                result.Ok = false;
                result.ErrorMessage = ex.GetType().Name + ": " + ex.Message;
            }

            await AppendHistoryAsync(req, modelName, result);
            return result;
        }

        private static string ParseChunkJson(string jsonText, GeminiChatResult target, Action<string> onDelta)
        {
            JsonObject root;
            if (!JsonObject.TryParse(jsonText, out root))
            {
                return string.Empty;
            }

            StringBuilder deltaBuilder = new StringBuilder();
            JsonArray candidates;
            if (JsonHelpers.TryGetArray(root, "candidates", out candidates) && candidates.Count > 0)
            {
                JsonObject cand = candidates.GetObjectAt(0);
                string finish = JsonHelpers.GetString(cand, "finishReason");
                if (!string.IsNullOrEmpty(finish))
                {
                    target.FinishReason = finish;
                }
                JsonObject content;
                JsonArray parts;
                if (JsonHelpers.TryGetObject(cand, "content", out content) &&
                    JsonHelpers.TryGetArray(content, "parts", out parts))
                {
                    for (uint i = 0; i < parts.Count; i++)
                    {
                        JsonObject part = parts.GetObjectAt(i);
                        string txt = JsonHelpers.GetString(part, "text");
                        if (!string.IsNullOrEmpty(txt))
                        {
                            deltaBuilder.Append(txt);
                        }
                    }
                }
            }

            JsonObject usage;
            if (JsonHelpers.TryGetObject(root, "usageMetadata", out usage))
            {
                target.PromptTokenCount = JsonHelpers.GetInt64(usage, "promptTokenCount", target.PromptTokenCount);
                target.CandidatesTokenCount = JsonHelpers.GetInt64(usage, "candidatesTokenCount", target.CandidatesTokenCount);
                target.TotalTokenCount = JsonHelpers.GetInt64(usage, "totalTokenCount", target.TotalTokenCount);
            }

            string delta = deltaBuilder.ToString();
            if (onDelta == null && !string.IsNullOrEmpty(delta))
            {
                target.ResponseText = (target.ResponseText ?? string.Empty) + delta;
            }
            if (onDelta != null && !string.IsNullOrEmpty(delta))
            {
                onDelta(delta);
            }
            return delta;
        }

        private static string ExtractErrorMessage(string body, int statusCode, string reason)
        {
            JsonObject root;
            JsonObject errObj;
            if (JsonObject.TryParse(body, out root) && JsonHelpers.TryGetObject(root, "error", out errObj))
            {
                string msg = JsonHelpers.GetString(errObj, "message");
                if (!string.IsNullOrEmpty(msg))
                {
                    return "HTTP " + statusCode + " — " + msg;
                }
            }
            return "HTTP " + statusCode + " " + (reason ?? string.Empty);
        }

        public static async Task<List<GeminiHistoryEntry>> LoadHistoryAsync()
        {
            List<GeminiHistoryEntry> primary = await TryReadHistoryAsync(HistoryFileName);
            if (primary != null)
            {
                return primary;
            }
            List<GeminiHistoryEntry> bak = await TryReadHistoryAsync(HistoryBackupName);
            return bak ?? new List<GeminiHistoryEntry>();
        }

        private static async Task<List<GeminiHistoryEntry>> TryReadHistoryAsync(string fileName)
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
                if (!JsonObject.TryParse(raw, out root) || !JsonHelpers.TryGetArray(root, "entries", out arr))
                {
                    return new List<GeminiHistoryEntry>();
                }
                List<GeminiHistoryEntry> list = new List<GeminiHistoryEntry>();
                for (uint i = 0; i < arr.Count; i++)
                {
                    JsonObject o = arr.GetObjectAt(i);
                    GeminiHistoryEntry e = new GeminiHistoryEntry
                    {
                        Id = JsonHelpers.GetString(o, "id"),
                        TimestampUtc = JsonHelpers.GetString(o, "timestamp_utc"),
                        Model = JsonHelpers.GetString(o, "model"),
                        AgentId = JsonHelpers.GetString(o, "agent_id"),
                        Prompt = JsonHelpers.GetString(o, "prompt"),
                        ResponseText = JsonHelpers.GetString(o, "response_text"),
                        PromptTokenCount = JsonHelpers.GetInt64(o, "prompt_tokens"),
                        CandidatesTokenCount = JsonHelpers.GetInt64(o, "candidates_tokens"),
                        TotalTokenCount = JsonHelpers.GetInt64(o, "total_tokens"),
                        ElapsedMs = JsonHelpers.GetInt64(o, "elapsed_ms"),
                        FinishReason = JsonHelpers.GetString(o, "finish_reason"),
                        Ok = JsonHelpers.GetBool(o, "ok"),
                        Cancelled = JsonHelpers.GetBool(o, "cancelled"),
                        ErrorMessage = JsonHelpers.GetString(o, "error_message")
                    };
                    JsonArray paths;
                    if (JsonHelpers.TryGetArray(o, "attached_paths", out paths))
                    {
                        for (uint j = 0; j < paths.Count; j++)
                        {
                            e.AttachedRelativePaths.Add(paths.GetStringAt(j));
                        }
                    }
                    list.Add(e);
                }
                return list;
            }
            catch
            {
                return null;
            }
        }

        private static async Task AppendHistoryAsync(GeminiChatRequest req, string modelName, GeminiChatResult res)
        {
            GeminiHistoryEntry entry = new GeminiHistoryEntry
            {
                Id = Guid.NewGuid().ToString("N").Substring(0, 10),
                TimestampUtc = DateTimeOffset.UtcNow.ToString("O"),
                Model = modelName,
                AgentId = string.IsNullOrEmpty(req.AgentId) ? "main" : req.AgentId,
                Prompt = req.Prompt ?? string.Empty,
                ResponseText = res.ResponseText ?? string.Empty,
                AttachedRelativePaths = req.AttachedFiles != null
                    ? req.AttachedFiles.Select(f => f.RelativePath).ToList()
                    : new List<string>(),
                PromptTokenCount = res.PromptTokenCount,
                CandidatesTokenCount = res.CandidatesTokenCount,
                TotalTokenCount = res.TotalTokenCount,
                ElapsedMs = res.ElapsedMs,
                FinishReason = res.FinishReason ?? string.Empty,
                Ok = res.Ok,
                Cancelled = res.Cancelled,
                ErrorMessage = res.ErrorMessage ?? string.Empty
            };

            await HistoryLock.WaitAsync();
            try
            {
                List<GeminiHistoryEntry> list = await LoadHistoryAsync();
                list.Add(entry);
                await SaveHistoryInternalAsync(list);
            }
            catch
            {
                // Ignore history write failure.
            }
            finally
            {
                HistoryLock.Release();
            }
        }

        public static async Task ClearHistoryAsync()
        {
            await HistoryLock.WaitAsync();
            try
            {
                await SaveHistoryInternalAsync(new List<GeminiHistoryEntry>());
            }
            finally
            {
                HistoryLock.Release();
            }
        }

        private static async Task SaveHistoryInternalAsync(List<GeminiHistoryEntry> entries)
        {
            JsonObject root = new JsonObject();
            JsonArray arr = new JsonArray();
            int start = entries.Count > MaxHistoryEntries ? entries.Count - MaxHistoryEntries : 0;
            for (int i = start; i < entries.Count; i++)
            {
                GeminiHistoryEntry e = entries[i];
                JsonObject o = new JsonObject();
                JsonHelpers.SetSafeString(o, "id", e.Id);
                JsonHelpers.SetSafeString(o, "timestamp_utc", e.TimestampUtc);
                JsonHelpers.SetSafeString(o, "model", e.Model);
                JsonHelpers.SetSafeString(o, "agent_id", e.AgentId);
                JsonHelpers.SetSafeString(o, "prompt", e.Prompt);
                JsonHelpers.SetSafeString(o, "response_text", e.ResponseText);
                JsonHelpers.SetSafeNumber(o, "prompt_tokens", e.PromptTokenCount);
                JsonHelpers.SetSafeNumber(o, "candidates_tokens", e.CandidatesTokenCount);
                JsonHelpers.SetSafeNumber(o, "total_tokens", e.TotalTokenCount);
                JsonHelpers.SetSafeNumber(o, "elapsed_ms", e.ElapsedMs);
                JsonHelpers.SetSafeString(o, "finish_reason", e.FinishReason);
                o.SetNamedValue("ok", JsonValue.CreateBooleanValue(e.Ok));
                o.SetNamedValue("cancelled", JsonValue.CreateBooleanValue(e.Cancelled));
                JsonHelpers.SetSafeString(o, "error_message", e.ErrorMessage);
                JsonArray paths = new JsonArray();
                for (int j = 0; j < e.AttachedRelativePaths.Count; j++)
                {
                    paths.Add(JsonValue.CreateStringValue(e.AttachedRelativePaths[j]));
                }
                o.SetNamedValue("attached_paths", paths);
                arr.Add(o);
            }
            root.SetNamedValue("entries", arr);

            StorageFolder folder = ApplicationData.Current.LocalFolder;
            StorageFile tmp = await folder.CreateFileAsync(HistoryTempName, CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(tmp, root.Stringify());
            IStorageItem cur = await folder.TryGetItemAsync(HistoryFileName);
            StorageFile curFile = cur as StorageFile;
            if (curFile != null)
            {
                await curFile.CopyAsync(folder, HistoryBackupName, NameCollisionOption.ReplaceExisting);
            }
            await tmp.RenameAsync(HistoryFileName, NameCollisionOption.ReplaceExisting);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.Web.Http;
using Windows.Web.Http.Headers;

namespace XenonStudio.Xbox.Services.AI
{
    public sealed class RaxCatalogModel
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string RepoId { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string DownloadUrl { get; set; } = string.Empty;
        public double ApproxSizeMb { get; set; }
        public string Quantization { get; set; } = "Q4_K_M";
        public string SeriesSFit { get; set; } = "OK";
        public string SeriesXFit { get; set; } = "OK";
        public string BenchmarkNote { get; set; } = string.Empty;

        public string TitleLine
        {
            get
            {
                string sizeStr = ApproxSizeMb >= 1024.0
                    ? string.Format("{0:0.2} Go", ApproxSizeMb / 1024.0)
                    : (ApproxSizeMb > 0 ? string.Format("{0:0} Mo", ApproxSizeMb) : "GGUF");
                return string.Format("{0} · {1} · {2}", DisplayName, Quantization, sizeStr);
            }
        }

        public string FitDetailLine
        {
            get
            {
                string note = string.IsNullOrEmpty(BenchmarkNote) ? string.Empty : (" · " + BenchmarkNote);
                return string.Format("Series S : {0}  |  Series X : {1}{2}", SeriesSFit, SeriesXFit, note);
            }
        }

        public string DisplayLine
        {
            get { return TitleLine + " — " + FitDetailLine; }
        }
    }

    public sealed class RaxDownloadProgress
    {
        public ulong BytesReceived { get; set; }
        public ulong TotalBytes { get; set; }
        public double Percent { get; set; }
        public double SpeedMbPerSec { get; set; }
        public string StatusText { get; set; } = string.Empty;
    }

    public sealed class RaxDownloadResult
    {
        public bool Ok { get; set; }
        public bool Cancelled { get; set; }
        public string FileName { get; set; } = string.Empty;
        public string LocalPath { get; set; } = string.Empty;
        public ulong BytesWritten { get; set; }
        public string ErrorMessage { get; set; } = string.Empty;
    }

    /// <summary>
    /// AppContainer-safe HuggingFace GGUF discovery and streaming downloader into
    /// <c>LocalFolder/models/</c>. Uses <c>Windows.Web.Http.HttpClient</c> and optional
    /// HuggingFace tokens from <c>PasswordVault</c>.
    /// </summary>
    public static class RaxModelDownloadService
    {
        public static List<RaxCatalogModel> GetCuratedXboxCatalog()
        {
            return new List<RaxCatalogModel>
            {
                new RaxCatalogModel
                {
                    Id = "qwen25-0.5b-q4km",
                    DisplayName = "Qwen2.5-0.5B-Instruct",
                    RepoId = "Qwen/Qwen2.5-0.5B-Instruct-GGUF",
                    FileName = "qwen2.5-0.5b-instruct-q4_k_m.gguf",
                    DownloadUrl = "https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/main/qwen2.5-0.5b-instruct-q4_k_m.gguf",
                    ApproxSizeMb = 469,
                    Quantization = "Q4_K_M",
                    SeriesSFit = "Vérifié (33.7 tok/s GPU)",
                    SeriesXFit = "Excellent (est.)",
                    BenchmarkNote = "Testé sur Xbox Series S"
                },
                new RaxCatalogModel
                {
                    Id = "qwen25-coder-1.5b-q4km",
                    DisplayName = "Qwen2.5-Coder-1.5B-Instruct",
                    RepoId = "Qwen/Qwen2.5-Coder-1.5B-Instruct-GGUF",
                    FileName = "qwen2.5-coder-1.5b-instruct-q4_k_m.gguf",
                    DownloadUrl = "https://huggingface.co/Qwen/Qwen2.5-Coder-1.5B-Instruct-GGUF/resolve/main/qwen2.5-coder-1.5b-instruct-q4_k_m.gguf",
                    ApproxSizeMb = 1065,
                    Quantization = "Q4_K_M",
                    SeriesSFit = "Vérifié (16.4 tok/s GPU)",
                    SeriesXFit = "Excellent (est.)",
                    BenchmarkNote = "Meilleur équilibre Code Series S"
                },
                new RaxCatalogModel
                {
                    Id = "llama32-1b-q4km",
                    DisplayName = "Llama-3.2-1B-Instruct",
                    RepoId = "bartowski/Llama-3.2-1B-Instruct-GGUF",
                    FileName = "Llama-3.2-1B-Instruct-Q4_K_M.gguf",
                    DownloadUrl = "https://huggingface.co/bartowski/Llama-3.2-1B-Instruct-GGUF/resolve/main/Llama-3.2-1B-Instruct-Q4_K_M.gguf",
                    ApproxSizeMb = 808,
                    Quantization = "Q4_K_M",
                    SeriesSFit = "Recommandé (Game Mode)",
                    SeriesXFit = "Excellent (est.)",
                    BenchmarkNote = "Général rapide"
                },
                new RaxCatalogModel
                {
                    Id = "qwen25-coder-3b-q4km",
                    DisplayName = "Qwen2.5-Coder-3B-Instruct",
                    RepoId = "Qwen/Qwen2.5-Coder-3B-Instruct-GGUF",
                    FileName = "qwen2.5-coder-3b-instruct-q4_k_m.gguf",
                    DownloadUrl = "https://huggingface.co/Qwen/Qwen2.5-Coder-3B-Instruct-GGUF/resolve/main/qwen2.5-coder-3b-instruct-q4_k_m.gguf",
                    ApproxSizeMb = 1975,
                    Quantization = "Q4_K_M",
                    SeriesSFit = "Limite (3.8 Go GPU)",
                    SeriesXFit = "Recommandé (est.)",
                    BenchmarkNote = "Code avancé"
                },
                new RaxCatalogModel
                {
                    Id = "qwen25-coder-7b-q4km",
                    DisplayName = "Qwen2.5-Coder-7B-Instruct",
                    RepoId = "Qwen/Qwen2.5-Coder-7B-Instruct-GGUF",
                    FileName = "qwen2.5-coder-7b-instruct-q4_k_m.gguf",
                    DownloadUrl = "https://huggingface.co/Qwen/Qwen2.5-Coder-7B-Instruct-GGUF/resolve/main/qwen2.5-coder-7b-instruct-q4_k_m.gguf",
                    ApproxSizeMb = 4790,
                    Quantization = "Q4_K_M",
                    SeriesSFit = "Trop grand (Series S)",
                    SeriesXFit = "Series X (est. ~10 Go)",
                    BenchmarkNote = "Series X uniquement"
                }
            };
        }

        public static string EvaluateSeriesSFit(ulong bytes)
        {
            double mb = bytes / (1024.0 * 1024.0);
            if (mb <= 1400.0) return "Series S OK";
            if (mb <= 2300.0) return "Series S (serré)";
            return "Series X requis";
        }

        public static string EvaluateSeriesXFit(ulong bytes)
        {
            double mb = bytes / (1024.0 * 1024.0);
            if (mb <= 5800.0) return "Series X OK (est.)";
            return "Dépasse Xbox";
        }

        public static async Task<List<RaxCatalogModel>> SearchHuggingFaceGgufAsync(string query, CancellationToken ct)
        {
            List<RaxCatalogModel> results = new List<RaxCatalogModel>();
            string q = (query ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(q))
            {
                return GetCuratedXboxCatalog();
            }

            using (HttpClient client = CreateClient())
            {
                string searchUrl = "https://huggingface.co/api/models?search=" +
                    Uri.EscapeDataString(q) + "&filter=gguf&sort=downloads&direction=-1&limit=6";
                HttpResponseMessage resp = await client.GetAsync(new Uri(searchUrl)).AsTask(ct);
                if (!resp.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException("HuggingFace API HTTP " + (int)resp.StatusCode);
                }

                string raw = await resp.Content.ReadAsStringAsync().AsTask(ct);
                JsonArray arr;
                if (!JsonArray.TryParse(raw, out arr))
                {
                    return results;
                }

                int maxRepos = Math.Min((int)arr.Count, 5);
                for (int i = 0; i < maxRepos; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (arr[i].ValueType != JsonValueType.Object) continue;
                    JsonObject repoObj = arr[i].GetObject();
                    string repoId = JsonHelpers.GetString(repoObj, "id", string.Empty);
                    if (string.IsNullOrEmpty(repoId)) continue;

                    try
                    {
                        string detailUrl = "https://huggingface.co/api/models/" + repoId;
                        HttpResponseMessage dResp = await client.GetAsync(new Uri(detailUrl)).AsTask(ct);
                        if (!dResp.IsSuccessStatusCode) continue;
                        string dRaw = await dResp.Content.ReadAsStringAsync().AsTask(ct);
                        JsonObject detail;
                        JsonArray siblings;
                        if (!JsonObject.TryParse(dRaw, out detail) || !JsonHelpers.TryGetArray(detail, "siblings", out siblings))
                        {
                            continue;
                        }

                        List<string> ggufFiles = new List<string>();
                        for (uint s = 0; s < siblings.Count; s++)
                        {
                            if (siblings[(int)s].ValueType != JsonValueType.Object) continue;
                            string rfn = JsonHelpers.GetString(siblings[(int)s].GetObject(), "rfilename", string.Empty);
                            if (rfn.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) && !rfn.Contains("/"))
                            {
                                ggufFiles.Add(rfn);
                            }
                        }

                        // Prioritize Q4_K_M, Q4_0, Q5_0, Q6_K files (max 2 per repo to stay clean)
                        IEnumerable<string> ordered = ggufFiles
                            .OrderByDescending(f => f.IndexOf("q4_k_m", StringComparison.OrdinalIgnoreCase) >= 0 ? 3 :
                                                   (f.IndexOf("q4_0", StringComparison.OrdinalIgnoreCase) >= 0 ? 2 :
                                                   (f.IndexOf("q5_0", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0)))
                            .Take(2);

                        foreach (string fn in ordered)
                        {
                            results.Add(new RaxCatalogModel
                            {
                                Id = repoId + ":" + fn,
                                DisplayName = repoId.Contains("/") ? repoId.Substring(repoId.IndexOf('/') + 1) : repoId,
                                RepoId = repoId,
                                FileName = fn,
                                DownloadUrl = "https://huggingface.co/" + repoId + "/resolve/main/" + Uri.EscapeDataString(fn),
                                ApproxSizeMb = 0,
                                Quantization = ExtractQuantLabel(fn),
                                SeriesSFit = "HF GGUF",
                                SeriesXFit = "HF GGUF",
                                BenchmarkNote = fn
                            });
                        }
                    }
                    catch
                    {
                        // Skip individual repo lookup failures gracefully
                    }
                }
            }
            return results;
        }

        public static async Task<RaxDownloadResult> DownloadModelAsync(
            string url,
            string targetFileName,
            Action<RaxDownloadProgress> onProgress,
            CancellationToken ct)
        {
            RaxDownloadResult res = new RaxDownloadResult();
            string cleanUrl = (url ?? string.Empty).Trim();
            if (!cleanUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                res.ErrorMessage = "Seules les URL HTTPS légitimes sont autorisées.";
                return res;
            }

            string fileName = SanitizeGgufFileName(targetFileName, cleanUrl);
            res.FileName = fileName;
            string partName = fileName + ".part";
            StorageFile partFile = null;

            try
            {
                StorageFolder local = ApplicationData.Current.LocalFolder;
                StorageFolder modelsDir = await local.CreateFolderAsync(
                    RaxLocalProvider.ModelsFolderName, CreationCollisionOption.OpenIfExists);

                partFile = await modelsDir.CreateFileAsync(partName, CreationCollisionOption.ReplaceExisting);

                using (HttpClient client = CreateClient())
                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, new Uri(cleanUrl)))
                using (HttpResponseMessage resp = await client.SendRequestAsync(req, HttpCompletionOption.ResponseHeadersRead).AsTask(ct))
                {
                    if (!resp.IsSuccessStatusCode)
                    {
                        res.ErrorMessage = "Téléchargement HTTP " + (int)resp.StatusCode + " " + resp.ReasonPhrase;
                        await TryDeleteFileAsync(partFile);
                        return res;
                    }

                    ulong totalBytes = resp.Content.Headers.ContentLength ?? 0UL;
                    ulong received = 0UL;
                    DateTime started = DateTime.UtcNow;
                    DateTime lastReport = DateTime.MinValue;

                    using (IInputStream input = await resp.Content.ReadAsInputStreamAsync().AsTask(ct))
                    using (Stream inStream = input.AsStreamForRead())
                    using (Stream outStream = await partFile.OpenStreamForWriteAsync())
                    {
                        byte[] buf = new byte[131072]; // 128 KB chunks
                        while (true)
                        {
                            ct.ThrowIfCancellationRequested();
                            int read = await inStream.ReadAsync(buf, 0, buf.Length, ct);
                            if (read <= 0) break;
                            await outStream.WriteAsync(buf, 0, read, ct);
                            received += (ulong)read;

                            DateTime now = DateTime.UtcNow;
                            if (onProgress != null && (now - lastReport).TotalMilliseconds >= 250)
                            {
                                lastReport = now;
                                double elapsedSec = Math.Max(0.1, (now - started).TotalSeconds);
                                double speedMb = (received / (1024.0 * 1024.0)) / elapsedSec;
                                double pct = totalBytes > 0 ? Math.Min(100.0, (received * 100.0) / totalBytes) : 0.0;
                                onProgress(new RaxDownloadProgress
                                {
                                    BytesReceived = received,
                                    TotalBytes = totalBytes,
                                    Percent = pct,
                                    SpeedMbPerSec = speedMb,
                                    StatusText = totalBytes > 0
                                        ? string.Format("{0:0.1} / {1:0.1} Mo ({2:0}%) · {3:0.1} Mo/s",
                                            received / (1024.0 * 1024.0), totalBytes / (1024.0 * 1024.0), pct, speedMb)
                                        : string.Format("{0:0.1} Mo · {1:0.1} Mo/s",
                                            received / (1024.0 * 1024.0), speedMb)
                                });
                            }
                        }
                        await outStream.FlushAsync(ct);
                    }

                    await partFile.RenameAsync(fileName, NameCollisionOption.ReplaceExisting);
                    res.Ok = true;
                    res.BytesWritten = received;
                    res.LocalPath = partFile.Path;
                    return res;
                }
            }
            catch (OperationCanceledException)
            {
                await TryDeleteFileAsync(partFile);
                res.Cancelled = true;
                res.ErrorMessage = "Téléchargement annulé.";
                return res;
            }
            catch (Exception ex)
            {
                await TryDeleteFileAsync(partFile);
                res.ErrorMessage = ex.Message;
                return res;
            }
        }

        public static async Task<bool> DeleteInstalledModelAsync(string modelId)
        {
            try
            {
                string fileName = (modelId ?? string.Empty).Replace("local:", string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains("..") || fileName.Contains("/") || fileName.Contains("\\"))
                {
                    return false;
                }
                StorageFolder local = ApplicationData.Current.LocalFolder;
                IStorageItem folderItem = await local.TryGetItemAsync(RaxLocalProvider.ModelsFolderName);
                StorageFolder modelsDir = folderItem as StorageFolder;
                if (modelsDir == null) return false;
                IStorageItem fileItem = await modelsDir.TryGetItemAsync(fileName);
                if (fileItem == null) return false;
                await fileItem.DeleteAsync(StorageDeleteOption.PermanentDelete);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static HttpClient CreateClient()
        {
            HttpClient client = new HttpClient();
            client.DefaultRequestHeaders.UserAgent.TryParseAdd("RA-Xbox/0.4");
            string hfToken = SecretsService.GetSecret(SecretsService.ResourceHuggingFace);
            if (!string.IsNullOrWhiteSpace(hfToken))
            {
                client.DefaultRequestHeaders.Authorization = new HttpCredentialsHeaderValue("Bearer", hfToken.Trim());
            }
            return client;
        }

        private static string SanitizeGgufFileName(string requested, string url)
        {
            string name = (requested ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(name))
            {
                Uri u;
                if (Uri.TryCreate(url, UriKind.Absolute, out u))
                {
                    name = Path.GetFileName(Uri.UnescapeDataString(u.AbsolutePath));
                }
            }
            if (string.IsNullOrWhiteSpace(name)) name = "model.gguf";
            name = Path.GetFileName(name).Replace("..", "_").Replace(":", "_").Replace("?", "_");
            if (!name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            {
                name += ".gguf";
            }
            return name;
        }

        private static string ExtractQuantLabel(string fileName)
        {
            string upper = (fileName ?? string.Empty).ToUpperInvariant();
            string[] known = { "Q4_K_M", "Q4_K_S", "Q6_K", "Q5_K_M", "Q5_0", "Q4_0", "Q8_0", "F16" };
            for (int i = 0; i < known.Length; i++)
            {
                if (upper.Contains(known[i])) return known[i];
            }
            return "GGUF";
        }

        private static async Task TryDeleteFileAsync(StorageFile f)
        {
            if (f == null) return;
            try { await f.DeleteAsync(StorageDeleteOption.PermanentDelete); }
            catch { }
        }
    }
}

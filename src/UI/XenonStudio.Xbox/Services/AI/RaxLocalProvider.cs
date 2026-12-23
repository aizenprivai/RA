using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;
using XenonStudio.Xbox.Interop;

namespace XenonStudio.Xbox.Services.AI
{
    /// <summary>
    /// Xbox-native RA-X Local AI provider backed by <c>rax_engine.dll</c> (RA-X-2.2 GGUF
    /// transformer + D3D12 <c>cs_6_4</c> DP4A) and <c>rax_probe.dll</c>.
    /// Scans <c>LocalFolder/models</c>, inspects GGUF v2/v3 headers via Rust for Series S
    /// App/Game Mode admission, loads models on demand, and streams tokens completely offline.
    /// </summary>
    public sealed class RaxLocalProvider : IAiProvider
    {
        public const string ModelsFolderName = "models";
        private const uint MaxHeaderReadBytes = 262144; // 256 KB leading GGUF header slice

        public static int PreferredContextLength = 2048;
        public static string PreferredExecutionMode = "auto"; // "auto", "gpu", "cpu"

        public static bool ShouldUseGpu()
        {
            return !string.Equals(PreferredExecutionMode, "cpu", StringComparison.OrdinalIgnoreCase);
        }

        public string ProviderId
        {
            get { return AiProviderIds.LocalRax; }
        }

        public string DisplayName
        {
            get { return "RA-X Local (Xbox Native)"; }
        }

        public bool IsLocal
        {
            get { return true; }
        }

        public async Task<AiProviderStatus> GetStatusAsync(CancellationToken ct)
        {
            List<AiModelDescriptor> localModels = await ListModelsAsync(ct);
            RaxEngineStatus eng = RaxEngineBridge.GetEngineStatus();
            if (eng.Ok && eng.Loaded)
            {
                return new AiProviderStatus
                {
                    ProviderId = ProviderId,
                    DisplayName = DisplayName,
                    IsLocal = true,
                    IsAvailable = true,
                    StatusLine = string.Format("Chargé : {0} ({1} · {2:0.1} Mo · {3})",
                        eng.ModelName,
                        eng.Architecture,
                        eng.WeightMb,
                        eng.GpuEnabled ? ("D3D12 DP4A " + eng.GpuOffloadedMatrices + " mat") : "CPU"),
                    Detail = eng.GpuAdapter
                };
            }

            RaxProbeReport probe = RaxEngineBridge.RunHardwareProbe();
            string statusLine = probe.Ok
                ? string.Format("D3D12 {0} · {1} Mo budget · {2} GGUF", probe.ShaderModel, probe.GpuBudgetMb, localModels.Count)
                : string.Format("RA-X prêt · {0} GGUF dans LocalState/models/", localModels.Count);

            return new AiProviderStatus
            {
                ProviderId = ProviderId,
                DisplayName = DisplayName,
                IsLocal = true,
                IsAvailable = eng.Ok && localModels.Count > 0,
                StatusLine = statusLine,
                Detail = eng.Ok ? (eng.EngineVersion + " prêt (aucun modèle chargé)") : eng.Error
            };
        }

        public async Task<List<AiModelDescriptor>> ListModelsAsync(CancellationToken ct)
        {
            List<AiModelDescriptor> models = new List<AiModelDescriptor>();
            RaxEngineStatus eng = RaxEngineBridge.GetEngineStatus();
            try
            {
                StorageFolder local = ApplicationData.Current.LocalFolder;
                IStorageItem item = await local.TryGetItemAsync(ModelsFolderName);
                StorageFolder modelsDir = item as StorageFolder;
                if (modelsDir == null)
                {
                    modelsDir = await local.CreateFolderAsync(ModelsFolderName, CreationCollisionOption.OpenIfExists);
                }

                IReadOnlyList<StorageFile> files = await modelsDir.GetFilesAsync();
                for (int i = 0; i < files.Count; i++)
                {
                    StorageFile f = files[i];
                    if (!f.Name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    BasicProperties props = await f.GetBasicPropertiesAsync();
                    double sizeMb = props.Size / (1024.0 * 1024.0);
                    string desc = string.Format("{0} · {1:0.1} Mo", f.Name, sizeMb);
                    long ctxLimit = 0;
                    bool isLoaded = eng.Ok && eng.Loaded &&
                        string.Equals(eng.ModelPath, f.Path, StringComparison.OrdinalIgnoreCase);

                    try
                    {
                        uint toRead = (uint)Math.Min(props.Size, (ulong)MaxHeaderReadBytes);
                        if (toRead >= 24)
                        {
                            using (IRandomAccessStream stream = await f.OpenReadAsync())
                            using (DataReader reader = new DataReader(stream))
                            {
                                uint loaded = await reader.LoadAsync(toRead);
                                byte[] headerBytes = new byte[loaded];
                                reader.ReadBytes(headerBytes);
                                CoreCallResult inspect = XenonCoreBridge.InspectGgufHeader(headerBytes, props.Size, 4096);
                                JsonObject root;
                                JsonObject rep;
                                if (inspect.Ok && JsonObject.TryParse(inspect.RawJson, out root) && JsonHelpers.TryGetObject(root, "report", out rep))
                                {
                                    string arch = JsonHelpers.GetString(rep, "architecture", "unknown");
                                    long estMb = JsonHelpers.GetInt64(rep, "estimated_runtime_mb");
                                    bool fitsGame = JsonHelpers.GetBool(rep, "fits_xbox_game_mode");
                                    bool fitsApp = JsonHelpers.GetBool(rep, "fits_xbox_app_mode");
                                    string backend = JsonHelpers.GetString(rep, "recommended_backend", "cpu_hybrid");
                                    ctxLimit = JsonHelpers.GetInt64(rep, "context_length");
                                    string fitLabel = fitsApp ? "App+Game OK" : (fitsGame ? "Game Mode (~5 Go) OK" : "Dépasse Series S");
                                    string loadedPrefix = isLoaded ? "[CHARGÉ] " : string.Empty;
                                    desc = string.Format("{0}{1} ({2}) · {3:0.1} Mo · ~{4} Mo RAM · {5} · {6}",
                                        loadedPrefix, f.Name, arch, sizeMb, estMb, fitLabel, backend);
                                }
                            }
                        }
                    }
                    catch
                    {
                        // Keep basic file size description if header read fails.
                    }

                    models.Add(new AiModelDescriptor
                    {
                        ProviderId = ProviderId,
                        ModelId = "local:" + f.Name,
                        DisplayName = f.Name,
                        IsLocal = true,
                        IsLoaded = isLoaded,
                        SizeBytes = props.Size,
                        InputTokenLimit = ctxLimit,
                        Description = desc
                    });
                }
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("RaxLocalProvider.ListModels", ex.Message);
            }
            return models;
        }

        public static string ResolveModelFullPath(string modelId)
        {
            string fileName = (modelId ?? string.Empty).Replace("local:", string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains("..") || fileName.Contains("/") || fileName.Contains("\\"))
            {
                return string.Empty;
            }
            return Path.Combine(ApplicationData.Current.LocalFolder.Path, ModelsFolderName, fileName);
        }

        public Task<AiGenerationResult> GenerateAsync(AiGenerationRequest request, CancellationToken ct)
        {
            return StreamGenerateAsync(request, null, ct);
        }

        public async Task<AiGenerationResult> StreamGenerateAsync(
            AiGenerationRequest request,
            Action<string> onDelta,
            CancellationToken ct)
        {
            string modelId = request != null ? (request.Model ?? string.Empty) : string.Empty;
            string fullPath = ResolveModelFullPath(modelId);

            return await Task.Run(() =>
            {
                RaxEngineStatus st = RaxEngineBridge.GetEngineStatus();
                if (!st.Ok)
                {
                    return new AiGenerationResult
                    {
                        Ok = false,
                        ProviderId = ProviderId,
                        Model = modelId,
                        ErrorMessage = "Moteur RA-X natif indisponible (" + st.Error + "). Déployez le package CI incluant rax_engine.dll."
                    };
                }

                if (!st.Loaded || (!string.IsNullOrEmpty(fullPath) && !string.Equals(st.ModelPath, fullPath, StringComparison.OrdinalIgnoreCase)))
                {
                    if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
                    {
                        return new AiGenerationResult
                        {
                            Ok = false,
                            ProviderId = ProviderId,
                            Model = modelId,
                            ErrorMessage = "Aucun modèle .gguf sélectionné ou présent dans LocalState/models/. Scannez et chargez un modèle dans Fournisseurs IA → RA-X."
                        };
                    }
                    RaxEngineStatus loaded = RaxEngineBridge.LoadModel(fullPath, PreferredContextLength, ShouldUseGpu());
                    if (!loaded.Ok || !loaded.Loaded)
                    {
                        return new AiGenerationResult
                        {
                            Ok = false,
                            ProviderId = ProviderId,
                            Model = modelId,
                            ErrorMessage = "Impossible de charger le GGUF : " + loaded.Error
                        };
                    }
                    st = loaded;
                }

                string formattedPrompt = FormatLocalPrompt(request, st.ChatFormat);
                int maxTok = request != null && request.MaxOutputTokens > 0 ? Math.Min(request.MaxOutputTokens, 1024) : 256;
                float temp = request != null ? (float)request.Temperature : 0.7f;

                RaxStreamGenerateResult gen = RaxEngineBridge.GenerateStream(formattedPrompt, maxTok, temp, onDelta, ct);
                return new AiGenerationResult
                {
                    Ok = gen.Ok,
                    Cancelled = gen.Cancelled,
                    ProviderId = ProviderId,
                    Model = modelId,
                    ResponseText = gen.Text ?? string.Empty,
                    FinishReason = gen.Cancelled ? "CANCELLED" : (gen.Ok ? "STOP" : "ERROR"),
                    PromptTokenCount = gen.PromptTokens,
                    CandidatesTokenCount = gen.GeneratedTokens,
                    TotalTokenCount = gen.PromptTokens + gen.GeneratedTokens,
                    ElapsedMs = gen.ElapsedMs,
                    PrefillMs = gen.PrefillMs,
                    DecodeMs = gen.DecodeMs,
                    PrefillTokensPerSecond = gen.PrefillTokPerSec,
                    TokensPerSecond = gen.DecodeTokPerSec,
                    GpuUsed = gen.GpuUsed,
                    ErrorMessage = gen.Error ?? string.Empty
                };
            }, ct);
        }

        private static string FormatLocalPrompt(AiGenerationRequest req, string chatFormat)
        {
            if (req == null) return string.Empty;
            bool chatml = string.Equals(chatFormat, "chatml", StringComparison.OrdinalIgnoreCase);
            StringBuilder sb = new StringBuilder();

            if (chatml)
            {
                const string defaultSystem = "You are Qwen, created by Alibaba Cloud. You are a helpful assistant.";
                string system = !string.IsNullOrWhiteSpace(req.SystemInstruction) ? req.SystemInstruction.Trim() : defaultSystem;
                sb.Append("<|im_start|>system\n").Append(system).Append("<|im_end|>\n");
                if (req.HistoryTurns != null && req.HistoryTurns.Count > 0)
                {
                    for (int i = 0; i < req.HistoryTurns.Count; i++)
                    {
                        AiMessageTurn t = req.HistoryTurns[i];
                        if (t == null || string.IsNullOrWhiteSpace(t.Text)) continue;
                        string role = string.Equals(t.Role, "model", StringComparison.OrdinalIgnoreCase) ||
                                      string.Equals(t.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                            ? "assistant" : "user";
                        sb.Append("<|im_start|>").Append(role).Append('\n').Append(t.Text.Trim()).Append("<|im_end|>\n");
                    }
                }
                sb.Append("<|im_start|>user\n");
                if (req.AttachedFiles != null && req.AttachedFiles.Count > 0)
                {
                    for (int i = 0; i < req.AttachedFiles.Count; i++)
                    {
                        AiFileAttachment f = req.AttachedFiles[i];
                        sb.Append("### File: ").Append(f.RelativePath).Append('\n');
                        sb.Append(f.Content ?? string.Empty).Append('\n');
                    }
                }
                sb.Append(req.Prompt ?? string.Empty).Append("<|im_end|>\n");
                sb.Append("<|im_start|>assistant\n");
                return sb.ToString();
            }

            if (!string.IsNullOrWhiteSpace(req.SystemInstruction))
            {
                sb.AppendLine("System: " + req.SystemInstruction.Trim());
            }
            if (req.HistoryTurns != null && req.HistoryTurns.Count > 0)
            {
                for (int i = 0; i < req.HistoryTurns.Count; i++)
                {
                    AiMessageTurn t = req.HistoryTurns[i];
                    if (t == null || string.IsNullOrWhiteSpace(t.Text)) continue;
                    sb.AppendLine((string.Equals(t.Role, "model", StringComparison.OrdinalIgnoreCase) ? "Assistant: " : "User: ") + t.Text.Trim());
                }
            }
            if (req.AttachedFiles != null && req.AttachedFiles.Count > 0)
            {
                for (int i = 0; i < req.AttachedFiles.Count; i++)
                {
                    AiFileAttachment f = req.AttachedFiles[i];
                    sb.AppendLine("### File: " + f.RelativePath);
                    sb.AppendLine(f.Content ?? string.Empty);
                }
            }
            sb.AppendLine("User: " + (req.Prompt ?? string.Empty));
            sb.Append("Assistant:");
            return sb.ToString();
        }
    }
}

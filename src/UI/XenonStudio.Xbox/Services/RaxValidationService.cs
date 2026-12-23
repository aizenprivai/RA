using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Data.Json;
using Windows.Storage;
using Windows.System;
using XenonStudio.Xbox.Interop;
using XenonStudio.Xbox.Services.AI;

namespace XenonStudio.Xbox.Services
{
    public sealed class RaxValidationOutcome
    {
        public bool Passed { get; set; }
        public string Status { get; set; } = "failed";
        public string ResultFileName { get; set; } = string.Empty;
        public string ResultJson { get; set; } = string.Empty;
        public string ModelFileName { get; set; } = string.Empty;
        public string ResponseText { get; set; } = string.Empty;
        public bool GpuUsed { get; set; }
        public double PrefillTokPerSec { get; set; }
        public double DecodeTokPerSec { get; set; }
        public string Error { get; set; } = string.Empty;
    }

    /// <summary>
    /// Startup-triggered, Device Portal compatible RA-X validation harness.
    /// Upload <c>LocalState/run_rax_validation.json</c> through Device Portal,
    /// launch the app, then download <c>LocalState/rax_validation_result.json</c>.
    /// </summary>
    public static class RaxValidationService
    {
        public const string TriggerFileName = "run_rax_validation.json";
        public const string ResultFileName = "rax_validation_result.json";
        public const string DefaultPrompt = "What is RA-X in one sentence?";
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private sealed class ValidationRequest
        {
            public string Model { get; set; } = string.Empty;
            public string Prompt { get; set; } = DefaultPrompt;
            public int MaxTokens { get; set; } = 64;
            public double Temperature { get; set; } = 0.2;
            public int Context { get; set; } = 2048;
            public bool UseGpu { get; set; } = true;
        }

        private sealed class ValidationState
        {
            public string StartedUtc { get; set; } = string.Empty;
            public string FinishedUtc { get; set; } = string.Empty;
            public long ElapsedMs { get; set; }
            public ValidationRequest Request { get; set; } = new ValidationRequest();
            public string ModelFileName { get; set; } = string.Empty;
            public DiagnosticsSnapshot Diagnostics { get; set; }
            public RaxProbeReport Probe { get; set; }
            public RaxEngineStatus EngineBefore { get; set; }
            public RaxEngineStatus EngineAfter { get; set; }
            public AiGenerationResult Generation { get; set; }
            public string Error { get; set; }
        }

        public static async Task<RaxValidationOutcome> TryRunPendingAsync(Action<string> onProgress)
        {
            StorageFolder localFolder = ApplicationData.Current.LocalFolder;
            string localPath = localFolder.Path;
            string triggerPath = Path.Combine(localPath, TriggerFileName);
            if (!File.Exists(triggerPath))
            {
                return null;
            }

            Stopwatch sw = Stopwatch.StartNew();
            ValidationState state = new ValidationState
            {
                StartedUtc = DateTimeOffset.UtcNow.ToString("O")
            };

            try
            {
                Report(onProgress, "Reading validation request");
                string rawRequest = File.ReadAllText(triggerPath, Encoding.UTF8);
                try
                {
                    File.Delete(triggerPath);
                }
                catch
                {
                    // If deletion fails, the request still runs once for this launch.
                }

                state.Request = ParseRequest(rawRequest);
                state.ModelFileName = ResolveModelFileName(localPath, state.Request.Model);
                state.Request.Model = state.ModelFileName;

                if (!state.Request.UseGpu)
                {
                    throw new InvalidDataException("Xbox validation requires use_gpu=true (real GPU validation).");
                }

                TryWriteResult(localPath, state, 0, true);
                Report(onProgress, "Collecting Xbox diagnostics and RA-X probe");
                state.Diagnostics = await LocalDiagnosticsService.CollectAsync();
                state.Probe = await Task.Run(() => RaxEngineBridge.RunHardwareProbe());
                state.EngineBefore = RaxEngineBridge.GetEngineStatus();
                if (!state.EngineBefore.Ok)
                {
                    throw new InvalidOperationException("RA-X engine unavailable: " + state.EngineBefore.Error);
                }

                string modelFullPath = Path.Combine(localPath, RaxLocalProvider.ModelsFolderName, state.ModelFileName);
                Report(onProgress, "Loading GGUF model on Xbox GPU");
                RaxEngineStatus loaded = await Task.Run(
                    () => RaxEngineBridge.LoadModel(modelFullPath, state.Request.Context, true));
                state.EngineAfter = loaded;
                if (!loaded.Ok || !loaded.Loaded)
                {
                    throw new InvalidOperationException("GGUF model load failed: " + loaded.Error);
                }

                Report(onProgress, "Generating real RA-X completion");
                RaxLocalProvider provider = new RaxLocalProvider();
                AiGenerationRequest genRequest = new AiGenerationRequest
                {
                    ProviderId = AiProviderIds.LocalRax,
                    Model = "local:" + state.ModelFileName,
                    Prompt = state.Request.Prompt,
                    MaxOutputTokens = state.Request.MaxTokens,
                    Temperature = state.Request.Temperature
                };
                state.Generation = await provider.StreamGenerateAsync(genRequest, null, CancellationToken.None);
                state.EngineAfter = RaxEngineBridge.GetEngineStatus();
                if (!state.Generation.Ok)
                {
                    state.Error = "RA-X generation failed: " + (state.Generation.ErrorMessage ?? "unknown error");
                }
            }
            catch (Exception ex)
            {
                state.Error = ex.GetType().Name + ": " + ex.Message;
            }
            finally
            {
                sw.Stop();
                state.ElapsedMs = sw.ElapsedMilliseconds;
                state.FinishedUtc = DateTimeOffset.UtcNow.ToString("O");
            }

            RaxValidationOutcome outcome = new RaxValidationOutcome
            {
                ModelFileName = state.ModelFileName,
                ResponseText = state.Generation != null ? (state.Generation.ResponseText ?? string.Empty) : string.Empty,
                GpuUsed = state.Generation != null && state.Generation.GpuUsed,
                PrefillTokPerSec = state.Generation != null ? state.Generation.PrefillTokensPerSecond : 0.0,
                DecodeTokPerSec = state.Generation != null ? state.Generation.TokensPerSecond : 0.0,
                ResultFileName = ResultFileName,
                Error = state.Error ?? string.Empty
            };
            bool passed;
            string resultJson = BuildResultJson(state, false, out passed);
            if (!string.IsNullOrEmpty(state.Error))
            {
                outcome.Error = state.Error;
            }
            outcome.ResultJson = resultJson;
            outcome.Status = passed ? "passed" : "failed";
            outcome.Passed = passed;

            try
            {
                File.WriteAllText(Path.Combine(localPath, ResultFileName), resultJson, Utf8NoBom);
            }
            catch (Exception ex)
            {
                outcome.Error = (outcome.Error + " | result write failed: " + ex.Message).Trim(' ', '|');
            }

            App.WriteBootLog("[RA-X VALIDATION] status=" + outcome.Status + " model=" + outcome.ModelFileName +
                             " elapsed_ms=" + state.ElapsedMs.ToString() + (outcome.Error.Length > 0 ? " error=" + outcome.Error : string.Empty));
            Report(onProgress, "RA-X validation " + outcome.Status);
            return outcome;
        }

        private static ValidationRequest ParseRequest(string raw)
        {
            ValidationRequest req = new ValidationRequest();
            if (string.IsNullOrWhiteSpace(raw))
            {
                return req;
            }

            JsonObject obj;
            if (!JsonObject.TryParse(raw, out obj) || obj == null)
            {
                throw new InvalidDataException("run_rax_validation.json is not valid JSON.");
            }

            req.Model = (JsonHelpers.GetString(obj, "model", string.Empty) ?? string.Empty).Trim();
            string prompt = JsonHelpers.GetString(obj, "prompt", DefaultPrompt);
            req.Prompt = string.IsNullOrWhiteSpace(prompt) ? DefaultPrompt : prompt;

            req.MaxTokens = JsonHelpers.GetInt32(obj, "max_tokens", 64);
            if (req.MaxTokens <= 0) req.MaxTokens = 64;
            if (req.MaxTokens > 512) req.MaxTokens = 512;

            req.Temperature = JsonHelpers.GetDouble(obj, "temperature", 0.2);
            if (double.IsNaN(req.Temperature) || double.IsInfinity(req.Temperature)) req.Temperature = 0.2;
            req.Temperature = Math.Max(0.0, Math.Min(2.0, req.Temperature));

            req.Context = JsonHelpers.GetInt32(obj, "context", 2048);
            if (req.Context < 256) req.Context = 256;
            if (req.Context > 4096) req.Context = 4096;

            req.UseGpu = JsonHelpers.GetBool(obj, "use_gpu", true);
            return req;
        }

        private static string ResolveModelFileName(string localPath, string requestedModel)
        {
            string modelsDir = Path.Combine(localPath, RaxLocalProvider.ModelsFolderName);
            if (!Directory.Exists(modelsDir))
            {
                Directory.CreateDirectory(modelsDir);
            }

            string requested = (requestedModel ?? string.Empty).Trim();
            if (requested.StartsWith("local:", StringComparison.OrdinalIgnoreCase))
            {
                requested = requested.Substring("local:".Length).Trim();
            }
            if (!string.IsNullOrEmpty(requested))
            {
                if (requested.Contains("..") || requested.Contains("/") || requested.Contains("\\"))
                {
                    throw new InvalidDataException("model must be a file name inside LocalState/models/.");
                }
                string candidate = Path.Combine(modelsDir, requested);
                if (!File.Exists(candidate))
                {
                    throw new FileNotFoundException("GGUF model not found in LocalState/models/.", candidate);
                }
                return Path.GetFileName(candidate);
            }

            string first = Directory.GetFiles(modelsDir, "*.gguf")
                .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (string.IsNullOrEmpty(first))
            {
                throw new FileNotFoundException("No .gguf file found in LocalState/models/. Upload a model first.");
            }
            return Path.GetFileName(first);
        }

        private static string BuildResultJson(ValidationState state, bool running, out bool passed)
        {
            DiagnosticsSnapshot diag = state.Diagnostics;
            RaxProbeReport probe = state.Probe;
            RaxEngineStatus engineBefore = state.EngineBefore;
            RaxEngineStatus engineAfter = state.EngineAfter;
            AiGenerationResult gen = state.Generation;

            bool deviceXbox = diag != null &&
                              string.Equals(diag.DeviceFamily, "Windows.Xbox", StringComparison.OrdinalIgnoreCase);
            bool localStorageOk = diag != null && diag.LocalStorageOk;
            bool vaultOk = diag != null && diag.PasswordVaultOk;
            bool probeOk = probe != null && probe.Ok;
            bool supportsDp4a = probeOk && probe.SupportsDp4a;
            bool engineLoaded = engineAfter != null && engineAfter.Ok && engineAfter.Loaded;
            bool gpuEnabled = engineLoaded && engineAfter.GpuEnabled && engineAfter.GpuOffloadedMatrices > 0;
            bool generationOk = gen != null && gen.Ok;
            bool gpuUsed = generationOk && gen.GpuUsed;
            bool nonEmptyOutput = gen != null && !string.IsNullOrWhiteSpace(gen.ResponseText);

            passed = !running &&
                     deviceXbox && localStorageOk && vaultOk &&
                     probeOk && supportsDp4a &&
                     engineLoaded && gpuEnabled &&
                     generationOk && gpuUsed && nonEmptyOutput;

            JsonObject root = new JsonObject();
            JsonHelpers.SetSafeString(root, "schema", "xenon.rax.validation.v1");
            JsonHelpers.SetSafeString(root, "state", running ? "running" : (passed ? "passed" : "failed"));
            root.SetNamedValue("passed", JsonValue.CreateBooleanValue(passed));
            JsonHelpers.SetSafeString(root, "started_utc", state.StartedUtc);
            JsonHelpers.SetSafeString(root, "finished_utc", running ? string.Empty : state.FinishedUtc);
            JsonHelpers.SetSafeNumber(root, "elapsed_ms", state.ElapsedMs);
            JsonHelpers.SetSafeString(root, "device_family", diag != null ? (diag.DeviceFamily ?? string.Empty) : string.Empty);
            JsonHelpers.SetSafeString(root, "os_version", Environment.OSVersion.VersionString);
            JsonHelpers.SetSafeString(root, "package_full_name", GetPackageFullName());
            JsonHelpers.SetSafeString(root, "application_version", GetApplicationVersion());

            JsonObject request = new JsonObject();
            JsonHelpers.SetSafeString(request, "model", state.ModelFileName);
            JsonHelpers.SetSafeString(request, "prompt", state.Request != null ? state.Request.Prompt : string.Empty);
            JsonHelpers.SetSafeNumber(request, "max_tokens", state.Request != null ? state.Request.MaxTokens : 0);
            JsonHelpers.SetSafeNumber(request, "temperature", state.Request != null ? state.Request.Temperature : 0.0);
            JsonHelpers.SetSafeNumber(request, "context", state.Request != null ? state.Request.Context : 0);
            request.SetNamedValue("use_gpu", JsonValue.CreateBooleanValue(state.Request == null || state.Request.UseGpu));
            root.SetNamedValue("request", request);

            JsonObject diagnostics = new JsonObject();
            diagnostics.SetNamedValue("local_storage_ok", JsonValue.CreateBooleanValue(localStorageOk));
            JsonHelpers.SetSafeString(diagnostics, "local_storage_detail", diag != null ? diag.LocalStorageDetail : string.Empty);
            diagnostics.SetNamedValue("password_vault_ok", JsonValue.CreateBooleanValue(vaultOk));
            JsonHelpers.SetSafeString(diagnostics, "password_vault_detail", diag != null ? diag.PasswordVaultDetail : string.Empty);
            diagnostics.SetNamedValue("network_connected", JsonValue.CreateBooleanValue(diag != null && diag.NetworkConnected));
            JsonHelpers.SetSafeString(diagnostics, "network_detail", diag != null ? diag.NetworkDetail : string.Empty);
            root.SetNamedValue("diagnostics", diagnostics);

            root.SetNamedValue("hardware_probe", BuildProbeJson(probe));
            root.SetNamedValue("engine_before", BuildEngineJson(engineBefore));
            root.SetNamedValue("engine_after", BuildEngineJson(engineAfter));

            JsonObject generation = new JsonObject();
            generation.SetNamedValue("ok", JsonValue.CreateBooleanValue(generationOk));
            generation.SetNamedValue("gpu_used", JsonValue.CreateBooleanValue(gpuUsed));
            JsonHelpers.SetSafeNumber(generation, "prompt_tokens", gen != null ? gen.PromptTokenCount : 0);
            JsonHelpers.SetSafeNumber(generation, "generated_tokens", gen != null ? gen.CandidatesTokenCount : 0);
            JsonHelpers.SetSafeNumber(generation, "elapsed_ms", gen != null ? gen.ElapsedMs : 0);
            JsonHelpers.SetSafeNumber(generation, "first_token_ms", gen != null ? gen.PrefillMs : 0);
            JsonHelpers.SetSafeNumber(generation, "prefill_ms", gen != null ? gen.PrefillMs : 0);
            JsonHelpers.SetSafeNumber(generation, "decode_ms", gen != null ? gen.DecodeMs : 0);
            JsonHelpers.SetSafeNumber(generation, "prefill_tok_s", gen != null ? gen.PrefillTokensPerSecond : 0.0);
            JsonHelpers.SetSafeNumber(generation, "decode_tok_s", gen != null ? gen.TokensPerSecond : 0.0);
            JsonHelpers.SetSafeString(generation, "finish_reason", gen != null ? (gen.FinishReason ?? string.Empty) : string.Empty);
            JsonHelpers.SetSafeString(generation, "text", gen != null ? (gen.ResponseText ?? string.Empty) : string.Empty);
            JsonHelpers.SetSafeString(generation, "error", gen != null ? (gen.ErrorMessage ?? string.Empty) : string.Empty);
            root.SetNamedValue("generation", generation);

            JsonObject memory = new JsonObject();
            try
            {
                AppMemoryReport rep = MemoryManager.GetAppMemoryReport();
                JsonHelpers.SetSafeNumber(memory, "app_usage_mb", Math.Round(MemoryManager.AppMemoryUsage / (1024.0 * 1024.0), 2));
                JsonHelpers.SetSafeNumber(memory, "app_peak_private_mb", Math.Round(rep.PeakPrivateCommitUsage / (1024.0 * 1024.0), 2));
                JsonHelpers.SetSafeNumber(memory, "app_private_commit_mb", Math.Round(rep.PrivateCommitUsage / (1024.0 * 1024.0), 2));
                JsonHelpers.SetSafeNumber(memory, "app_limit_mb", Math.Round(MemoryManager.AppMemoryUsageLimit / (1024.0 * 1024.0), 2));
            }
            catch
            {
                // MemoryManager unavailable outside AppContainer
            }
            root.SetNamedValue("memory", memory);

            JsonObject checks = new JsonObject();
            checks.SetNamedValue("device_is_xbox", JsonValue.CreateBooleanValue(deviceXbox));
            checks.SetNamedValue("local_storage_ok", JsonValue.CreateBooleanValue(localStorageOk));
            checks.SetNamedValue("password_vault_ok", JsonValue.CreateBooleanValue(vaultOk));
            checks.SetNamedValue("probe_ok", JsonValue.CreateBooleanValue(probeOk));
            checks.SetNamedValue("supports_dp4a", JsonValue.CreateBooleanValue(supportsDp4a));
            checks.SetNamedValue("engine_loaded", JsonValue.CreateBooleanValue(engineLoaded));
            checks.SetNamedValue("gpu_enabled", JsonValue.CreateBooleanValue(gpuEnabled));
            JsonHelpers.SetSafeNumber(checks, "gpu_offloaded_matrices",
                engineAfter != null ? engineAfter.GpuOffloadedMatrices : 0);
            checks.SetNamedValue("generation_ok", JsonValue.CreateBooleanValue(generationOk));
            checks.SetNamedValue("gpu_used", JsonValue.CreateBooleanValue(gpuUsed));
            checks.SetNamedValue("non_empty_output", JsonValue.CreateBooleanValue(nonEmptyOutput));
            checks.SetNamedValue("all_passed", JsonValue.CreateBooleanValue(passed));
            root.SetNamedValue("checks", checks);

            string error = state.Error ?? string.Empty;
            if (!running && !passed && string.IsNullOrEmpty(error))
            {
                List<string> failed = new List<string>();
                if (!deviceXbox) failed.Add("device_is_xbox");
                if (!localStorageOk) failed.Add("local_storage_ok");
                if (!vaultOk) failed.Add("password_vault_ok");
                if (!probeOk) failed.Add("probe_ok");
                if (!supportsDp4a) failed.Add("supports_dp4a");
                if (!engineLoaded) failed.Add("engine_loaded");
                if (!gpuEnabled) failed.Add("gpu_enabled");
                if (!generationOk) failed.Add("generation_ok");
                if (!gpuUsed) failed.Add("gpu_used");
                if (!nonEmptyOutput) failed.Add("non_empty_output");
                error = "Failed checks: " + string.Join(", ", failed);
            }
            JsonHelpers.SetSafeString(root, "error", error);
            return root.Stringify();
        }

        private static JsonObject BuildProbeJson(RaxProbeReport probe)
        {
            JsonObject obj = new JsonObject();
            if (probe == null)
            {
                obj.SetNamedValue("ok", JsonValue.CreateBooleanValue(false));
                JsonHelpers.SetSafeString(obj, "error", "probe not run");
                return obj;
            }
            obj.SetNamedValue("ok", JsonValue.CreateBooleanValue(probe.Ok));
            JsonHelpers.SetSafeString(obj, "adapter_name", probe.AdapterName);
            JsonHelpers.SetSafeString(obj, "shader_model", probe.ShaderModel);
            obj.SetNamedValue("uma", JsonValue.CreateBooleanValue(probe.IsUma));
            obj.SetNamedValue("cache_coherent_uma", JsonValue.CreateBooleanValue(probe.IsCacheCoherentUma));
            obj.SetNamedValue("supports_dp4a", JsonValue.CreateBooleanValue(probe.SupportsDp4a));
            obj.SetNamedValue("wave_ops", JsonValue.CreateBooleanValue(probe.SupportsWaveOps));
            JsonHelpers.SetSafeNumber(obj, "wave_lane_count_min", probe.WaveLaneCountMin);
            JsonHelpers.SetSafeNumber(obj, "gpu_budget_mb", probe.GpuBudgetMb);
            JsonHelpers.SetSafeNumber(obj, "gpu_current_usage_mb", probe.GpuCurrentUsageMb);
            JsonHelpers.SetSafeNumber(obj, "default_heap_bw_gbs", probe.DefaultHeapBandwidthGbs);
            JsonHelpers.SetSafeNumber(obj, "upload_heap_bw_gbs", probe.UploadHeapBandwidthGbs);
            JsonHelpers.SetSafeNumber(obj, "rt_median_us", probe.RoundTripMedianUs);
            JsonHelpers.SetSafeNumber(obj, "q4_gemv_bw_gbs", probe.Q4GemvGbs);
            obj.SetNamedValue("q4_parity_ok", JsonValue.CreateBooleanValue(probe.Q4ParityOk));
            JsonHelpers.SetSafeNumber(obj, "q4k_gemv_bw_gbs", probe.Q4KGemvGbs);
            obj.SetNamedValue("q4k_parity_ok", JsonValue.CreateBooleanValue(probe.Q4KParityOk));
            JsonHelpers.SetSafeNumber(obj, "rmsnorm_mul_bw_gbs", probe.RmsNormMulGbs);
            obj.SetNamedValue("rmsnorm_mul_parity_ok", JsonValue.CreateBooleanValue(probe.RmsNormMulParityOk));
            JsonHelpers.SetSafeNumber(obj, "swiglu_bw_gbs", probe.SwiGluGbs);
            obj.SetNamedValue("swiglu_parity_ok", JsonValue.CreateBooleanValue(probe.SwiGluParityOk));
            JsonHelpers.SetSafeString(obj, "raw_json", probe.RawJson);
            JsonHelpers.SetSafeString(obj, "error", probe.Error);
            return obj;
        }

        private static JsonObject BuildEngineJson(RaxEngineStatus st)
        {
            JsonObject obj = new JsonObject();
            if (st == null)
            {
                obj.SetNamedValue("ok", JsonValue.CreateBooleanValue(false));
                JsonHelpers.SetSafeString(obj, "error", "not queried");
                return obj;
            }
            obj.SetNamedValue("ok", JsonValue.CreateBooleanValue(st.Ok));
            obj.SetNamedValue("loaded", JsonValue.CreateBooleanValue(st.Loaded));
            JsonHelpers.SetSafeString(obj, "engine_version", st.EngineVersion);
            JsonHelpers.SetSafeString(obj, "model_name", st.ModelName);
            JsonHelpers.SetSafeString(obj, "architecture", st.Architecture);
            JsonHelpers.SetSafeString(obj, "chat_format", st.ChatFormat);
            JsonHelpers.SetSafeNumber(obj, "layers", st.Layers);
            JsonHelpers.SetSafeNumber(obj, "max_ctx", st.MaxCtx);
            obj.SetNamedValue("gpu_enabled", JsonValue.CreateBooleanValue(st.GpuEnabled));
            JsonHelpers.SetSafeString(obj, "gpu_adapter", st.GpuAdapter);
            JsonHelpers.SetSafeNumber(obj, "total_matrices", st.TotalMatrices);
            JsonHelpers.SetSafeNumber(obj, "gpu_offloaded_matrices", st.GpuOffloadedMatrices);
            JsonHelpers.SetSafeNumber(obj, "gpu_offload_pct", Math.Round(st.GpuOffloadPct, 2));
            JsonHelpers.SetSafeNumber(obj, "gpu_uploaded_mb", Math.Round(st.GpuUploadedMb, 2));
            JsonHelpers.SetSafeNumber(obj, "gpu_current_usage_mb", st.GpuCurrentUsageMb);
            JsonHelpers.SetSafeNumber(obj, "weight_mb", st.WeightMb);
            JsonHelpers.SetSafeString(obj, "error", st.Error);
            return obj;
        }

        private static void TryWriteResult(string localPath, ValidationState state, long elapsedMs, bool running)
        {
            try
            {
                state.ElapsedMs = elapsedMs;
                bool ignored;
                string json = BuildResultJson(state, running, out ignored);
                File.WriteAllText(Path.Combine(localPath, ResultFileName), json, Utf8NoBom);
            }
            catch
            {
                // Running status is best-effort; final result is written in finally path.
            }
        }

        private static string GetPackageFullName()
        {
            try
            {
                return Package.Current.Id.FullName ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string GetApplicationVersion()
        {
            try
            {
                PackageVersion v = Package.Current.Id.Version;
                return v.Major + "." + v.Minor + "." + v.Build + "." + v.Revision;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void Report(Action<string> onProgress, string message)
        {
            if (onProgress == null) return;
            try
            {
                onProgress(message);
            }
            catch
            {
                // Progress UI updates must not affect validation.
            }
        }
    }
}

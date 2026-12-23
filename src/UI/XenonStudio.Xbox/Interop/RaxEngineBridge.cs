using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Windows.Data.Json;
using XenonStudio.Xbox.Services;

namespace XenonStudio.Xbox.Interop
{
    public sealed class RaxProbeReport
    {
        public bool Ok { get; set; }
        public string AdapterName { get; set; } = string.Empty;
        public string ShaderModel { get; set; } = "unknown";
        public bool IsUma { get; set; }
        public bool IsCacheCoherentUma { get; set; }
        public bool SupportsDp4a { get; set; }
        public bool SupportsWaveOps { get; set; }
        public int WaveLaneCountMin { get; set; }
        public long GpuBudgetMb { get; set; }
        public long GpuCurrentUsageMb { get; set; }
        public double DefaultHeapBandwidthGbs { get; set; }
        public double UploadHeapBandwidthGbs { get; set; }
        public double RoundTripMedianUs { get; set; }
        public double Q4GemvGbs { get; set; }
        public bool Q4ParityOk { get; set; }
        public double Q4KGemvGbs { get; set; }
        public bool Q4KParityOk { get; set; }
        public double RmsNormMulGbs { get; set; }
        public bool RmsNormMulParityOk { get; set; }
        public double SwiGluGbs { get; set; }
        public bool SwiGluParityOk { get; set; }
        public string RawJson { get; set; } = string.Empty;
        public string Error { get; set; } = string.Empty;
    }

    public sealed class RaxEngineStatus
    {
        public bool Ok { get; set; }
        public bool Loaded { get; set; }
        public string EngineVersion { get; set; } = string.Empty;
        public string ModelPath { get; set; } = string.Empty;
        public string ModelName { get; set; } = string.Empty;
        public string Architecture { get; set; } = string.Empty;
        public string ChatFormat { get; set; } = "plain";
        public int Layers { get; set; }
        public int MaxCtx { get; set; }
        public bool GpuEnabled { get; set; }
        public string GpuAdapter { get; set; } = string.Empty;
        public int TotalMatrices { get; set; }
        public int GpuOffloadedMatrices { get; set; }
        public double GpuOffloadPct { get; set; }
        public double GpuUploadedMb { get; set; }
        public long GpuCurrentUsageMb { get; set; }
        public double WeightMb { get; set; }
        public string Error { get; set; } = string.Empty;
    }

    public sealed class RaxStreamGenerateResult
    {
        public bool Ok { get; set; }
        public bool Cancelled { get; set; }
        public bool GpuUsed { get; set; }
        public int PromptTokens { get; set; }
        public int GeneratedTokens { get; set; }
        public long ElapsedMs { get; set; }
        public long PrefillMs { get; set; }
        public long DecodeMs { get; set; }
        public double PrefillTokPerSec { get; set; }
        public double DecodeTokPerSec { get; set; }
        public string Text { get; set; } = string.Empty;
        public string Error { get; set; } = string.Empty;
    }

    /// <summary>
    /// Safe P/Invoke boundary to the RA-X native UWP AppContainer DLLs:
    /// <c>rax_probe.dll</c> (D3D12 capability &amp; kernel benchmark probe) and
    /// <c>rax_engine.dll</c> (RA-X-2.2 GGUF v2/v3 transformer + D3D12 cs_6_4 DP4A runtime).
    /// Degrades gracefully if either DLL is not packaged.
    /// </summary>
    public static class RaxEngineBridge
    {
        private const string ProbeDllName = "rax_probe.dll";
        private const string EngineDllName = "rax_engine.dll";

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NativeTokenCallback(IntPtr utf8Piece, IntPtr userData);

        [DllImport(ProbeDllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr rax_probe_run_json();

        [DllImport(ProbeDllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void rax_probe_free_string(IntPtr ptr);

        [DllImport(EngineDllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr rax_engine_load_model([In] byte[] pathUtf8NullTerminated, int nCtx, int useGpu);

        [DllImport(EngineDllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr rax_engine_unload_model();

        [DllImport(EngineDllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr rax_engine_status_json();

        [DllImport(EngineDllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr rax_engine_generate_stream(
            [In] byte[] promptUtf8NullTerminated,
            int maxTokens,
            float temperature,
            NativeTokenCallback cb,
            IntPtr userData);

        [DllImport(EngineDllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void rax_engine_free_string(IntPtr ptr);

        private static string ReadUtf8NullTerminated(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return string.Empty;
            int len = 0;
            while (Marshal.ReadByte(ptr, len) != 0) len++;
            if (len == 0) return string.Empty;
            byte[] buf = new byte[len];
            Marshal.Copy(ptr, buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }

        private static string ConsumeProbeString(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return string.Empty;
            try { return ReadUtf8NullTerminated(ptr); }
            finally { rax_probe_free_string(ptr); }
        }

        private static string ConsumeEngineString(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return string.Empty;
            try { return ReadUtf8NullTerminated(ptr); }
            finally { rax_engine_free_string(ptr); }
        }

        private static byte[] ToUtf8Z(string s)
        {
            return Encoding.UTF8.GetBytes((s ?? string.Empty) + "\0");
        }

        public static RaxProbeReport RunHardwareProbe()
        {
            RaxProbeReport report = new RaxProbeReport();
            try
            {
                string raw = ConsumeProbeString(rax_probe_run_json());
                report.RawJson = raw;
                JsonObject obj;
                if (!JsonObject.TryParse(raw, out obj))
                {
                    report.Ok = false;
                    report.Error = "Invalid JSON from rax_probe.dll";
                    return report;
                }
                report.Ok = JsonHelpers.GetBool(obj, "ok", false);
                report.AdapterName = JsonHelpers.GetString(obj, "adapter_name", string.Empty);
                report.ShaderModel = JsonHelpers.GetString(obj, "shader_model", "unknown");
                report.IsUma = JsonHelpers.GetBool(obj, "uma", false);
                report.IsCacheCoherentUma = JsonHelpers.GetBool(obj, "cache_coherent_uma", false);
                report.SupportsDp4a = JsonHelpers.GetBool(obj, "supports_dp4a", false);
                report.SupportsWaveOps = JsonHelpers.GetBool(obj, "wave_ops", false);
                report.WaveLaneCountMin = JsonHelpers.GetInt32(obj, "wave_lane_count_min", 0);
                report.GpuBudgetMb = JsonHelpers.GetInt64(obj, "gpu_budget_mb", 0);
                report.GpuCurrentUsageMb = JsonHelpers.GetInt64(obj, "gpu_current_usage_mb", 0);
                report.DefaultHeapBandwidthGbs = JsonHelpers.GetDouble(obj, "default_heap_bw_gbs", 0.0);
                report.UploadHeapBandwidthGbs = JsonHelpers.GetDouble(obj, "upload_heap_bw_gbs", 0.0);
                report.RoundTripMedianUs = JsonHelpers.GetDouble(obj, "rt_median_us", 0.0);
                report.Q4GemvGbs = JsonHelpers.GetDouble(obj, "q4_gemv_bw_gbs", 0.0);
                report.Q4ParityOk = JsonHelpers.GetBool(obj, "q4_parity_ok", false);
                report.Q4KGemvGbs = JsonHelpers.GetDouble(obj, "q4k_gemv_bw_gbs", 0.0);
                report.Q4KParityOk = JsonHelpers.GetBool(obj, "q4k_parity_ok", false);
                report.RmsNormMulGbs = JsonHelpers.GetDouble(obj, "rmsnorm_mul_bw_gbs", 0.0);
                report.RmsNormMulParityOk = JsonHelpers.GetBool(obj, "rmsnorm_mul_parity_ok", false);
                report.SwiGluGbs = JsonHelpers.GetDouble(obj, "swiglu_bw_gbs", 0.0);
                report.SwiGluParityOk = JsonHelpers.GetBool(obj, "swiglu_parity_ok", false);
                report.Error = JsonHelpers.GetString(obj, "error", string.Empty);
            }
            catch (DllNotFoundException)
            {
                report.Ok = false;
                report.Error = "rax_probe.dll not staged in package root";
            }
            catch (Exception ex)
            {
                report.Ok = false;
                report.Error = ex.GetType().Name + ": " + ex.Message;
            }
            return report;
        }

        private static RaxEngineStatus ParseEngineStatus(string raw)
        {
            RaxEngineStatus st = new RaxEngineStatus();
            JsonObject obj;
            if (!JsonObject.TryParse(raw ?? string.Empty, out obj))
            {
                st.Ok = false;
                st.Error = "Invalid JSON from rax_engine.dll";
                return st;
            }
            st.Ok = JsonHelpers.GetBool(obj, "ok", false);
            st.Loaded = JsonHelpers.GetBool(obj, "loaded", false);
            st.EngineVersion = JsonHelpers.GetString(obj, "engine_version", "RA-X-2.2");
            st.ModelPath = JsonHelpers.GetString(obj, "model_path", string.Empty);
            st.ModelName = JsonHelpers.GetString(obj, "model_name", string.Empty);
            st.Architecture = JsonHelpers.GetString(obj, "architecture", string.Empty);
            st.ChatFormat = JsonHelpers.GetString(obj, "chat_format", "plain");
            st.Layers = JsonHelpers.GetInt32(obj, "layers", 0);
            st.MaxCtx = JsonHelpers.GetInt32(obj, "max_ctx", 0);
            st.GpuEnabled = JsonHelpers.GetBool(obj, "gpu_enabled", false);
            st.GpuAdapter = JsonHelpers.GetString(obj, "gpu_adapter", string.Empty);
            st.TotalMatrices = JsonHelpers.GetInt32(obj, "total_matrices", 0);
            st.GpuOffloadedMatrices = JsonHelpers.GetInt32(obj, "gpu_offloaded_matrices", 0);
            st.GpuOffloadPct = JsonHelpers.GetDouble(obj, "gpu_offload_pct", 0.0);
            st.GpuUploadedMb = JsonHelpers.GetDouble(obj, "gpu_uploaded_mb", 0.0);
            st.GpuCurrentUsageMb = JsonHelpers.GetInt64(obj, "gpu_current_usage_mb", 0);
            st.WeightMb = JsonHelpers.GetDouble(obj, "weight_mb", 0.0);
            st.Error = JsonHelpers.GetString(obj, "error", string.Empty);
            return st;
        }

        public static RaxEngineStatus GetEngineStatus()
        {
            try
            {
                return ParseEngineStatus(ConsumeEngineString(rax_engine_status_json()));
            }
            catch (DllNotFoundException)
            {
                return new RaxEngineStatus { Ok = false, Error = "rax_engine.dll not staged in package root" };
            }
            catch (Exception ex)
            {
                return new RaxEngineStatus { Ok = false, Error = ex.GetType().Name + ": " + ex.Message };
            }
        }

        public static RaxEngineStatus LoadModel(string fullPath, int nCtx = 2048, bool useGpu = true)
        {
            try
            {
                string raw = ConsumeEngineString(rax_engine_load_model(ToUtf8Z(fullPath), nCtx, useGpu ? 1 : 0));
                return ParseEngineStatus(raw);
            }
            catch (DllNotFoundException)
            {
                return new RaxEngineStatus { Ok = false, Error = "rax_engine.dll not staged in package root" };
            }
            catch (Exception ex)
            {
                return new RaxEngineStatus { Ok = false, Error = ex.GetType().Name + ": " + ex.Message };
            }
        }

        public static RaxEngineStatus UnloadModel()
        {
            try
            {
                return ParseEngineStatus(ConsumeEngineString(rax_engine_unload_model()));
            }
            catch (DllNotFoundException)
            {
                return new RaxEngineStatus { Ok = false, Error = "rax_engine.dll not staged in package root" };
            }
            catch (Exception ex)
            {
                return new RaxEngineStatus { Ok = false, Error = ex.GetType().Name + ": " + ex.Message };
            }
        }

        public static RaxStreamGenerateResult GenerateStream(
            string prompt,
            int maxTokens,
            float temperature,
            Action<string> onDelta,
            CancellationToken ct)
        {
            RaxStreamGenerateResult res = new RaxStreamGenerateResult();
            try
            {
                NativeTokenCallback nativeCb = (piecePtr, userData) =>
                {
                    if (ct.IsCancellationRequested) return 0;
                    string piece = ReadUtf8NullTerminated(piecePtr);
                    if (!string.IsNullOrEmpty(piece) && onDelta != null)
                    {
                        onDelta(piece);
                    }
                    return ct.IsCancellationRequested ? 0 : 1;
                };

                string raw = ConsumeEngineString(rax_engine_generate_stream(
                    ToUtf8Z(prompt),
                    Math.Max(1, maxTokens),
                    temperature,
                    nativeCb,
                    IntPtr.Zero));
                GC.KeepAlive(nativeCb);

                JsonObject obj;
                if (!JsonObject.TryParse(raw, out obj))
                {
                    res.Error = "Invalid JSON from rax_engine_generate_stream";
                    return res;
                }
                res.Ok = JsonHelpers.GetBool(obj, "ok", false);
                res.Cancelled = JsonHelpers.GetBool(obj, "cancelled", false);
                res.GpuUsed = JsonHelpers.GetBool(obj, "gpu_used", false);
                res.PromptTokens = JsonHelpers.GetInt32(obj, "prompt_tokens", 0);
                res.GeneratedTokens = JsonHelpers.GetInt32(obj, "generated_tokens", 0);
                res.ElapsedMs = JsonHelpers.GetInt64(obj, "elapsed_ms", 0);
                res.PrefillMs = JsonHelpers.GetInt64(obj, "prefill_ms", 0);
                res.DecodeMs = JsonHelpers.GetInt64(obj, "decode_ms", 0);
                res.PrefillTokPerSec = JsonHelpers.GetDouble(obj, "prefill_tok_s", 0.0);
                res.DecodeTokPerSec = JsonHelpers.GetDouble(obj, "decode_tok_s", 0.0);
                res.Text = JsonHelpers.GetString(obj, "text", string.Empty);
                res.Error = JsonHelpers.GetString(obj, "error", string.Empty);
            }
            catch (DllNotFoundException)
            {
                res.Error = "rax_engine.dll not staged in package root";
            }
            catch (Exception ex)
            {
                res.Error = ex.GetType().Name + ": " + ex.Message;
            }
            return res;
        }
    }
}

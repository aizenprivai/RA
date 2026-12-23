using System;
using System.Runtime.InteropServices;
using System.Text;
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

    /// <summary>
    /// Safe P/Invoke boundary to the optional RA-X native D3D12 hardware &amp; compute probe DLL
    /// (<c>rax_probe.dll</c>). Degrades gracefully when the probe DLL is not packaged.
    /// </summary>
    public static class RaxEngineBridge
    {
        private const string DllName = "rax_probe.dll";

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr rax_probe_run_json();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void rax_probe_free_string(IntPtr ptr);

        private static string ConsumeNativeString(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero)
            {
                return string.Empty;
            }
            try
            {
                int len = 0;
                while (Marshal.ReadByte(ptr, len) != 0)
                {
                    len++;
                }
                if (len == 0)
                {
                    return string.Empty;
                }
                byte[] buf = new byte[len];
                Marshal.Copy(ptr, buf, 0, len);
                return Encoding.UTF8.GetString(buf);
            }
            finally
            {
                rax_probe_free_string(ptr);
            }
        }

        public static RaxProbeReport RunHardwareProbe()
        {
            RaxProbeReport report = new RaxProbeReport();
            try
            {
                string raw = ConsumeNativeString(rax_probe_run_json());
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
    }
}

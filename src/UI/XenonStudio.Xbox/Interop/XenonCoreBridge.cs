using System;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Data.Json;

namespace XenonStudio.Xbox.Interop
{
    public sealed class CoreCallResult
    {
        public bool Ok { get; set; }
        public string Version { get; set; }
        public string Summary { get; set; }
        public string RawJson { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// Safe P/Invoke boundary to the UWP-compiled Rust core engine (<c>xenon_core.dll</c>).
    /// Never throws unhandled native load errors so the Xenon Cockpit shell can report
    /// exact diagnostics if the native DLL is absent or rejected by the Xbox runtime.
    /// </summary>
    public static class XenonCoreBridge
    {
        private const string DllName = "xenon_core.dll";

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr xenon_core_version();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr xenon_core_health_check();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr xenon_core_dispatch_json(byte[] requestUtf8NullTerminated);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void xenon_core_free_string(IntPtr ptr);

        private static string ConsumeRustString(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero)
            {
                return string.Empty;
            }
            try
            {
                int length = 0;
                while (Marshal.ReadByte(ptr, length) != 0)
                {
                    length++;
                }
                if (length == 0)
                {
                    return string.Empty;
                }
                byte[] buffer = new byte[length];
                Marshal.Copy(ptr, buffer, 0, length);
                return Encoding.UTF8.GetString(buffer);
            }
            finally
            {
                xenon_core_free_string(ptr);
            }
        }

        public static CoreCallResult RunHealthCheck()
        {
            CoreCallResult result = new CoreCallResult();
            try
            {
                string version = ConsumeRustString(xenon_core_version());
                string json = ConsumeRustString(xenon_core_health_check());
                result.Version = version;
                result.RawJson = json;

                JsonObject obj;
                if (JsonObject.TryParse(json, out obj))
                {
                    result.Ok = obj.GetNamedBoolean("ok", false);
                    int count = 0;
                    if (obj.ContainsKey("checks"))
                    {
                        JsonArray arr = obj.GetNamedArray("checks");
                        count = arr.Count;
                    }
                    result.Summary = string.Format("v{0} · {1}/6 checks", version, count);
                }
                else
                {
                    result.Ok = false;
                    result.Summary = "Invalid JSON response";
                }
            }
            catch (DllNotFoundException ex)
            {
                result.Ok = false;
                result.Error = ex.Message;
                result.Summary = "DLL non trouvée";
                result.RawJson = "{\"ok\":false,\"error\":\"xenon_core.dll not found in package root\"}";
            }
            catch (BadImageFormatException ex)
            {
                result.Ok = false;
                result.Error = ex.Message;
                result.Summary = "Architecture incompatible";
                result.RawJson = "{\"ok\":false,\"error\":\"xenon_core.dll architecture mismatch\"}";
            }
            catch (Exception ex)
            {
                result.Ok = false;
                result.Error = ex.Message;
                result.Summary = ex.GetType().Name;
                result.RawJson = "{\"ok\":false,\"error\":\"" + EscapeJson(ex.Message) + "\"}";
            }
            return result;
        }

        public static CoreCallResult ExecuteInternalTerminal(string line)
        {
            string safeLine = line ?? string.Empty;
            string payload = "{\"command\":\"terminal.exec\",\"payload\":{\"line\":\"" + EscapeJson(safeLine) + "\"}}";
            CoreCallResult raw = DispatchJson(payload);
            if (string.IsNullOrEmpty(raw.RawJson))
            {
                return raw;
            }

            JsonObject obj;
            if (JsonObject.TryParse(raw.RawJson, out obj) && obj.ContainsKey("result"))
            {
                JsonObject resObj = obj.GetNamedObject("result");
                raw.Ok = obj.GetNamedBoolean("ok", false);
                raw.Summary = resObj.GetNamedString("output", raw.RawJson);
            }
            else if (JsonObject.TryParse(raw.RawJson, out obj) && obj.ContainsKey("error"))
            {
                raw.Summary = obj.GetNamedString("error", raw.RawJson);
            }
            else
            {
                raw.Summary = raw.RawJson;
            }
            return raw;
        }

        public static CoreCallResult DispatchJson(string jsonRequest)
        {
            CoreCallResult result = new CoreCallResult();
            try
            {
                string input = jsonRequest ?? "{}";
                byte[] utf8 = Encoding.UTF8.GetBytes(input + "\0");
                string response = ConsumeRustString(xenon_core_dispatch_json(utf8));
                result.RawJson = response;
                JsonObject obj;
                if (JsonObject.TryParse(response, out obj))
                {
                    result.Ok = obj.GetNamedBoolean("ok", false);
                }
            }
            catch (DllNotFoundException ex)
            {
                result.Ok = false;
                result.Error = ex.Message;
                result.Summary = "[fallback] xenon_core.dll not loaded. Native Rust engine is built by GitHub Actions (windows-2022).";
                result.RawJson = "{\"ok\":false,\"error\":\"xenon_core.dll not found\"}";
            }
            catch (Exception ex)
            {
                result.Ok = false;
                result.Error = ex.Message;
                result.Summary = "[error] " + ex.Message;
                result.RawJson = "{\"ok\":false,\"error\":\"" + EscapeJson(ex.Message) + "\"}";
            }
            return result;
        }

        private static string EscapeJson(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }
            return value
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n")
                .Replace("\t", "\\t");
        }
    }
}

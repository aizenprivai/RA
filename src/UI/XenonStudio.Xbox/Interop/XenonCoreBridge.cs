using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Data.Json;
using XenonStudio.Xbox.Models;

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
                    result.Summary = string.Format("v{0} · {1}/{1} checks", version, count);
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
                result.Summary = "DLL not found";
                result.RawJson = "{\"ok\":false,\"error\":\"xenon_core.dll not found in package root\"}";
            }
            catch (BadImageFormatException ex)
            {
                result.Ok = false;
                result.Error = ex.Message;
                result.Summary = "Architecture mismatch";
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

        public static TerminalExecResult ExecuteTerminalWithState(string line, string stateJson)
        {
            TerminalExecResult fallback = new TerminalExecResult
            {
                Ok = false,
                Internal = true,
                Command = line ?? string.Empty,
                Action = "none",
                TargetPath = string.Empty,
                Output = string.Empty
            };

            JsonObject req = new JsonObject();
            req.SetNamedValue("command", JsonValue.CreateStringValue("terminal.exec"));
            JsonObject payload = new JsonObject();
            payload.SetNamedValue("line", JsonValue.CreateStringValue(line ?? string.Empty));
            if (!string.IsNullOrEmpty(stateJson))
            {
                JsonObject parsedState;
                if (JsonObject.TryParse(stateJson, out parsedState))
                {
                    payload.SetNamedValue("state", parsedState);
                }
            }
            req.SetNamedValue("payload", payload);

            CoreCallResult call = DispatchJson(req.Stringify());
            JsonObject root;
            if (!JsonObject.TryParse(call.RawJson, out root) || !root.ContainsKey("result"))
            {
                fallback.Output = string.IsNullOrEmpty(call.Summary) ? call.RawJson : call.Summary;
                return fallback;
            }

            JsonObject res = root.GetNamedObject("result");
            fallback.Ok = res.GetNamedBoolean("ok", false);
            fallback.Internal = res.GetNamedBoolean("internal", true);
            fallback.Command = res.GetNamedString("command", string.Empty);
            fallback.Action = res.GetNamedString("action", "none");
            fallback.TargetPath = res.GetNamedString("target_path", string.Empty);
            fallback.Output = res.GetNamedString("output", string.Empty);

            if (res.ContainsKey("styled_lines") && res["styled_lines"].ValueType == JsonValueType.Array)
            {
                JsonArray linesArr = res.GetNamedArray("styled_lines");
                for (uint i = 0; i < linesArr.Count; i++)
                {
                    JsonArray spansArr = linesArr.GetArrayAt(i);
                    List<StyledTerminalSpan> row = new List<StyledTerminalSpan>();
                    for (uint j = 0; j < spansArr.Count; j++)
                    {
                        JsonObject sp = spansArr.GetObjectAt(j);
                        row.Add(new StyledTerminalSpan
                        {
                            Text = sp.GetNamedString("text", string.Empty),
                            Tone = sp.GetNamedString("tone", "primary")
                        });
                    }
                    fallback.StyledLines.Add(row);
                }
            }
            return fallback;
        }

        public static List<TemplateInfoView> ListTemplates()
        {
            List<TemplateInfoView> list = new List<TemplateInfoView>();
            CoreCallResult call = DispatchJson("{\"command\":\"templates.list\",\"payload\":{}}");
            JsonObject root;
            if (!JsonObject.TryParse(call.RawJson, out root) || !root.ContainsKey("templates"))
            {
                return list;
            }
            JsonArray arr = root.GetNamedArray("templates");
            for (uint i = 0; i < arr.Count; i++)
            {
                JsonObject t = arr.GetObjectAt(i);
                list.Add(new TemplateInfoView
                {
                    Id = t.GetNamedString("id", string.Empty),
                    Name = t.GetNamedString("name", string.Empty),
                    Language = t.GetNamedString("language", "plain"),
                    Description = t.GetNamedString("description", string.Empty),
                    CanRunOnXbox = t.GetNamedBoolean("can_run_on_xbox", false),
                    BuildStrategy = t.GetNamedString("build_strategy", string.Empty)
                });
            }
            return list;
        }

        public static List<TemplateFileItem> GenerateTemplate(string templateId, string projectName)
        {
            List<TemplateFileItem> files = new List<TemplateFileItem>();
            JsonObject req = new JsonObject();
            req.SetNamedValue("command", JsonValue.CreateStringValue("templates.generate"));
            JsonObject payload = new JsonObject();
            payload.SetNamedValue("template_id", JsonValue.CreateStringValue(templateId ?? "general-source"));
            payload.SetNamedValue("project_name", JsonValue.CreateStringValue(projectName ?? "Project"));
            req.SetNamedValue("payload", payload);

            CoreCallResult call = DispatchJson(req.Stringify());
            JsonObject root;
            if (!JsonObject.TryParse(call.RawJson, out root) || !root.ContainsKey("result"))
            {
                return files;
            }
            JsonObject res = root.GetNamedObject("result");
            if (!res.ContainsKey("files"))
            {
                return files;
            }
            JsonArray arr = res.GetNamedArray("files");
            for (uint i = 0; i < arr.Count; i++)
            {
                JsonObject f = arr.GetObjectAt(i);
                files.Add(new TemplateFileItem
                {
                    RelativePath = f.GetNamedString("relative_path", string.Empty),
                    Content = f.GetNamedString("content", string.Empty)
                });
            }
            return files;
        }

        public static string DetectLanguage(string path)
        {
            JsonObject req = new JsonObject();
            req.SetNamedValue("command", JsonValue.CreateStringValue("syntax.detect"));
            JsonObject payload = new JsonObject();
            payload.SetNamedValue("path", JsonValue.CreateStringValue(path ?? string.Empty));
            req.SetNamedValue("payload", payload);
            CoreCallResult call = DispatchJson(req.Stringify());
            JsonObject root;
            if (JsonObject.TryParse(call.RawJson, out root) && root.ContainsKey("language"))
            {
                return root.GetNamedString("language", "plain");
            }
            return "plain";
        }

        public static List<SyntaxTokenInfo> TokenizeSource(string language, string source)
        {
            List<SyntaxTokenInfo> tokens = new List<SyntaxTokenInfo>();
            JsonObject req = new JsonObject();
            req.SetNamedValue("command", JsonValue.CreateStringValue("tokenize"));
            JsonObject payload = new JsonObject();
            payload.SetNamedValue("language", JsonValue.CreateStringValue(language ?? "plain"));
            payload.SetNamedValue("source", JsonValue.CreateStringValue(source ?? string.Empty));
            req.SetNamedValue("payload", payload);

            CoreCallResult call = DispatchJson(req.Stringify());
            JsonObject root;
            if (!JsonObject.TryParse(call.RawJson, out root) || !root.ContainsKey("tokens"))
            {
                return tokens;
            }
            JsonArray arr = root.GetNamedArray("tokens");
            for (uint i = 0; i < arr.Count; i++)
            {
                JsonObject tok = arr.GetObjectAt(i);
                tokens.Add(new SyntaxTokenInfo
                {
                    Kind = tok.GetNamedString("kind", "identifier"),
                    Utf16Start = (int)tok.GetNamedNumber("utf16_start", 0),
                    Utf16Len = (int)tok.GetNamedNumber("utf16_len", 0)
                });
            }
            return tokens;
        }

        public static List<AgentProfileView> ListAgents()
        {
            List<AgentProfileView> list = new List<AgentProfileView>();
            CoreCallResult call = DispatchJson("{\"command\":\"agents.list\",\"payload\":{}}");
            JsonObject root;
            if (!JsonObject.TryParse(call.RawJson, out root) || !root.ContainsKey("agents"))
            {
                return list;
            }
            JsonArray arr = root.GetNamedArray("agents");
            for (uint i = 0; i < arr.Count; i++)
            {
                JsonObject a = arr.GetObjectAt(i);
                list.Add(new AgentProfileView
                {
                    Id = a.GetNamedString("id", string.Empty),
                    DisplayName = a.GetNamedString("display_name", string.Empty),
                    PillLabel = a.GetNamedString("pill_label", string.Empty),
                    Role = a.GetNamedString("role", string.Empty),
                    Custom = a.GetNamedBoolean("custom", false),
                    AdaptiveCoordinator = a.GetNamedBoolean("adaptive_coordinator", false)
                });
            }
            return list;
        }

        public static CoreCallResult CreateCustomAgent(string id, string displayName, string pillLabel, string role, string prompt)
        {
            JsonObject req = new JsonObject();
            req.SetNamedValue("command", JsonValue.CreateStringValue("agents.create_custom"));
            JsonObject payload = new JsonObject();
            payload.SetNamedValue("id", JsonValue.CreateStringValue(id ?? string.Empty));
            payload.SetNamedValue("display_name", JsonValue.CreateStringValue(displayName ?? string.Empty));
            payload.SetNamedValue("pill_label", JsonValue.CreateStringValue(pillLabel ?? string.Empty));
            payload.SetNamedValue("role", JsonValue.CreateStringValue(role ?? string.Empty));
            payload.SetNamedValue("system_prompt", JsonValue.CreateStringValue(prompt ?? string.Empty));
            JsonArray perms = new JsonArray();
            perms.Add(JsonValue.CreateStringValue("read_file"));
            payload.SetNamedValue("allowed_permissions", perms);
            req.SetNamedValue("payload", payload);
            return DispatchJson(req.Stringify());
        }

        public static CoreCallResult ValidatePluginManifest(string manifestJson)
        {
            JsonObject parsed;
            if (!JsonObject.TryParse(manifestJson ?? string.Empty, out parsed))
            {
                return new CoreCallResult
                {
                    Ok = false,
                    RawJson = "{\"ok\":false,\"error\":\"Invalid JSON manifest\"}"
                };
            }
            JsonObject req = new JsonObject();
            req.SetNamedValue("command", JsonValue.CreateStringValue("skills.validate"));
            req.SetNamedValue("payload", parsed);
            return DispatchJson(req.Stringify());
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
                    if (obj.ContainsKey("error") && obj["error"].ValueType == JsonValueType.String)
                    {
                        result.Error = obj.GetNamedString("error", string.Empty);
                    }
                }
            }
            catch (DllNotFoundException ex)
            {
                result.Ok = false;
                result.Error = ex.Message;
                result.Summary = "[fallback] xenon_core.dll not loaded.";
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

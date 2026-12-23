using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Data.Json;
using XenonStudio.Xbox.Models;
using XenonStudio.Xbox.Services;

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

    public sealed class PermissionCheckResult
    {
        public bool Ok { get; set; }
        public string Decision { get; set; }
        public string Target { get; set; }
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
        private static extern IntPtr xenon_core_dispatch_json([In] byte[] requestUtf8NullTerminated);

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
                    result.Ok = JsonHelpers.GetBool(obj, "ok", false);
                    int passed = 0;
                    int total = 0;
                    JsonArray arr;
                    if (JsonHelpers.TryGetArray(obj, "checks", out arr))
                    {
                        total = (int)arr.Count;
                        for (uint i = 0; i < arr.Count; i++)
                        {
                            if (arr[(int)i].ValueType == JsonValueType.Object &&
                                JsonHelpers.GetBool(arr.GetObjectAt(i), "ok", false))
                            {
                                passed++;
                            }
                        }
                    }
                    result.Summary = string.Format("v{0} · {1}/{2} checks", version, passed, total);
                }
                else
                {
                    result.Ok = false;
                    result.Summary = "Réponse JSON invalide";
                }
            }
            catch (DllNotFoundException ex)
            {
                result.Ok = false;
                result.Error = ex.Message;
                result.Summary = "DLL introuvable";
                result.RawJson = JsonHelpers.BuildErrorJson("xenon_core.dll not found in package root");
            }
            catch (BadImageFormatException ex)
            {
                result.Ok = false;
                result.Error = ex.Message;
                result.Summary = "Architecture incompatible";
                result.RawJson = JsonHelpers.BuildErrorJson("xenon_core.dll architecture mismatch");
            }
            catch (Exception ex)
            {
                result.Ok = false;
                result.Error = ex.Message;
                result.Summary = ex.GetType().Name;
                result.RawJson = JsonHelpers.BuildErrorJson(ex.Message);
            }
            return result;
        }

        // ---- Terminal ----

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
            JsonHelpers.SetSafeString(req, "command", "terminal.exec");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "line", line ?? string.Empty);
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
            JsonObject res;
            if (!JsonObject.TryParse(call.RawJson, out root) || !JsonHelpers.TryGetObject(root, "result", out res))
            {
                fallback.Output = string.IsNullOrEmpty(call.Summary) ? call.RawJson : call.Summary;
                return fallback;
            }

            fallback.Ok = JsonHelpers.GetBool(res, "ok", false);
            fallback.Internal = JsonHelpers.GetBool(res, "internal", true);
            fallback.Command = JsonHelpers.GetString(res, "command");
            fallback.Action = JsonHelpers.GetString(res, "action", "none");
            fallback.TargetPath = JsonHelpers.GetString(res, "target_path");
            fallback.Output = JsonHelpers.GetString(res, "output");

            JsonArray linesArr;
            if (JsonHelpers.TryGetArray(res, "styled_lines", out linesArr))
            {
                for (uint i = 0; i < linesArr.Count; i++)
                {
                    if (linesArr[(int)i].ValueType != JsonValueType.Array) continue;
                    JsonArray spansArr = linesArr.GetArrayAt(i);
                    List<StyledTerminalSpan> row = new List<StyledTerminalSpan>();
                    for (uint j = 0; j < spansArr.Count; j++)
                    {
                        if (spansArr[(int)j].ValueType != JsonValueType.Object) continue;
                        JsonObject sp = spansArr.GetObjectAt(j);
                        row.Add(new StyledTerminalSpan
                        {
                            Text = JsonHelpers.GetString(sp, "text"),
                            Tone = JsonHelpers.GetString(sp, "tone", "primary")
                        });
                    }
                    fallback.StyledLines.Add(row);
                }
            }
            return fallback;
        }

        public static List<TerminalSuggestionView> SuggestTerminalCommands(string prefix, string stateJson, int limit = 8)
        {
            List<TerminalSuggestionView> list = new List<TerminalSuggestionView>();
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "terminal.suggest");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "prefix", prefix ?? string.Empty);
            JsonHelpers.SetSafeNumber(payload, "limit", limit);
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
            JsonArray arr;
            if (!JsonObject.TryParse(call.RawJson, out root) || !JsonHelpers.TryGetArray(root, "suggestions", out arr))
            {
                return list;
            }
            for (uint i = 0; i < arr.Count; i++)
            {
                if (arr[(int)i].ValueType != JsonValueType.Object) continue;
                JsonObject o = arr.GetObjectAt(i);
                list.Add(new TerminalSuggestionView
                {
                    Text = JsonHelpers.GetString(o, "text"),
                    Display = JsonHelpers.GetString(o, "display"),
                    Kind = JsonHelpers.GetString(o, "kind"),
                    Description = JsonHelpers.GetString(o, "description"),
                    ReplaceStart = JsonHelpers.GetInt32(o, "replace_start")
                });
            }
            return list;
        }

        // ---- Templates ----

        public static List<TemplateInfoView> ListTemplates()
        {
            List<TemplateInfoView> list = new List<TemplateInfoView>();
            CoreCallResult call = DispatchJson("{\"command\":\"templates.list\",\"payload\":{}}");
            JsonObject root;
            JsonArray arr;
            if (!JsonObject.TryParse(call.RawJson, out root) || !JsonHelpers.TryGetArray(root, "templates", out arr))
            {
                return list;
            }
            for (uint i = 0; i < arr.Count; i++)
            {
                if (arr[(int)i].ValueType != JsonValueType.Object) continue;
                JsonObject t = arr.GetObjectAt(i);
                list.Add(new TemplateInfoView
                {
                    Id = JsonHelpers.GetString(t, "id"),
                    Name = JsonHelpers.GetString(t, "name"),
                    Language = JsonHelpers.GetString(t, "language", "plain"),
                    Description = JsonHelpers.GetString(t, "description"),
                    CanRunOnXbox = JsonHelpers.GetBool(t, "can_run_on_xbox", false),
                    BuildStrategy = JsonHelpers.GetString(t, "build_strategy")
                });
            }
            return list;
        }

        public static List<TemplateFileItem> GenerateTemplate(string templateId, string projectName)
        {
            List<TemplateFileItem> files = new List<TemplateFileItem>();
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "templates.generate");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "template_id", templateId ?? "general-source");
            JsonHelpers.SetSafeString(payload, "project_name", projectName ?? "Project");
            req.SetNamedValue("payload", payload);

            CoreCallResult call = DispatchJson(req.Stringify());
            JsonObject root;
            JsonObject res;
            JsonArray arr;
            if (!JsonObject.TryParse(call.RawJson, out root) ||
                !JsonHelpers.TryGetObject(root, "result", out res) ||
                !JsonHelpers.TryGetArray(res, "files", out arr))
            {
                return files;
            }
            for (uint i = 0; i < arr.Count; i++)
            {
                if (arr[(int)i].ValueType != JsonValueType.Object) continue;
                JsonObject f = arr.GetObjectAt(i);
                files.Add(new TemplateFileItem
                {
                    RelativePath = JsonHelpers.GetString(f, "relative_path"),
                    Content = JsonHelpers.GetString(f, "content")
                });
            }
            return files;
        }

        // ---- Code Studio Intelligence ----

        public static string DetectLanguage(string path)
        {
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "syntax.detect");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "path", path ?? string.Empty);
            req.SetNamedValue("payload", payload);
            CoreCallResult call = DispatchJson(req.Stringify());
            JsonObject root;
            if (JsonObject.TryParse(call.RawJson, out root))
            {
                return JsonHelpers.GetString(root, "language", "plain");
            }
            return "plain";
        }

        public static List<SyntaxTokenInfo> TokenizeSource(string language, string source)
        {
            List<SyntaxTokenInfo> tokens = new List<SyntaxTokenInfo>();
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "tokenize");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "language", language ?? "plain");
            JsonHelpers.SetSafeString(payload, "source", source ?? string.Empty);
            req.SetNamedValue("payload", payload);

            CoreCallResult call = DispatchJson(req.Stringify());
            JsonObject root;
            JsonArray arr;
            if (!JsonObject.TryParse(call.RawJson, out root) || !JsonHelpers.TryGetArray(root, "tokens", out arr))
            {
                return tokens;
            }
            for (uint i = 0; i < arr.Count; i++)
            {
                if (arr[(int)i].ValueType != JsonValueType.Object) continue;
                JsonObject tok = arr.GetObjectAt(i);
                tokens.Add(new SyntaxTokenInfo
                {
                    Kind = JsonHelpers.GetString(tok, "kind", "identifier"),
                    Utf16Start = JsonHelpers.GetInt32(tok, "utf16_start", 0),
                    Utf16Len = JsonHelpers.GetInt32(tok, "utf16_len", 0)
                });
            }
            return tokens;
        }

        public static List<SymbolInfoView> ExtractSymbols(string language, string source)
        {
            List<SymbolInfoView> list = new List<SymbolInfoView>();
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "symbols.extract");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "language", language ?? "plain");
            JsonHelpers.SetSafeString(payload, "source", source ?? string.Empty);
            req.SetNamedValue("payload", payload);

            CoreCallResult call = DispatchJson(req.Stringify());
            JsonObject root;
            JsonArray arr;
            if (!JsonObject.TryParse(call.RawJson, out root) || !JsonHelpers.TryGetArray(root, "symbols", out arr))
            {
                return list;
            }
            for (uint i = 0; i < arr.Count; i++)
            {
                if (arr[(int)i].ValueType != JsonValueType.Object) continue;
                JsonObject s = arr.GetObjectAt(i);
                list.Add(new SymbolInfoView
                {
                    Name = JsonHelpers.GetString(s, "name"),
                    Kind = JsonHelpers.GetString(s, "kind"),
                    Line = JsonHelpers.GetInt32(s, "line", 1),
                    Column = JsonHelpers.GetInt32(s, "column", 1),
                    Utf16Start = JsonHelpers.GetInt32(s, "utf16_start", 0),
                    Parent = JsonHelpers.GetString(s, "parent"),
                    Detail = JsonHelpers.GetString(s, "detail")
                });
            }
            return list;
        }

        public static BracketMatchView MatchBracket(string language, string source, int cursorUtf16, bool includeAngles = false)
        {
            BracketMatchView view = new BracketMatchView();
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "editor.match_bracket");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "language", language ?? "plain");
            JsonHelpers.SetSafeString(payload, "source", source ?? string.Empty);
            JsonHelpers.SetSafeNumber(payload, "cursor_utf16", Math.Max(0, cursorUtf16));
            payload.SetNamedValue("include_angles", JsonValue.CreateBooleanValue(includeAngles));
            req.SetNamedValue("payload", payload);

            CoreCallResult call = DispatchJson(req.Stringify());
            JsonObject root;
            JsonObject res;
            if (JsonObject.TryParse(call.RawJson, out root) && JsonHelpers.TryGetObject(root, "result", out res))
            {
                view.Matched = JsonHelpers.GetBool(res, "matched");
                view.Unbalanced = JsonHelpers.GetBool(res, "unbalanced");
                view.Bracket = JsonHelpers.GetString(res, "bracket");
                view.OpenUtf16 = JsonHelpers.GetInt32(res, "open_utf16");
                view.CloseUtf16 = JsonHelpers.GetInt32(res, "close_utf16");
                view.OpenLine = JsonHelpers.GetInt32(res, "open_line");
                view.CloseLine = JsonHelpers.GetInt32(res, "close_line");
            }
            return view;
        }

        public static FormatCodeResult FormatCode(string language, string source, int indentSize = 4, bool useTabs = false)
        {
            FormatCodeResult view = new FormatCodeResult { Ok = false, Formatted = source ?? string.Empty };
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "editor.format");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "language", language ?? "plain");
            JsonHelpers.SetSafeString(payload, "source", source ?? string.Empty);
            JsonHelpers.SetSafeNumber(payload, "indent_size", indentSize);
            payload.SetNamedValue("use_tabs", JsonValue.CreateBooleanValue(useTabs));
            payload.SetNamedValue("collapse_blank_lines", JsonValue.CreateBooleanValue(true));
            req.SetNamedValue("payload", payload);

            CoreCallResult call = DispatchJson(req.Stringify());
            JsonObject root;
            JsonObject res;
            if (JsonObject.TryParse(call.RawJson, out root) && JsonHelpers.TryGetObject(root, "result", out res))
            {
                view.Ok = true;
                view.Formatted = JsonHelpers.GetString(res, "formatted", source ?? string.Empty);
                view.Changed = JsonHelpers.GetBool(res, "changed");
                view.LinesModified = JsonHelpers.GetInt32(res, "lines_modified");
            }
            return view;
        }

        public static DiffComputeResult ComputeDiff(string oldText, string newText, int contextLines = 3)
        {
            DiffComputeResult view = new DiffComputeResult { Ok = false };
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "diff");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "old", oldText ?? string.Empty);
            JsonHelpers.SetSafeString(payload, "new", newText ?? string.Empty);
            JsonHelpers.SetSafeNumber(payload, "context_lines", contextLines);
            req.SetNamedValue("payload", payload);

            CoreCallResult call = DispatchJson(req.Stringify());
            JsonObject root;
            JsonObject res;
            if (JsonObject.TryParse(call.RawJson, out root) && JsonHelpers.TryGetObject(root, "result", out res))
            {
                view.Ok = true;
                view.Unified = JsonHelpers.GetString(res, "unified");
                JsonObject stats;
                if (JsonHelpers.TryGetObject(res, "stats", out stats))
                {
                    view.Added = JsonHelpers.GetInt32(stats, "added");
                    view.Removed = JsonHelpers.GetInt32(stats, "removed");
                    view.Unchanged = JsonHelpers.GetInt32(stats, "unchanged");
                }
            }
            return view;
        }

        // ---- Stateful Orchestration Engine ----

        public static string GetOrchestrationSnapshot()
        {
            CoreCallResult call = DispatchJson("{\"command\":\"orchestration.snapshot\",\"payload\":{}}");
            JsonObject root;
            JsonObject snap;
            if (JsonObject.TryParse(call.RawJson, out root) && JsonHelpers.TryGetObject(root, "snapshot", out snap))
            {
                return snap.Stringify();
            }
            return null;
        }

        public static CoreCallResult RestoreOrchestrationSnapshot(string snapshotJson)
        {
            JsonObject snap;
            if (!JsonObject.TryParse(snapshotJson ?? string.Empty, out snap))
            {
                return new CoreCallResult { Ok = false, Error = "Snapshot JSON invalide", RawJson = JsonHelpers.BuildErrorJson("Invalid snapshot JSON") };
            }
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "orchestration.restore");
            JsonObject payload = new JsonObject();
            payload.SetNamedValue("snapshot", snap);
            req.SetNamedValue("payload", payload);
            return DispatchJson(req.Stringify());
        }

        public static List<AgentProfileView> ListAgents()
        {
            List<AgentProfileView> list = new List<AgentProfileView>();
            CoreCallResult call = DispatchJson("{\"command\":\"agents.list\",\"payload\":{}}");
            JsonObject root;
            JsonArray arr;
            if (!JsonObject.TryParse(call.RawJson, out root) || !JsonHelpers.TryGetArray(root, "agents", out arr))
            {
                return list;
            }
            for (uint i = 0; i < arr.Count; i++)
            {
                if (arr[(int)i].ValueType != JsonValueType.Object) continue;
                JsonObject a = arr.GetObjectAt(i);
                list.Add(new AgentProfileView
                {
                    Id = JsonHelpers.GetString(a, "id"),
                    DisplayName = JsonHelpers.GetString(a, "display_name"),
                    PillLabel = JsonHelpers.GetString(a, "pill_label"),
                    Role = JsonHelpers.GetString(a, "role"),
                    Status = JsonHelpers.GetString(a, "status", "idle"),
                    Custom = JsonHelpers.GetBool(a, "custom", false),
                    AdaptiveCoordinator = JsonHelpers.GetBool(a, "adaptive_coordinator", false)
                });
            }
            return list;
        }

        public static CoreCallResult CreateCustomAgent(string id, string displayName, string pillLabel, string role, string prompt)
        {
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "agents.create_custom");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "id", id ?? string.Empty);
            JsonHelpers.SetSafeString(payload, "display_name", displayName ?? string.Empty);
            JsonHelpers.SetSafeString(payload, "pill_label", pillLabel ?? string.Empty);
            JsonHelpers.SetSafeString(payload, "role", role ?? string.Empty);
            JsonHelpers.SetSafeString(payload, "system_prompt", prompt ?? string.Empty);
            JsonArray perms = new JsonArray();
            perms.Add(JsonValue.CreateStringValue("read_file"));
            payload.SetNamedValue("allowed_permissions", perms);
            req.SetNamedValue("payload", payload);
            return DispatchJson(req.Stringify());
        }

        public static CoreCallResult DeleteCustomAgent(string id)
        {
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "agents.delete_custom");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "id", id ?? string.Empty);
            req.SetNamedValue("payload", payload);
            return DispatchJson(req.Stringify());
        }

        public static CoreCallResult CreateTask(string title, string description, string assignedAgent, List<string> dependsOn, int priority = 2)
        {
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "tasks.create");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "title", title ?? string.Empty);
            JsonHelpers.SetSafeString(payload, "description", description ?? string.Empty);
            JsonHelpers.SetSafeString(payload, "assigned_agent", string.IsNullOrWhiteSpace(assignedAgent) ? "main" : assignedAgent);
            JsonHelpers.SetSafeNumber(payload, "priority", Math.Max(1, Math.Min(3, priority)));
            JsonArray deps = new JsonArray();
            if (dependsOn != null)
            {
                for (int i = 0; i < dependsOn.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(dependsOn[i]))
                    {
                        deps.Add(JsonValue.CreateStringValue(dependsOn[i].Trim()));
                    }
                }
            }
            payload.SetNamedValue("depends_on", deps);
            req.SetNamedValue("payload", payload);
            return DispatchJson(req.Stringify());
        }

        public static List<TaskViewModel> ListTasks(string agentFilter = null)
        {
            List<TaskViewModel> list = new List<TaskViewModel>();
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "tasks.list");
            JsonObject payload = new JsonObject();
            if (!string.IsNullOrWhiteSpace(agentFilter))
            {
                JsonHelpers.SetSafeString(payload, "agent_id", agentFilter);
            }
            req.SetNamedValue("payload", payload);

            CoreCallResult call = DispatchJson(req.Stringify());
            JsonObject root;
            JsonArray arr;
            if (!JsonObject.TryParse(call.RawJson, out root) || !JsonHelpers.TryGetArray(root, "tasks", out arr))
            {
                return list;
            }
            for (uint i = 0; i < arr.Count; i++)
            {
                if (arr[(int)i].ValueType != JsonValueType.Object) continue;
                JsonObject o = arr.GetObjectAt(i);
                TaskViewModel vm = new TaskViewModel
                {
                    Id = JsonHelpers.GetString(o, "id"),
                    Title = JsonHelpers.GetString(o, "title"),
                    AssignedAgent = JsonHelpers.GetString(o, "assigned_agent"),
                    Status = JsonHelpers.GetString(o, "status", "pending"),
                    Priority = JsonHelpers.GetInt32(o, "priority", 2),
                    Summary = JsonHelpers.GetString(o, "summary"),
                    IsBlocked = JsonHelpers.GetBool(o, "is_blocked"),
                    IsReady = JsonHelpers.GetBool(o, "is_ready")
                };
                JsonArray deps;
                if (JsonHelpers.TryGetArray(o, "depends_on", out deps))
                {
                    for (uint j = 0; j < deps.Count; j++)
                    {
                        if (deps[(int)j].ValueType == JsonValueType.String) vm.DependsOn.Add(deps.GetStringAt(j));
                    }
                }
                JsonArray blocked;
                if (JsonHelpers.TryGetArray(o, "blocked_by", out blocked))
                {
                    for (uint j = 0; j < blocked.Count; j++)
                    {
                        if (blocked[(int)j].ValueType == JsonValueType.String) vm.BlockedBy.Add(blocked.GetStringAt(j));
                    }
                }
                list.Add(vm);
            }
            return list;
        }

        public static CoreCallResult TransitionTask(string taskId, string nextStatus, string note = null, string summary = null)
        {
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "tasks.transition");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "id", taskId ?? string.Empty);
            JsonHelpers.SetSafeString(payload, "status", nextStatus ?? string.Empty);
            if (!string.IsNullOrEmpty(note)) JsonHelpers.SetSafeString(payload, "note", note);
            if (!string.IsNullOrEmpty(summary)) JsonHelpers.SetSafeString(payload, "summary", summary);
            req.SetNamedValue("payload", payload);
            return DispatchJson(req.Stringify());
        }

        public static CoreCallResult GetTaskGraph()
        {
            return DispatchJson("{\"command\":\"tasks.graph\",\"payload\":{}}");
        }

        public static CoreCallResult PostAgentMessage(string taskId, string fromAgent, string toAgent, string kind, string summary)
        {
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "agents.comms.post");
            JsonObject payload = new JsonObject();
            if (!string.IsNullOrWhiteSpace(taskId)) JsonHelpers.SetSafeString(payload, "task_id", taskId);
            JsonHelpers.SetSafeString(payload, "from_agent", string.IsNullOrWhiteSpace(fromAgent) ? "main" : fromAgent);
            JsonHelpers.SetSafeString(payload, "to_agent", string.IsNullOrWhiteSpace(toAgent) ? "broadcast" : toAgent);
            JsonHelpers.SetSafeString(payload, "kind", string.IsNullOrWhiteSpace(kind) ? "summary" : kind);
            JsonHelpers.SetSafeString(payload, "summary", summary ?? string.Empty);
            req.SetNamedValue("payload", payload);
            return DispatchJson(req.Stringify());
        }

        public static List<AgentMessageView> GetCommsSummary(string taskFilter = null, int limit = 25)
        {
            List<AgentMessageView> list = new List<AgentMessageView>();
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "agents.comms.summary");
            JsonObject payload = new JsonObject();
            if (!string.IsNullOrWhiteSpace(taskFilter)) JsonHelpers.SetSafeString(payload, "task_id", taskFilter);
            JsonHelpers.SetSafeNumber(payload, "limit", limit);
            req.SetNamedValue("payload", payload);

            CoreCallResult call = DispatchJson(req.Stringify());
            JsonObject root;
            JsonArray arr;
            if (!JsonObject.TryParse(call.RawJson, out root) || !JsonHelpers.TryGetArray(root, "messages", out arr))
            {
                return list;
            }
            for (uint i = 0; i < arr.Count; i++)
            {
                if (arr[(int)i].ValueType != JsonValueType.Object) continue;
                JsonObject m = arr.GetObjectAt(i);
                list.Add(new AgentMessageView
                {
                    Seq = JsonHelpers.GetInt64(m, "seq"),
                    TaskId = JsonHelpers.GetString(m, "task_id"),
                    FromAgent = JsonHelpers.GetString(m, "from_agent"),
                    ToAgent = JsonHelpers.GetString(m, "to_agent"),
                    Kind = JsonHelpers.GetString(m, "kind"),
                    Summary = JsonHelpers.GetString(m, "summary")
                });
            }
            return list;
        }

        public static List<PromptTemplateView> ListPrompts(string category = null)
        {
            List<PromptTemplateView> list = new List<PromptTemplateView>();
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "prompts.list");
            JsonObject payload = new JsonObject();
            if (!string.IsNullOrWhiteSpace(category)) JsonHelpers.SetSafeString(payload, "category", category);
            req.SetNamedValue("payload", payload);

            CoreCallResult call = DispatchJson(req.Stringify());
            JsonObject root;
            JsonArray arr;
            if (!JsonObject.TryParse(call.RawJson, out root) || !JsonHelpers.TryGetArray(root, "templates", out arr))
            {
                return list;
            }
            for (uint i = 0; i < arr.Count; i++)
            {
                if (arr[(int)i].ValueType != JsonValueType.Object) continue;
                JsonObject p = arr.GetObjectAt(i);
                list.Add(new PromptTemplateView
                {
                    Id = JsonHelpers.GetString(p, "id"),
                    Name = JsonHelpers.GetString(p, "name"),
                    Category = JsonHelpers.GetString(p, "category"),
                    TargetAgent = JsonHelpers.GetString(p, "target_agent"),
                    Template = JsonHelpers.GetString(p, "template"),
                    Builtin = JsonHelpers.GetBool(p, "builtin")
                });
            }
            return list;
        }

        public static CoreCallResult UpsertPrompt(string id, string name, string category, string targetAgent, string template)
        {
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "prompts.upsert");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "id", id ?? string.Empty);
            JsonHelpers.SetSafeString(payload, "name", name ?? string.Empty);
            JsonHelpers.SetSafeString(payload, "category", category ?? "custom");
            if (!string.IsNullOrWhiteSpace(targetAgent)) JsonHelpers.SetSafeString(payload, "target_agent", targetAgent);
            JsonHelpers.SetSafeString(payload, "template", template ?? string.Empty);
            req.SetNamedValue("payload", payload);
            return DispatchJson(req.Stringify());
        }

        public static CoreCallResult DeletePrompt(string id)
        {
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "prompts.delete");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "id", id ?? string.Empty);
            req.SetNamedValue("payload", payload);
            return DispatchJson(req.Stringify());
        }

        public static string RenderPrompt(string id, Dictionary<string, string> variables)
        {
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "prompts.render");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "id", id ?? string.Empty);
            JsonObject vars = new JsonObject();
            if (variables != null)
            {
                foreach (KeyValuePair<string, string> kv in variables)
                {
                    JsonHelpers.SetSafeString(vars, kv.Key, kv.Value);
                }
            }
            payload.SetNamedValue("variables", vars);
            req.SetNamedValue("payload", payload);
            CoreCallResult call = DispatchJson(req.Stringify());
            JsonObject root;
            if (JsonObject.TryParse(call.RawJson, out root) && JsonHelpers.GetBool(root, "ok"))
            {
                return JsonHelpers.GetString(root, "rendered");
            }
            return null;
        }

        public static PermissionCheckResult CheckPermission(string kind, string target)
        {
            PermissionCheckResult res = new PermissionCheckResult
            {
                Ok = false,
                Decision = string.Empty,
                Target = target ?? string.Empty
            };
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "permissions.check");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "kind", kind ?? string.Empty);
            JsonHelpers.SetSafeString(payload, "target", target ?? string.Empty);
            req.SetNamedValue("payload", payload);

            CoreCallResult call = DispatchJson(req.Stringify());
            res.Error = call.Error;
            JsonObject root;
            if (call.Ok && JsonObject.TryParse(call.RawJson, out root))
            {
                res.Ok = true;
                res.Decision = JsonHelpers.GetString(root, "decision", "require_approval");
                res.Target = JsonHelpers.GetString(root, "target", target ?? string.Empty);
            }
            return res;
        }

        public static CoreCallResult ApplyPermissionPosture(string posture)
        {
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "permissions.posture");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "posture", string.IsNullOrWhiteSpace(posture) ? "ask" : posture);
            req.SetNamedValue("payload", payload);
            return DispatchJson(req.Stringify());
        }

        public static CoreCallResult ResetPermission(string kind = null)
        {
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "permissions.reset");
            JsonObject payload = new JsonObject();
            if (!string.IsNullOrWhiteSpace(kind))
            {
                JsonHelpers.SetSafeString(payload, "kind", kind);
            }
            req.SetNamedValue("payload", payload);
            return DispatchJson(req.Stringify());
        }

        public static CoreCallResult DecidePermission(string kind, string choice)
        {
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "permissions.decide");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "kind", kind ?? string.Empty);
            JsonHelpers.SetSafeString(payload, "choice", choice ?? string.Empty);
            req.SetNamedValue("payload", payload);
            return DispatchJson(req.Stringify());
        }

        public static CoreCallResult GetPermissionAudit(int limit = 50)
        {
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "permissions.audit");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeNumber(payload, "limit", limit);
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
                    RawJson = JsonHelpers.BuildErrorJson("Invalid JSON manifest")
                };
            }
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "skills.validate");
            req.SetNamedValue("payload", parsed);
            return DispatchJson(req.Stringify());
        }

        public static CoreCallResult InspectGgufHeader(byte[] headerBytes, ulong fileSizeBytes, ulong targetCtx = 4096)
        {
            JsonObject req = new JsonObject();
            JsonHelpers.SetSafeString(req, "command", "gguf.inspect_header");
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "header_base64", headerBytes != null && headerBytes.Length > 0 ? Convert.ToBase64String(headerBytes) : string.Empty);
            JsonHelpers.SetSafeNumber(payload, "file_size_bytes", (double)fileSizeBytes);
            JsonHelpers.SetSafeNumber(payload, "target_ctx", (double)targetCtx);
            req.SetNamedValue("payload", payload);
            return DispatchJson(req.Stringify());
        }

        public static CoreCallResult DispatchJson(string jsonRequest)
        {
            CoreCallResult result = new CoreCallResult();
            try
            {
                string input = jsonRequest ?? "{}";
                if (input.IndexOf('\0') >= 0)
                {
                    result.Ok = false;
                    result.Error = "Embedded NUL character rejected";
                    result.RawJson = JsonHelpers.BuildErrorJson(result.Error);
                    return result;
                }
                byte[] utf8 = Encoding.UTF8.GetBytes(input + "\0");
                string response = ConsumeRustString(xenon_core_dispatch_json(utf8));
                result.RawJson = response;
                JsonObject obj;
                if (JsonObject.TryParse(response, out obj))
                {
                    result.Ok = JsonHelpers.GetBool(obj, "ok", false);
                    result.Error = JsonHelpers.GetString(obj, "error", null);
                }
            }
            catch (DllNotFoundException ex)
            {
                result.Ok = false;
                result.Error = ex.Message;
                result.Summary = "[fallback] xenon_core.dll introuvable.";
                result.RawJson = JsonHelpers.BuildErrorJson("xenon_core.dll not found");
            }
            catch (Exception ex)
            {
                result.Ok = false;
                result.Error = ex.Message;
                result.Summary = "[error] " + ex.Message;
                result.RawJson = JsonHelpers.BuildErrorJson(ex.Message);
            }
            return result;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using XenonStudio.Xbox.Interop;
using XenonStudio.Xbox.Models;
using XenonStudio.Xbox.Services.AI;

namespace XenonStudio.Xbox.Services
{
    public sealed class AgentRunResult
    {
        public bool Ok { get; set; }
        public bool Cancelled { get; set; }
        public string TaskId { get; set; }
        public string AgentId { get; set; }
        public int StepsExecuted { get; set; }
        public int ToolsCalled { get; set; }
        public long TotalTokens { get; set; }
        public string FinalSummary { get; set; }
        public string ErrorMessage { get; set; }
    }

    /// <summary>
    /// Genuine multi-step autonomous agent runner driving Rust <c>OrchestrationEngine</c>
    /// DAG tasks through RA's unified <see cref="AiRouterService"/> (Cloud Gemini or Local RA-X)
    /// with sandboxed workspace tools strictly enforced by <see cref="PermissionGuardService"/>.
    /// </summary>
    public static class AgentExecutionService
    {
        private const int MaxToolIterations = 6;
        private const int MaxReadFileChars = 16000;
        private const string ToolStartTag = "[[RA_TOOL]]";
        private const string ToolEndTag = "[[/RA_TOOL]]";

        public static async Task<AgentRunResult> ExecuteTaskAsync(
            TaskViewModel task,
            AgentProfileView agentProfile,
            AppSettings settings,
            bool isEnglish,
            Func<string, string, string, string, Task<bool>> ensurePermissionAsync,
            Func<Task> onStateChangedAsync,
            Action<string> onProgress,
            CancellationToken ct)
        {
            AgentRunResult run = new AgentRunResult
            {
                Ok = false,
                TaskId = task != null ? task.Id : string.Empty,
                AgentId = task != null ? task.AssignedAgent : "main"
            };

            if (task == null || settings == null)
            {
                run.ErrorMessage = isEnglish ? "No task selected." : "Aucune tâche sélectionnée.";
                return run;
            }

            if (task.IsBlocked)
            {
                run.ErrorMessage = (isEnglish ? "Task is blocked by: " : "Tâche bloquée par : ") + string.Join(", ", task.BlockedBy);
                return run;
            }

            string providerId = string.IsNullOrWhiteSpace(settings.ActiveAiProvider)
                ? AiProviderIds.CloudGemini
                : settings.ActiveAiProvider;
            IAiProvider provider = AiRouterService.ResolveProvider(providerId);
            string model = provider.IsLocal
                ? (settings.SelectedLocalModel ?? string.Empty)
                : (settings.SelectedGeminiModel ?? string.Empty);

            if (!provider.IsLocal && string.IsNullOrWhiteSpace(model))
            {
                run.ErrorMessage = isEnglish
                    ? "No Gemini model selected. Discover/select a model in AI Providers first."
                    : "Aucun modèle Gemini sélectionné. Configurez d'abord Fournisseurs IA.";
                return run;
            }

            string wsId = settings.ActiveWorkspaceId ?? "default";
            string projName = settings.ActiveProjectName ?? "RA-Starter";
            string agentId = string.IsNullOrWhiteSpace(task.AssignedAgent) ? "main" : task.AssignedAgent;
            string agentName = agentProfile != null && !string.IsNullOrWhiteSpace(agentProfile.DisplayName)
                ? agentProfile.DisplayName
                : agentId;
            string agentRole = agentProfile != null ? (agentProfile.Role ?? string.Empty) : string.Empty;

            if (string.Equals(task.Status, "pending", StringComparison.OrdinalIgnoreCase))
            {
                CoreCallResult startRes = XenonCoreBridge.TransitionTask(task.Id, "running", "AgentExecutionService started");
                if (!startRes.Ok)
                {
                    run.ErrorMessage = startRes.Error ?? "Failed to start task";
                    return run;
                }
            }

            XenonCoreBridge.PostAgentMessage(
                task.Id,
                "main",
                agentId,
                "handoff",
                "Execution started on " + wsId + "/" + projName + " (" + provider.DisplayName + ")");
            if (onStateChangedAsync != null) await onStateChangedAsync();

            string systemPrompt = BuildAgentSystemPrompt(agentName, agentRole, wsId, projName, settings.GeminiSystemInstruction);
            List<AiMessageTurn> history = new List<AiMessageTurn>();
            string nextPrompt = BuildInitialTaskPrompt(task, wsId, projName);

            try
            {
                for (int step = 1; step <= MaxToolIterations; step++)
                {
                    ct.ThrowIfCancellationRequested();
                    run.StepsExecuted = step;
                    if (onProgress != null)
                    {
                        onProgress(string.Format(
                            isEnglish ? "Agent {0} · step {1}/{2}…" : "Agent {0} · étape {1}/{2}…",
                            agentName, step, MaxToolIterations));
                    }

                    AiGenerationRequest req = new AiGenerationRequest
                    {
                        ProviderId = providerId,
                        Model = model,
                        Prompt = nextPrompt,
                        SystemInstruction = systemPrompt,
                        AgentId = agentId,
                        Temperature = Math.Min(0.4, settings.GeminiTemperature),
                        MaxOutputTokens = settings.GeminiMaxOutputTokens,
                        StreamingEnabled = false,
                        UserApprovedContextDisclosure = true,
                        HistoryTurns = new List<AiMessageTurn>(history)
                    };

                    AiGenerationResult gen = await AiRouterService.ExecuteAsync(req, null, ct);
                    run.TotalTokens += gen.TotalTokenCount;

                    if (gen.Cancelled)
                    {
                        run.Cancelled = true;
                        run.ErrorMessage = isEnglish ? "Execution cancelled." : "Exécution annulée.";
                        XenonCoreBridge.TransitionTask(task.Id, "cancelled", run.ErrorMessage);
                        XenonCoreBridge.PostAgentMessage(task.Id, agentId, "main", "blocker", run.ErrorMessage);
                        if (onStateChangedAsync != null) await onStateChangedAsync();
                        return run;
                    }

                    if (!gen.Ok)
                    {
                        run.ErrorMessage = string.IsNullOrWhiteSpace(gen.ErrorMessage) ? "AI provider error" : gen.ErrorMessage;
                        XenonCoreBridge.TransitionTask(task.Id, "failed", run.ErrorMessage);
                        XenonCoreBridge.PostAgentMessage(task.Id, agentId, "main", "blocker", run.ErrorMessage);
                        if (onStateChangedAsync != null) await onStateChangedAsync();
                        return run;
                    }

                    string reply = (gen.ResponseText ?? string.Empty).Trim();
                    history.Add(new AiMessageTurn { Role = "user", Text = nextPrompt });
                    history.Add(new AiMessageTurn { Role = "model", Text = reply });

                    JsonObject toolCall;
                    if (!TryExtractToolCall(reply, out toolCall))
                    {
                        string compactSummary = reply.Length > 360 ? reply.Substring(0, 357) + "…" : reply;
                        run.Ok = true;
                        run.FinalSummary = reply;
                        XenonCoreBridge.TransitionTask(
                            task.Id,
                            "completed",
                            string.Format("Completed in {0} step(s), {1} tool(s), {2} tok", run.StepsExecuted, run.ToolsCalled, run.TotalTokens),
                            compactSummary);
                        XenonCoreBridge.PostAgentMessage(task.Id, agentId, "main", "summary", compactSummary);
                        await ActivityService.RecordAsync(
                            "agent",
                            "ok",
                            agentName + " · " + task.Id,
                            string.Format("{0} step(s), {1} tool(s), {2} tok", run.StepsExecuted, run.ToolsCalled, run.TotalTokens),
                            "agents");
                        if (onStateChangedAsync != null) await onStateChangedAsync();
                        return run;
                    }

                    run.ToolsCalled++;
                    string toolName = JsonHelpers.GetString(toolCall, "tool", string.Empty).Trim().ToLowerInvariant();
                    if (onProgress != null)
                    {
                        onProgress(string.Format(
                            isEnglish ? "Agent {0} · tool '{1}'…" : "Agent {0} · outil « {1} »…",
                            agentName, toolName));
                    }

                    string toolOutput = await ExecuteSandboxedToolAsync(
                        task,
                        agentId,
                        toolName,
                        toolCall,
                        wsId,
                        projName,
                        ensurePermissionAsync,
                        onStateChangedAsync);

                    string logPreview = toolOutput.Length > 180 ? toolOutput.Substring(0, 177) + "…" : toolOutput;
                    XenonCoreBridge.PostAgentMessage(
                        task.Id,
                        agentId,
                        "broadcast",
                        "finding",
                        "tool:" + toolName + " -> " + logPreview.Replace("\r", " ").Replace("\n", " "));
                    if (onStateChangedAsync != null) await onStateChangedAsync();

                    nextPrompt = "Tool result for '" + toolName + "':\n" + toolOutput +
                        "\n\nContinue solving the task. Emit another " + ToolStartTag + "{...}" + ToolEndTag +
                        " block if another tool call is needed, or provide your final concise answer with no tool block.";
                }

                run.Ok = true;
                run.FinalSummary = isEnglish
                    ? "Reached max tool iteration budget (" + MaxToolIterations + "). Inspect comms log for findings."
                    : "Budget maximal d'itérations outils atteint (" + MaxToolIterations + "). Consultez le journal inter-agents.";
                XenonCoreBridge.TransitionTask(task.Id, "completed", "Max iterations reached", run.FinalSummary);
                XenonCoreBridge.PostAgentMessage(task.Id, agentId, "main", "summary", run.FinalSummary);
                if (onStateChangedAsync != null) await onStateChangedAsync();
                return run;
            }
            catch (OperationCanceledException)
            {
                run.Cancelled = true;
                run.ErrorMessage = isEnglish ? "Execution cancelled." : "Exécution annulée.";
                XenonCoreBridge.TransitionTask(task.Id, "cancelled", run.ErrorMessage);
                if (onStateChangedAsync != null) await onStateChangedAsync();
                return run;
            }
            catch (Exception ex)
            {
                run.ErrorMessage = ex.GetType().Name + ": " + ex.Message;
                XenonCoreBridge.TransitionTask(task.Id, "failed", run.ErrorMessage);
                XenonCoreBridge.PostAgentMessage(task.Id, agentId, "main", "blocker", run.ErrorMessage);
                if (onStateChangedAsync != null) await onStateChangedAsync();
                return run;
            }
        }

        private static string BuildAgentSystemPrompt(string agentName, string agentRole, string wsId, string projName, string userSysInstruction)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("You are RA autonomous agent '" + agentName + "' operating inside Xbox Series S UWP workspace '" + wsId + "/" + projName + "'.");
            if (!string.IsNullOrWhiteSpace(agentRole))
            {
                sb.AppendLine("Role: " + agentRole);
            }
            sb.AppendLine("You may invoke ONE sandboxed tool per turn by emitting exact tags:");
            sb.AppendLine(ToolStartTag + "{\"tool\":\"<name>\", ...}" + ToolEndTag);
            sb.AppendLine("Available tools:");
            sb.AppendLine("- list_files: {\"tool\":\"list_files\"}");
            sb.AppendLine("- read_file: {\"tool\":\"read_file\",\"path\":\"relative/path\"}");
            sb.AppendLine("- search_project: {\"tool\":\"search_project\",\"query\":\"text\"}");
            sb.AppendLine("- extract_symbols: {\"tool\":\"extract_symbols\",\"path\":\"relative/path\"}");
            sb.AppendLine("- write_file: {\"tool\":\"write_file\",\"path\":\"relative/path\",\"content\":\"full file text\"} (permission-gated)");
            sb.AppendLine("- delete_file: {\"tool\":\"delete_file\",\"path\":\"relative/path\"} (permission-gated)");
            sb.AppendLine("- terminal_exec: {\"tool\":\"terminal_exec\",\"line\":\"internal command\"}");
            sb.AppendLine("- run_diagnostics: {\"tool\":\"run_diagnostics\"}");
            sb.AppendLine("Never fabricate file contents or test results. When finished, reply concisely without any tool tag.");
            if (!string.IsNullOrWhiteSpace(userSysInstruction))
            {
                sb.AppendLine("Additional workspace instructions: " + userSysInstruction.Trim());
            }
            return sb.ToString();
        }

        private static string BuildInitialTaskPrompt(TaskViewModel task, string wsId, string projName)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Execute DAG task '" + task.Id + "' in workspace " + wsId + "/" + projName + ":");
            sb.AppendLine("Title: " + task.Title);
            if (!string.IsNullOrWhiteSpace(task.Summary))
            {
                sb.AppendLine("Prior notes: " + task.Summary);
            }
            sb.AppendLine("Inspect the workspace with tools first when needed, then deliver a verified result.");
            return sb.ToString();
        }

        private static bool TryExtractToolCall(string reply, out JsonObject toolCall)
        {
            toolCall = null;
            if (string.IsNullOrEmpty(reply)) return false;
            int start = reply.IndexOf(ToolStartTag, StringComparison.Ordinal);
            if (start < 0) return false;
            int jsonStart = start + ToolStartTag.Length;
            int end = reply.IndexOf(ToolEndTag, jsonStart, StringComparison.Ordinal);
            if (end <= jsonStart) return false;
            string jsonRaw = reply.Substring(jsonStart, end - jsonStart).Trim();
            return JsonObject.TryParse(jsonRaw, out toolCall) && !string.IsNullOrEmpty(JsonHelpers.GetString(toolCall, "tool"));
        }

        private static async Task<string> ExecuteSandboxedToolAsync(
            TaskViewModel task,
            string agentId,
            string toolName,
            JsonObject args,
            string wsId,
            string projName,
            Func<string, string, string, string, Task<bool>> ensurePermissionAsync,
            Func<Task> onStateChangedAsync)
        {
            switch (toolName)
            {
                case "list_files":
                {
                    List<WorkspaceFileEntry> files = await WorkspaceService.ListProjectFilesAsync(wsId, projName);
                    if (files.Count == 0) return "(workspace project is empty)";
                    return string.Join("\n", files.Take(80).Select(f => (f.IsDirectory ? "[DIR] " : "[FILE] ") + f.RelativePath + " (" + f.SizeBytes + " B)"));
                }

                case "read_file":
                {
                    string path = JsonHelpers.GetString(args, "path");
                    if (string.IsNullOrWhiteSpace(path)) return "ERROR: missing 'path'.";
                    string content = await WorkspaceService.ReadFileAsync(wsId, projName, path);
                    if (content == null) return "ERROR: file not found: " + path;
                    if (content.Length > MaxReadFileChars)
                    {
                        return content.Substring(0, MaxReadFileChars) + "\n...[truncated at " + MaxReadFileChars + " chars]";
                    }
                    return content;
                }

                case "search_project":
                {
                    string query = JsonHelpers.GetString(args, "query");
                    if (string.IsNullOrWhiteSpace(query)) return "ERROR: missing 'query'.";
                    List<string> hits = await WorkspaceService.SearchProjectAsync(wsId, projName, query);
                    return hits.Count == 0 ? "(no matches)" : string.Join("\n", hits.Take(40));
                }

                case "extract_symbols":
                {
                    string path = JsonHelpers.GetString(args, "path");
                    if (string.IsNullOrWhiteSpace(path)) return "ERROR: missing 'path'.";
                    string content = await WorkspaceService.ReadFileAsync(wsId, projName, path);
                    if (content == null) return "ERROR: file not found: " + path;
                    string lang = XenonCoreBridge.DetectLanguage(path);
                    List<SymbolInfoView> syms = XenonCoreBridge.ExtractSymbols(lang, content);
                    if (syms.Count == 0) return "(no symbols extracted for language '" + lang + "')";
                    return string.Join("\n", syms.Take(60).Select(s => s.DisplayLabel));
                }

                case "write_file":
                {
                    string path = JsonHelpers.GetString(args, "path");
                    string content = JsonHelpers.GetString(args, "content");
                    if (string.IsNullOrWhiteSpace(path)) return "ERROR: missing 'path'.";
                    string existing = await WorkspaceService.ReadFileAsync(wsId, projName, path);
                    string permKind = existing == null ? "create_file" : "modify_file";

                    bool okPerm = await RequestAgentPermissionAsync(
                        task, agentId, permKind, path,
                        "L'agent « " + agentId + " » souhaite écrire le fichier : " + path,
                        "Agent '" + agentId + "' requests writing file: " + path,
                        ensurePermissionAsync, onStateChangedAsync);
                    if (!okPerm) return "PERMISSION_DENIED: user or policy blocked " + permKind + " on " + path;

                    bool written = await WorkspaceService.WriteFileAsync(wsId, projName, path, content, existing != null);
                    return written ? "OK: wrote " + path + " (" + Encoding.UTF8.GetByteCount(content) + " bytes, SHA-256 checkpoint recorded)" : "ERROR: write failed for " + path;
                }

                case "delete_file":
                {
                    string path = JsonHelpers.GetString(args, "path");
                    if (string.IsNullOrWhiteSpace(path)) return "ERROR: missing 'path'.";
                    bool okPerm = await RequestAgentPermissionAsync(
                        task, agentId, "delete_file", path,
                        "L'agent « " + agentId + " » souhaite supprimer : " + path,
                        "Agent '" + agentId + "' requests deleting: " + path,
                        ensurePermissionAsync, onStateChangedAsync);
                    if (!okPerm) return "PERMISSION_DENIED: user or policy blocked delete_file on " + path;

                    bool deleted = await WorkspaceService.DeleteEntryAsync(wsId, projName, path);
                    return deleted ? "OK: deleted " + path + " (checkpoint created)" : "ERROR: could not delete " + path;
                }

                case "terminal_exec":
                {
                    string line = JsonHelpers.GetString(args, "line");
                    if (string.IsNullOrWhiteSpace(line)) return "ERROR: missing 'line'.";
                    List<TaskViewModel> tasks = XenonCoreBridge.ListTasks();
                    string stateJson = await WorkspaceService.BuildTerminalStateJsonAsync(wsId, projName, "/workspaces/" + wsId + "/" + projName, tasks);
                    TerminalExecResult res = XenonCoreBridge.ExecuteTerminalWithState(line, stateJson);
                    if ((res.Action == "mkdir" || res.Action == "touch") && !string.IsNullOrEmpty(res.TargetPath))
                    {
                        bool okPerm = await RequestAgentPermissionAsync(
                            task, agentId, "create_file", res.TargetPath,
                            "L'agent « " + agentId + " » demande '" + line + "'",
                            "Agent '" + agentId + "' requests '" + line + "'",
                            ensurePermissionAsync, onStateChangedAsync);
                        if (!okPerm) return "PERMISSION_DENIED: blocked " + line;
                        if (res.Action == "mkdir") await WorkspaceService.CreateFolderAsync(wsId, projName, res.TargetPath);
                        else await WorkspaceService.WriteFileAsync(wsId, projName, res.TargetPath, string.Empty, false);
                    }
                    return string.IsNullOrEmpty(res.Output) ? "OK" : res.Output;
                }

                case "run_diagnostics":
                {
                    CoreCallResult rust = XenonCoreBridge.RunHealthCheck();
                    RaxProbeReport probe = RaxEngineBridge.RunHardwareProbe();
                    return "xenon_core: " + (rust.Ok ? "OK " + rust.Summary : "ERR " + rust.Error) +
                        "\nrax_probe: " + (probe.Ok ? probe.AdapterName + " SM " + probe.ShaderModel + " Q4=" + probe.Q4GemvGbs + " GB/s" : "unavailable (" + probe.Error + ")");
                }

                default:
                    return "ERROR: unknown tool '" + toolName + "'.";
            }
        }

        private static async Task<bool> RequestAgentPermissionAsync(
            TaskViewModel task,
            string agentId,
            string permKind,
            string target,
            string descFr,
            string descEn,
            Func<string, string, string, string, Task<bool>> ensurePermissionAsync,
            Func<Task> onStateChangedAsync)
        {
            if (ensurePermissionAsync == null)
            {
                return false;
            }
            XenonCoreBridge.TransitionTask(task.Id, "waiting_approval", permKind + " -> " + target);
            XenonCoreBridge.PostAgentMessage(task.Id, agentId, "main", "approval_request", permKind + " on " + target);
            if (onStateChangedAsync != null) await onStateChangedAsync();

            bool allowed = await ensurePermissionAsync(permKind, target, descFr, descEn);

            XenonCoreBridge.TransitionTask(task.Id, "running", allowed ? "approved" : "denied");
            XenonCoreBridge.PostAgentMessage(task.Id, "main", agentId, "decision", (allowed ? "APPROVED " : "DENIED ") + permKind + " on " + target);
            if (onStateChangedAsync != null) await onStateChangedAsync();
            return allowed;
        }
    }
}

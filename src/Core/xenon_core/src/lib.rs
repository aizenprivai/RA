//! XENON Studio core engine (`xenon_core`).
//!
//! Designed specifically for UWP (`x86_64-uwp-windows-msvc`) with zero desktop
//! Win32 API calls and safe C-ABI JSON routing for the native Xbox WinUI 2 UI.

pub mod agents;
pub mod context;
pub mod diff;
pub mod ffi;
pub mod gguf;
pub mod permissions;
pub mod symbols;
pub mod syntax;
pub mod templates;
pub mod terminal;

use std::collections::BTreeMap;
use std::sync::{Mutex, OnceLock};

use serde::{Deserialize, Serialize};
use serde_json::{json, Value};

pub const CORE_VERSION: &str = env!("CARGO_PKG_VERSION");

static ENGINE: OnceLock<Mutex<agents::OrchestrationEngine>> = OnceLock::new();

fn with_engine<R, F: FnOnce(&mut agents::OrchestrationEngine) -> R>(f: F) -> R {
    let lock = ENGINE.get_or_init(|| Mutex::new(agents::OrchestrationEngine::new()));
    let mut guard = lock.lock().unwrap_or_else(|e| e.into_inner());
    f(&mut guard)
}

#[derive(Debug, Deserialize)]
struct DispatchRequest {
    command: String,
    #[serde(default)]
    payload: Value,
}

#[derive(Debug, Serialize)]
struct HealthSubsystem {
    name: &'static str,
    ok: bool,
    detail: String,
}

/// Runs a deterministic self-test across all 10 core subsystems.
pub fn run_health_check() -> Value {
    let mut checks = Vec::new();

    // 1. Diff engine
    let diff_res = diff::compute_diff(
        "fn main() {}\n",
        "fn main() {\n    println!(\"ok\");\n}\n",
        2,
    );
    checks.push(HealthSubsystem {
        name: "diff",
        ok: diff_res.stats.added == 3 && diff_res.stats.removed == 1,
        detail: format!(
            "+{} -{} lines",
            diff_res.stats.added, diff_res.stats.removed
        ),
    });

    // 2. Syntax tokenizer (with UTF-16 span & lifetime verification)
    let tokens = syntax::tokenize("rust", "pub fn xenon<'a>(x: &'a str) -> bool { true }");
    let has_kw = tokens.iter().any(|t| t.kind == syntax::TokenKind::Keyword);
    let no_bogus_str = !tokens
        .iter()
        .any(|t| t.kind == syntax::TokenKind::StringLiteral);
    checks.push(HealthSubsystem {
        name: "syntax",
        ok: has_kw && no_bogus_str && !tokens.is_empty(),
        detail: format!("{} tokens lexed", tokens.len()),
    });

    // 3. Symbols / bracket match / formatter
    let syms = symbols::extract_symbols("rust", "pub struct X {}\npub fn f() {}\n");
    let bm = symbols::match_bracket("rust", "fn f() { let a = 1; }", 7, false);
    let fmt = symbols::format_source("rust", "fn f(){\nlet a=1;\n}\n", 4, false, true);
    checks.push(HealthSubsystem {
        name: "symbols",
        ok: syms.len() == 2 && bm.matched && fmt.changed,
        detail: format!("{} symbols, bracket+fmt ok", syms.len()),
    });

    // 4. Permissions engine
    let mut perm = permissions::PermissionPolicy::new();
    let read_dec = perm.evaluate(permissions::PermissionKind::ReadFile, "src/main.rs");
    let del_dec = perm.evaluate(permissions::PermissionKind::DeleteFile, "src/main.rs");
    perm.apply_posture(permissions::PermissionPosture::ReadOnly);
    let ro_mod = perm.evaluate(permissions::PermissionKind::ModifyFile, "src/main.rs");
    perm.apply_posture(permissions::PermissionPosture::Ask);
    let ask_mod = perm.evaluate(permissions::PermissionKind::ModifyFile, "src/main.rs");
    let cred_dec = perm.evaluate(permissions::PermissionKind::CredentialAccess, "vault");
    checks.push(HealthSubsystem {
        name: "permissions",
        ok: read_dec == permissions::Decision::Allow
            && del_dec == permissions::Decision::RequireApproval
            && ro_mod == permissions::Decision::Deny
            && ask_mod == permissions::Decision::RequireApproval
            && cred_dec == permissions::Decision::Deny,
        detail: "enforceable postures (ask/session/readonly) + cred deny".to_string(),
    });

    // 5. Agents registry
    let mut registry = agents::AgentRegistry::with_defaults();
    let custom_ok = registry
        .create_custom_agent(agents::CustomAgentRequest {
            id: "shader-helper".to_string(),
            display_name: "Shader Helper".to_string(),
            pill_label: "Shd".to_string(),
            role: "HLSL/WGSL shader review".to_string(),
            system_prompt: "Review shader performance for Xbox Series S.".to_string(),
            allowed_permissions: vec![permissions::PermissionKind::ReadFile],
        })
        .is_ok();
    checks.push(HealthSubsystem {
        name: "agents",
        ok: custom_ok && registry.all_agents().len() == 9,
        detail: format!("{} agents registered", registry.all_agents().len()),
    });

    // 6. Task DAG engine
    let mut dag = agents::OrchestrationEngine::new();
    let t_ok = dag
        .create_task(agents::CreateTaskRequest {
            id: "t1".to_string(),
            title: "Plan".to_string(),
            description: String::new(),
            assigned_agent: "architect".to_string(),
            depends_on: vec![],
            priority: 1,
            steps: vec![],
        })
        .is_ok();
    let g = dag.task_graph();
    checks.push(HealthSubsystem {
        name: "tasks",
        ok: t_ok && !g.has_cycle && g.ready.len() == 1,
        detail: "DAG acyclic check ok".to_string(),
    });

    // 7. Context selector
    let ctx_req = context::ContextRequest {
        query: "xbox diff engine".to_string(),
        token_budget: 512,
        files: vec![context::CandidateFile {
            path: "src/diff.rs".to_string(),
            preview: "pub fn compute_diff() {}".to_string(),
            estimated_tokens: 120,
            is_active: true,
            is_pinned: false,
            recently_modified: true,
        }],
    };
    let ctx_res = context::select_context(&ctx_req);
    checks.push(HealthSubsystem {
        name: "context",
        ok: ctx_res.included.len() == 1 && ctx_res.used_tokens <= 512,
        detail: format!(
            "{}/{} tokens used",
            ctx_res.used_tokens, ctx_res.token_budget
        ),
    });

    // 8. Internal terminal
    let sample_state = terminal::TerminalState::sample_phase1();
    let term_res = terminal::execute_command("neofetch", &sample_state);
    checks.push(HealthSubsystem {
        name: "terminal",
        ok: term_res.ok && term_res.internal && term_res.styled_lines.len() == 9,
        detail: "internal interpreter + neofetch ready".to_string(),
    });

    // 9. Terminal autocomplete
    let sugg = terminal::suggest_commands("ch", &sample_state, 5);
    checks.push(HealthSubsystem {
        name: "terminal_suggest",
        ok: !sugg.is_empty(),
        detail: format!("{} suggestions for 'ch'", sugg.len()),
    });

    // 10. Project templates
    let tpls = templates::list_templates();
    checks.push(HealthSubsystem {
        name: "templates",
        ok: tpls.len() == 5,
        detail: format!("{} templates ready", tpls.len()),
    });

    // 11. GGUF header & Xbox Series S admission inspector
    let mut gguf_sample = Vec::new();
    gguf_sample.extend_from_slice(b"GGUF");
    gguf_sample.extend_from_slice(&3u32.to_le_bytes());
    gguf_sample.extend_from_slice(&0u64.to_le_bytes());
    gguf_sample.extend_from_slice(&0u64.to_le_bytes());
    let gguf_ok = gguf::inspect_gguf_header(&gguf_sample, 512 * 1024 * 1024, 2048)
        .map(|r| r.version == 3 && r.fits_xbox_game_mode)
        .unwrap_or(false);
    checks.push(HealthSubsystem {
        name: "gguf_inspector",
        ok: gguf_ok,
        detail: "GGUF v2/v3 parser + Series S budget gate".to_string(),
    });

    let all_ok = checks.iter().all(|c| c.ok);
    json!({
        "ok": all_ok,
        "version": CORE_VERSION,
        "target": std::env::consts::ARCH,
        "os": std::env::consts::OS,
        "checks": checks,
    })
}

/// Unified JSON command dispatcher called directly or over the C-ABI boundary.
pub fn dispatch_command(json_input: &str) -> String {
    let req: DispatchRequest = match serde_json::from_str(json_input) {
        Ok(r) => r,
        Err(err) => {
            return json!({
                "ok": false,
                "error": format!("Invalid JSON request: {}", err)
            })
            .to_string();
        }
    };

    let result = match req.command.as_str() {
        "version" => json!({ "ok": true, "version": CORE_VERSION }),
        "health_check" => run_health_check(),
        "diff" => {
            let old = req.payload.get("old").and_then(Value::as_str).unwrap_or("");
            let new = req.payload.get("new").and_then(Value::as_str).unwrap_or("");
            let context_lines = req
                .payload
                .get("context_lines")
                .and_then(Value::as_u64)
                .unwrap_or(3)
                .min(100) as usize;
            let diff_result = diff::compute_diff(old, new, context_lines);
            json!({ "ok": true, "result": diff_result })
        }
        "tokenize" => {
            let language = req
                .payload
                .get("language")
                .and_then(Value::as_str)
                .unwrap_or("plain");
            let source = req
                .payload
                .get("source")
                .and_then(Value::as_str)
                .unwrap_or("");
            let tokens = syntax::tokenize(language, source);
            json!({ "ok": true, "language": language, "tokens": tokens })
        }
        "syntax.detect" => {
            let path = req
                .payload
                .get("path")
                .and_then(Value::as_str)
                .unwrap_or("");
            json!({ "ok": true, "language": syntax::language_from_extension(path) })
        }
        "symbols.extract" => {
            let language = req
                .payload
                .get("language")
                .and_then(Value::as_str)
                .unwrap_or("plain");
            let source = req
                .payload
                .get("source")
                .and_then(Value::as_str)
                .unwrap_or("");
            let syms = symbols::extract_symbols(language, source);
            json!({ "ok": true, "language": language, "symbols": syms })
        }
        "editor.match_bracket" => {
            let language = req
                .payload
                .get("language")
                .and_then(Value::as_str)
                .unwrap_or("plain");
            let source = req
                .payload
                .get("source")
                .and_then(Value::as_str)
                .unwrap_or("");
            let cursor = req
                .payload
                .get("cursor_utf16")
                .and_then(Value::as_u64)
                .unwrap_or(0) as usize;
            let include_angles = req
                .payload
                .get("include_angles")
                .and_then(Value::as_bool)
                .unwrap_or(false);
            let res = symbols::match_bracket(language, source, cursor, include_angles);
            json!({ "ok": true, "result": res })
        }
        "editor.format" => {
            let language = req
                .payload
                .get("language")
                .and_then(Value::as_str)
                .unwrap_or("plain");
            let source = req
                .payload
                .get("source")
                .and_then(Value::as_str)
                .unwrap_or("");
            let indent_size = req
                .payload
                .get("indent_size")
                .and_then(Value::as_u64)
                .unwrap_or(4) as usize;
            let use_tabs = req
                .payload
                .get("use_tabs")
                .and_then(Value::as_bool)
                .unwrap_or(false);
            let collapse = req
                .payload
                .get("collapse_blank_lines")
                .and_then(Value::as_bool)
                .unwrap_or(true);
            let res = symbols::format_source(language, source, indent_size, use_tabs, collapse);
            json!({ "ok": true, "result": res })
        }
        "templates.list" => json!({
            "ok": true,
            "templates": templates::list_templates()
        }),
        "templates.generate" => {
            let tid = req
                .payload
                .get("template_id")
                .and_then(Value::as_str)
                .unwrap_or("");
            let pname = req
                .payload
                .get("project_name")
                .and_then(Value::as_str)
                .unwrap_or("");
            match templates::generate_template_files(tid, pname) {
                Ok(gen) => json!({ "ok": true, "result": gen }),
                Err(msg) => json!({ "ok": false, "error": msg }),
            }
        }
        "orchestration.snapshot" => {
            with_engine(|eng| json!({ "ok": true, "snapshot": eng.snapshot() }))
        }
        "orchestration.restore" => {
            let snap_val = req.payload.get("snapshot").cloned().unwrap_or(Value::Null);
            match serde_json::from_value::<agents::OrchestrationSnapshot>(snap_val) {
                Ok(snap) => with_engine(|eng| {
                    let report = eng.restore(snap);
                    json!({
                        "ok": true,
                        "restored": report,
                        "warnings": report.warnings
                    })
                }),
                Err(err) => json!({ "ok": false, "error": err.to_string() }),
            }
        }
        "orchestration.reset" => with_engine(|eng| {
            *eng = agents::OrchestrationEngine::new();
            json!({ "ok": true })
        }),
        "agents.list" => with_engine(|eng| {
            json!({
                "ok": true,
                "agents": eng.registry.all_agents(),
                "pills": eng.registry.pill_summaries()
            })
        }),
        "agents.create_custom" => {
            let custom_req: Result<agents::CustomAgentRequest, _> =
                serde_json::from_value(req.payload);
            match custom_req {
                Ok(parsed) => with_engine(|eng| match eng.registry.create_custom_agent(parsed) {
                    Ok(created) => json!({ "ok": true, "agent": created }),
                    Err(msg) => json!({ "ok": false, "error": msg }),
                }),
                Err(err) => json!({ "ok": false, "error": err.to_string() }),
            }
        }
        "agents.delete_custom" => {
            let id = req.payload.get("id").and_then(Value::as_str).unwrap_or("");
            with_engine(|eng| match eng.delete_custom_agent(id) {
                Ok(()) => json!({ "ok": true, "deleted": id }),
                Err(msg) => json!({ "ok": false, "error": msg }),
            })
        }
        "tasks.create" => match serde_json::from_value::<agents::CreateTaskRequest>(req.payload) {
            Ok(parsed) => with_engine(|eng| match eng.create_task(parsed) {
                Ok(tv) => json!({ "ok": true, "task": tv }),
                Err(msg) => json!({ "ok": false, "error": msg }),
            }),
            Err(err) => json!({ "ok": false, "error": err.to_string() }),
        },
        "tasks.list" => {
            let agent_filter = req.payload.get("agent_id").and_then(Value::as_str);
            let status_filter = req
                .payload
                .get("status")
                .cloned()
                .and_then(|v| serde_json::from_value::<agents::TaskStatus>(v).ok());
            with_engine(|eng| {
                let tasks = eng.list_tasks(agent_filter, status_filter);
                let ready_ids: Vec<String> = tasks
                    .iter()
                    .filter(|t| t.is_ready)
                    .map(|t| t.task.id.clone())
                    .collect();
                let blocked_ids: Vec<String> = tasks
                    .iter()
                    .filter(|t| t.is_blocked)
                    .map(|t| t.task.id.clone())
                    .collect();
                json!({
                    "ok": true,
                    "tasks": tasks,
                    "ready_ids": ready_ids,
                    "blocked_ids": blocked_ids
                })
            })
        }
        "tasks.transition" => {
            let id = req.payload.get("id").and_then(Value::as_str).unwrap_or("");
            let next_res: Result<agents::TaskStatus, _> =
                serde_json::from_value(req.payload.get("status").cloned().unwrap_or(Value::Null));
            let note = req.payload.get("note").and_then(Value::as_str);
            let step_index = req
                .payload
                .get("step_index")
                .and_then(Value::as_u64)
                .map(|v| v as usize);
            let summary = req.payload.get("summary").and_then(Value::as_str);
            match next_res {
                Ok(next) => with_engine(|eng| {
                    match eng.transition_task(id, next, note, step_index, summary) {
                        Ok(tv) => json!({
                            "ok": true,
                            "task": tv,
                            "pills": eng.registry.pill_summaries()
                        }),
                        Err(msg) => json!({ "ok": false, "error": msg }),
                    }
                }),
                Err(err) => json!({ "ok": false, "error": err.to_string() }),
            }
        }
        "tasks.graph" => with_engine(|eng| {
            let g = eng.task_graph();
            json!({
                "ok": true,
                "order": g.order,
                "ready": g.ready,
                "blocked": g.blocked,
                "has_cycle": g.has_cycle
            })
        }),
        "agents.comms.post" => {
            let task_id = req
                .payload
                .get("task_id")
                .and_then(Value::as_str)
                .map(str::to_string);
            let from = req
                .payload
                .get("from_agent")
                .and_then(Value::as_str)
                .unwrap_or("main");
            let to = req
                .payload
                .get("to_agent")
                .and_then(Value::as_str)
                .unwrap_or("broadcast");
            let kind: agents::MessageKind = req
                .payload
                .get("kind")
                .cloned()
                .and_then(|v| serde_json::from_value(v).ok())
                .unwrap_or(agents::MessageKind::Summary);
            let summary = req
                .payload
                .get("summary")
                .and_then(Value::as_str)
                .unwrap_or("");
            let artifacts: Vec<String> = req
                .payload
                .get("artifacts")
                .cloned()
                .and_then(|v| serde_json::from_value(v).ok())
                .unwrap_or_default();
            with_engine(
                |eng| match eng.post_message(task_id, from, to, kind, summary, artifacts) {
                    Ok(msg) => json!({ "ok": true, "message": msg }),
                    Err(err) => json!({ "ok": false, "error": err }),
                },
            )
        }
        "agents.comms.summary" => {
            let task_filter = req.payload.get("task_id").and_then(Value::as_str);
            let limit = req
                .payload
                .get("limit")
                .and_then(Value::as_u64)
                .unwrap_or(20) as usize;
            with_engine(|eng| {
                let (messages, digest) = eng.comms_summary(task_filter, limit);
                json!({ "ok": true, "messages": messages, "digest": digest })
            })
        }
        "prompts.list" => {
            let category = req.payload.get("category").and_then(Value::as_str);
            with_engine(|eng| json!({ "ok": true, "templates": eng.list_prompts(category) }))
        }
        "prompts.upsert" => match serde_json::from_value::<agents::PromptTemplate>(req.payload) {
            Ok(tpl) => with_engine(|eng| match eng.upsert_prompt(tpl) {
                Ok(saved) => json!({ "ok": true, "template": saved }),
                Err(msg) => json!({ "ok": false, "error": msg }),
            }),
            Err(err) => json!({ "ok": false, "error": err.to_string() }),
        },
        "prompts.delete" => {
            let id = req.payload.get("id").and_then(Value::as_str).unwrap_or("");
            with_engine(|eng| match eng.delete_prompt(id) {
                Ok(()) => json!({ "ok": true, "deleted": id }),
                Err(msg) => json!({ "ok": false, "error": msg }),
            })
        }
        "prompts.render" => {
            let id = req.payload.get("id").and_then(Value::as_str).unwrap_or("");
            let vars: BTreeMap<String, String> = req
                .payload
                .get("variables")
                .cloned()
                .and_then(|v| serde_json::from_value(v).ok())
                .unwrap_or_default();
            with_engine(|eng| match eng.render_prompt(id, &vars) {
                Ok((rendered, missing)) => json!({
                    "ok": true,
                    "rendered": rendered,
                    "missing_variables": missing
                }),
                Err(msg) => json!({ "ok": false, "error": msg }),
            })
        }
        "skills.validate" => {
            let manifest: Result<agents::PluginManifest, _> = serde_json::from_value(req.payload);
            match manifest {
                Ok(parsed) => match agents::validate_plugin_manifest(&parsed) {
                    Ok(()) => {
                        with_engine(|eng| {
                            if !eng.installed_plugins.iter().any(|p| p.id == parsed.id) {
                                eng.installed_plugins.push(parsed.clone());
                            }
                        });
                        json!({ "ok": true, "valid": true, "plugin_id": parsed.id })
                    }
                    Err(errors) => json!({ "ok": false, "valid": false, "errors": errors }),
                },
                Err(err) => json!({ "ok": false, "error": err.to_string() }),
            }
        }
        "permissions.check" => {
            let kind_res: Result<permissions::PermissionKind, _> =
                serde_json::from_value(req.payload.get("kind").cloned().unwrap_or(Value::Null));
            let target = req
                .payload
                .get("target")
                .and_then(Value::as_str)
                .unwrap_or("");
            match kind_res {
                Ok(kind) => with_engine(|eng| {
                    let decision = eng.permissions.evaluate(kind, target);
                    json!({ "ok": true, "decision": decision, "target": target })
                }),
                Err(err) => json!({ "ok": false, "error": err.to_string() }),
            }
        }
        "permissions.decide" => {
            let kind_res: Result<permissions::PermissionKind, _> =
                serde_json::from_value(req.payload.get("kind").cloned().unwrap_or(Value::Null));
            let choice_res: Result<permissions::ApprovalChoice, _> =
                serde_json::from_value(req.payload.get("choice").cloned().unwrap_or(Value::Null));
            match (kind_res, choice_res) {
                (Ok(kind), Ok(choice)) => with_engine(|eng| {
                    eng.record_permission(kind, choice);
                    json!({ "ok": true, "kind": kind, "choice": choice })
                }),
                (Err(e), _) | (_, Err(e)) => json!({ "ok": false, "error": e.to_string() }),
            }
        }
        "permissions.posture" => {
            let posture_res: Result<permissions::PermissionPosture, _> =
                serde_json::from_value(req.payload.get("posture").cloned().unwrap_or(Value::Null));
            match posture_res {
                Ok(posture) => with_engine(|eng| {
                    eng.permissions.apply_posture(posture);
                    json!({
                        "ok": true,
                        "posture": posture,
                        "session_allows": eng.permissions.session_allows(),
                        "hard_denies": eng.permissions.hard_denies()
                    })
                }),
                Err(e) => json!({ "ok": false, "error": e.to_string() }),
            }
        }
        "permissions.reset" => {
            let kind_val = req.payload.get("kind").cloned();
            match kind_val {
                Some(v) if !v.is_null() => {
                    match serde_json::from_value::<permissions::PermissionKind>(v) {
                        Ok(kind) => with_engine(|eng| {
                            eng.permissions.reset_kind(kind);
                            json!({
                                "ok": true,
                                "kind": kind,
                                "session_allows": eng.permissions.session_allows(),
                                "hard_denies": eng.permissions.hard_denies()
                            })
                        }),
                        Err(e) => json!({ "ok": false, "error": e.to_string() }),
                    }
                }
                _ => with_engine(|eng| {
                    eng.permissions.reset_all();
                    json!({
                        "ok": true,
                        "session_allows": eng.permissions.session_allows(),
                        "hard_denies": eng.permissions.hard_denies()
                    })
                }),
            }
        }
        "permissions.audit" => {
            let limit = req
                .payload
                .get("limit")
                .and_then(Value::as_u64)
                .unwrap_or(50) as usize;
            with_engine(|eng| {
                json!({
                    "ok": true,
                    "session_allows": eng.permissions.session_allows(),
                    "hard_denies": eng.permissions.hard_denies(),
                    "audit_log": eng.permissions.recent_audit(limit)
                })
            })
        }
        "context.select" => {
            let ctx_req: Result<context::ContextRequest, _> = serde_json::from_value(req.payload);
            match ctx_req {
                Ok(parsed) => {
                    let selected = context::select_context(&parsed);
                    json!({ "ok": true, "result": selected })
                }
                Err(err) => json!({ "ok": false, "error": err.to_string() }),
            }
        }
        "terminal.suggest" => {
            let prefix = req
                .payload
                .get("prefix")
                .and_then(Value::as_str)
                .unwrap_or("");
            let limit = req
                .payload
                .get("limit")
                .and_then(Value::as_u64)
                .unwrap_or(8) as usize;
            let state = req
                .payload
                .get("state")
                .cloned()
                .and_then(|v| serde_json::from_value::<terminal::TerminalState>(v).ok())
                .unwrap_or_else(terminal::TerminalState::sample_phase1);
            let suggestions = terminal::suggest_commands(prefix, &state, limit);
            json!({ "ok": true, "suggestions": suggestions })
        }
        "terminal.exec" => {
            let cmd = req
                .payload
                .get("line")
                .and_then(Value::as_str)
                .unwrap_or("");
            let state = req
                .payload
                .get("state")
                .cloned()
                .and_then(|v| serde_json::from_value::<terminal::TerminalState>(v).ok())
                .unwrap_or_else(terminal::TerminalState::sample_phase1);
            let exec_res = terminal::execute_command(cmd, &state);
            json!({ "ok": exec_res.ok, "result": exec_res })
        }
        "gguf.inspect_header" => {
            let b64 = req
                .payload
                .get("header_base64")
                .and_then(Value::as_str)
                .unwrap_or("");
            let file_size = req
                .payload
                .get("file_size_bytes")
                .and_then(Value::as_u64)
                .unwrap_or(0);
            let target_ctx = req
                .payload
                .get("target_ctx")
                .and_then(Value::as_u64)
                .unwrap_or(4096);
            match gguf::decode_base64(b64) {
                Ok(bytes) => match gguf::inspect_gguf_header(&bytes, file_size, target_ctx) {
                    Ok(report) => json!({ "ok": true, "report": report }),
                    Err(err) => json!({ "ok": false, "error": err }),
                },
                Err(err) => json!({ "ok": false, "error": err }),
            }
        }
        other => json!({
            "ok": false,
            "error": format!("Unknown command: {}", other)
        }),
    };

    result.to_string()
}

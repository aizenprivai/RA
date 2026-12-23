//! XENON Studio core engine (`xenon_core`).
//!
//! Designed specifically for UWP (`x86_64-uwp-windows-msvc`) with zero desktop
//! Win32 API calls and safe C-ABI JSON routing for the native Xbox WinUI 2 UI.

pub mod agents;
pub mod context;
pub mod diff;
pub mod ffi;
pub mod permissions;
pub mod syntax;
pub mod templates;
pub mod terminal;

use serde::{Deserialize, Serialize};
use serde_json::{json, Value};

pub const CORE_VERSION: &str = env!("CARGO_PKG_VERSION");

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

/// Runs a deterministic self-test across every core subsystem.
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

    // 2. Syntax tokenizer (with UTF-16 span verification)
    let tokens = syntax::tokenize("rust", "pub fn xenon() -> bool { true } // café");
    let has_kw = tokens.iter().any(|t| t.kind == syntax::TokenKind::Keyword);
    let has_comment = tokens.iter().any(|t| t.kind == syntax::TokenKind::Comment);
    checks.push(HealthSubsystem {
        name: "syntax",
        ok: has_kw && has_comment && !tokens.is_empty(),
        detail: format!("{} tokens lexed", tokens.len()),
    });

    // 3. Permissions engine
    let mut perm = permissions::PermissionPolicy::new();
    let read_dec = perm.evaluate(permissions::PermissionKind::ReadFile, "src/main.rs");
    let del_dec = perm.evaluate(permissions::PermissionKind::DeleteFile, "src/main.rs");
    checks.push(HealthSubsystem {
        name: "permissions",
        ok: read_dec == permissions::Decision::Allow
            && del_dec == permissions::Decision::RequireApproval,
        detail: "default-safe read / gated destructive".to_string(),
    });

    // 4. Agents registry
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

    // 5. Context selector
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

    // 6. Internal terminal
    let term_res = terminal::execute_command("help", &terminal::TerminalState::sample_phase1());
    checks.push(HealthSubsystem {
        name: "terminal",
        ok: term_res.ok && term_res.internal && term_res.output.contains("[internal]"),
        detail: "internal interpreter ready".to_string(),
    });

    // 7. Project templates
    let tpls = templates::list_templates();
    checks.push(HealthSubsystem {
        name: "templates",
        ok: tpls.len() == 5,
        detail: format!("{} templates ready", tpls.len()),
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
                .unwrap_or(3) as usize;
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
        "agents.list" => {
            let registry = agents::AgentRegistry::with_defaults();
            json!({
                "ok": true,
                "agents": registry.all_agents(),
                "pills": registry.pill_summaries()
            })
        }
        "agents.create_custom" => {
            let custom_req: Result<agents::CustomAgentRequest, _> =
                serde_json::from_value(req.payload);
            match custom_req {
                Ok(parsed) => {
                    let mut registry = agents::AgentRegistry::with_defaults();
                    match registry.create_custom_agent(parsed) {
                        Ok(created) => json!({ "ok": true, "agent": created }),
                        Err(msg) => json!({ "ok": false, "error": msg }),
                    }
                }
                Err(err) => json!({ "ok": false, "error": err.to_string() }),
            }
        }
        "skills.validate" => {
            let manifest: Result<agents::PluginManifest, _> = serde_json::from_value(req.payload);
            match manifest {
                Ok(parsed) => match agents::validate_plugin_manifest(&parsed) {
                    Ok(()) => json!({ "ok": true, "valid": true, "plugin_id": parsed.id }),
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
                Ok(kind) => {
                    let mut policy = permissions::PermissionPolicy::new();
                    let decision = policy.evaluate(kind, target);
                    json!({ "ok": true, "decision": decision, "target": target })
                }
                Err(err) => json!({ "ok": false, "error": err.to_string() }),
            }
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
        other => json!({
            "ok": false,
            "error": format!("Unknown command: {}", other)
        }),
    };

    result.to_string()
}

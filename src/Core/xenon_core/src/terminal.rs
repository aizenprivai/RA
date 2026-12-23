//! Honest internal terminal command interpreter for Xbox UWP AppContainer.
//!
//! Xbox UWP apps cannot spawn arbitrary OS binaries (`rustc`, `git`, `cmd`,
//! `python`). Every command clearly distinguishes internal operations from
//! unsupported OS-level execution and returns structured side-effect hints
//! (`action`, `target_path`) for safe execution against `LocalFolder`.

use serde::{Deserialize, Serialize};

use crate::CORE_VERSION;

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct VirtualEntry {
    pub path: String,
    pub is_dir: bool,
    #[serde(default)]
    pub content: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct TerminalState {
    pub cwd: String,
    pub project_name: String,
    pub branch: String,
    #[serde(default)]
    pub entries: Vec<VirtualEntry>,
}

impl TerminalState {
    /// Sample state used for diagnostics when no live workspace is passed.
    pub fn sample_phase1() -> Self {
        Self {
            cwd: "/workspace/XENON-Studio".to_string(),
            project_name: "XENON-Studio".to_string(),
            branch: "main".to_string(),
            entries: vec![
                VirtualEntry {
                    path: "/workspace/XENON-Studio/README.md".to_string(),
                    is_dir: false,
                    content: "XENON Studio — Xbox Series S/X AI-first IDE".to_string(),
                },
                VirtualEntry {
                    path: "/workspace/XENON-Studio/src/Core/xenon_core/Cargo.toml".to_string(),
                    is_dir: false,
                    content: format!("name = \"xenon_core\"\nversion = \"{}\"", CORE_VERSION),
                },
                VirtualEntry {
                    path: "/workspace/XENON-Studio/src/UI/XenonStudio.Xbox".to_string(),
                    is_dir: true,
                    content: String::new(),
                },
            ],
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct StyledSpan {
    pub text: String,
    pub tone: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct TerminalOutput {
    pub ok: bool,
    pub internal: bool,
    pub command: String,
    pub action: String,
    pub target_path: String,
    pub output: String,
    #[serde(default)]
    pub styled_lines: Vec<Vec<StyledSpan>>,
}

fn span(text: &str, tone: &str) -> StyledSpan {
    StyledSpan {
        text: text.to_string(),
        tone: tone.to_string(),
    }
}

fn result(
    ok: bool,
    internal: bool,
    command: &str,
    action: &str,
    target_path: &str,
    output: String,
) -> TerminalOutput {
    TerminalOutput {
        ok,
        internal,
        command: command.to_string(),
        action: action.to_string(),
        target_path: target_path.to_string(),
        output,
        styled_lines: Vec::new(),
    }
}

fn is_safe_rel_path(path: &str) -> bool {
    !path.is_empty() && !path.contains("..") && !path.starts_with('/') && !path.starts_with('\\')
}

fn build_neofetch() -> TerminalOutput {
    // Purely decorative, TV-readable (<= 66 columns). Performs no system probing.
    let rows: Vec<Vec<StyledSpan>> = vec![
        vec![
            span("   ╲╲      ╱╱     ", "blue"),
            span("XENON Studio", "primary"),
        ],
        vec![
            span("    ╲╲    ╱╱      ", "blue"),
            span("──────────────────────────────", "muted"),
        ],
        vec![
            span("     ╲╲  ╱╱       ", "blue"),
            span("Version   · ", "violet"),
            span("0.2.0-alpha", "primary"),
        ],
        vec![
            span("      ╲╲╱╱        ", "violet"),
            span("Platform  · ", "violet"),
            span("Xbox Series S/X (UWP x64)", "primary"),
        ],
        vec![
            span("      ╱╱╲╲        ", "violet"),
            span("Core      · ", "violet"),
            span("Rust (xenon_core · native)", "success"),
        ],
        vec![
            span("     ╱╱  ╲╲       ", "violet"),
            span("UI        · ", "violet"),
            span("WinUI 2.8 · Xenon Cockpit", "primary"),
        ],
        vec![
            span("    ╱╱    ╲╲      ", "blue"),
            span("AI        · ", "violet"),
            span("Google Gemini (Dynamic API)", "primary"),
        ],
        vec![
            span("   ╱╱      ╲╲     ", "blue"),
            span("Input     · ", "violet"),
            span("Gamepad · Mouse · Keyboard", "secondary"),
        ],
        vec![
            span("                  ", "muted"),
            span("Palette   · ", "violet"),
            span("██ ", "blue"),
            span("██ ", "violet"),
            span("██ ", "success"),
            span("██ ", "warning"),
            span("██", "danger"),
        ],
    ];

    let mut plain_lines = Vec::with_capacity(rows.len());
    for line in &rows {
        let joined: String = line.iter().map(|s| s.text.as_str()).collect();
        plain_lines.push(joined);
    }

    TerminalOutput {
        ok: true,
        internal: true,
        command: "neofetch".to_string(),
        action: "none".to_string(),
        target_path: String::new(),
        output: plain_lines.join("\n"),
        styled_lines: rows,
    }
}

/// Executes a single command line strictly inside the internal interpreter.
pub fn execute_command(line: &str, state: &TerminalState) -> TerminalOutput {
    let trimmed = line.trim();
    if trimmed.is_empty() {
        return result(true, true, "", "none", "", String::new());
    }

    let parts: Vec<&str> = trimmed.split_whitespace().collect();
    let head = parts[0];

    match head {
        "neofetch" => build_neofetch(),
        "help" => result(
            true,
            true,
            "help",
            "none",
            "",
            "[internal] Available commands:\n\
  help            Show this help\n\
  neofetch        Display decorative XENON Studio banner\n\
  clear           Clear terminal view\n\
  pwd             Show current workspace path\n\
  ls              List active project entries\n\
  cd <dir>        Change workspace directory\n\
  cat <file>      Display file content\n\
  mkdir <dir>     Create directory in active project\n\
  touch <file>    Create empty file in active project\n\
  find <term>     Find paths matching term\n\
  grep <term>     Search file contents\n\
  project info    Show active project metadata\n\
  agent status    Show built-in agent roster status\n\
  git status      Show snapshot/branch status\n\
  diagnostics     Show runtime engine summary\n\n\
Note: Native OS commands (rustc, git, python, cmd) are blocked by Xbox UWP sandbox."
                .to_string(),
        ),
        "clear" => result(
            true,
            true,
            "clear",
            "clear",
            "",
            "[internal:clear]".to_string(),
        ),
        "pwd" => result(
            true,
            true,
            "pwd",
            "none",
            "",
            format!("[internal] {}", state.cwd),
        ),
        "ls" => {
            let mut lines = vec![format!("[internal] Entries in {}:", state.cwd)];
            for entry in &state.entries {
                let kind = if entry.is_dir { "DIR " } else { "FILE" };
                lines.push(format!("  {}  {}", kind, entry.path));
            }
            result(true, true, "ls", "none", "", lines.join("\n"))
        }
        "cd" => {
            let target = parts.get(1).copied().unwrap_or("/");
            if target.contains("..") && target != ".." {
                return result(
                    false,
                    true,
                    "cd",
                    "none",
                    "",
                    "[internal] Path traversal is disallowed.".to_string(),
                );
            }
            result(
                true,
                true,
                "cd",
                "cd",
                target,
                format!("[internal] cd -> {}", target),
            )
        }
        "mkdir" => {
            let target = parts.get(1).copied().unwrap_or("");
            if !is_safe_rel_path(target) {
                return result(
                    false,
                    true,
                    "mkdir",
                    "none",
                    "",
                    "[internal] Usage: mkdir <relative-dir>".to_string(),
                );
            }
            result(
                true,
                true,
                "mkdir",
                "mkdir",
                target,
                format!("[internal] Created directory '{}'", target),
            )
        }
        "touch" => {
            let target = parts.get(1).copied().unwrap_or("");
            if !is_safe_rel_path(target) {
                return result(
                    false,
                    true,
                    "touch",
                    "none",
                    "",
                    "[internal] Usage: touch <relative-file>".to_string(),
                );
            }
            result(
                true,
                true,
                "touch",
                "touch",
                target,
                format!("[internal] Created file '{}'", target),
            )
        }
        "cat" => {
            let target = parts.get(1).copied().unwrap_or("");
            if target.is_empty() {
                return result(
                    false,
                    true,
                    "cat",
                    "none",
                    "",
                    "[internal] Usage: cat <filename>".to_string(),
                );
            }
            match state
                .entries
                .iter()
                .find(|e| !e.is_dir && e.path.ends_with(target))
            {
                Some(entry) => result(
                    true,
                    true,
                    "cat",
                    "none",
                    "",
                    format!("[internal] {}\n{}", entry.path, entry.content),
                ),
                None => result(
                    false,
                    true,
                    "cat",
                    "none",
                    "",
                    format!("[internal] File not found: {}", target),
                ),
            }
        }
        "find" => {
            let term = parts.get(1).copied().unwrap_or("").to_ascii_lowercase();
            let hits: Vec<String> = state
                .entries
                .iter()
                .filter(|e| term.is_empty() || e.path.to_ascii_lowercase().contains(&term))
                .map(|e| format!("  {}", e.path))
                .collect();
            let out = if hits.is_empty() {
                format!("[internal] No paths matching '{}'", term)
            } else {
                format!("[internal] Matches:\n{}", hits.join("\n"))
            };
            result(true, true, "find", "none", "", out)
        }
        "grep" => {
            let term = parts.get(1).copied().unwrap_or("").to_ascii_lowercase();
            if term.is_empty() {
                return result(
                    false,
                    true,
                    "grep",
                    "none",
                    "",
                    "[internal] Usage: grep <term>".to_string(),
                );
            }
            let hits: Vec<String> = state
                .entries
                .iter()
                .filter(|e| !e.is_dir && e.content.to_ascii_lowercase().contains(&term))
                .map(|e| format!("  {}: {}", e.path, e.content.replace('\n', " | ")))
                .collect();
            let out = if hits.is_empty() {
                format!("[internal] No content matching '{}'", term)
            } else {
                format!("[internal] Matches:\n{}", hits.join("\n"))
            };
            result(true, true, "grep", "none", "", out)
        }
        "project" if parts.get(1) == Some(&"info") => result(
            true,
            true,
            "project info",
            "none",
            "",
            format!(
                "[internal] Project: {} | Branch: {} | Entries: {} | Engine: xenon_core v{}",
                state.project_name,
                state.branch,
                state.entries.len(),
                CORE_VERSION
            ),
        ),
        "agent" if parts.get(1) == Some(&"status") => result(
            true,
            true,
            "agent status",
            "none",
            "",
            "[internal] Main (adaptive) + 7 specialists (Arch, Dev, Res, Dbg, Rev, Tst, Doc)"
                .to_string(),
        ),
        "git" if parts.get(1) == Some(&"status") => result(
            true,
            true,
            "git status",
            "none",
            "",
            format!(
                "[internal] Branch '{}' (snapshot placeholder — live GitHub sync: Phase 6)",
                state.branch
            ),
        ),
        "diagnostics" => result(
            true,
            true,
            "diagnostics",
            "none",
            "",
            format!(
                "[internal] xenon_core v{} | arch={} | os={} | sandbox=UWP AppContainer",
                CORE_VERSION,
                std::env::consts::ARCH,
                std::env::consts::OS
            ),
        ),
        other
            if matches!(
                other,
                "rustc"
                    | "cargo"
                    | "python"
                    | "python3"
                    | "node"
                    | "npm"
                    | "cmd"
                    | "powershell"
                    | "bash"
            ) =>
        {
            result(
                false,
                false,
                other,
                "none",
                "",
                format!(
                    "[os-blocked] '{}' cannot execute inside the Xbox UWP AppContainer sandbox.",
                    other
                ),
            )
        }
        other => result(
            false,
            true,
            other,
            "none",
            "",
            format!(
                "[internal] Unknown command '{}'. Type 'help' for available commands.",
                other
            ),
        ),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn distinguishes_internal_and_os_blocked_commands() {
        let state = TerminalState::sample_phase1();
        let help = execute_command("help", &state);
        assert!(help.ok && help.internal);

        let rustc = execute_command("rustc --version", &state);
        assert!(!rustc.ok && !rustc.internal);
        assert!(rustc.output.contains("[os-blocked]"));

        let cat = execute_command("cat README.md", &state);
        assert!(cat.ok && cat.output.contains("XENON Studio"));

        let mk = execute_command("mkdir src/utils", &state);
        assert!(mk.ok && mk.action == "mkdir" && mk.target_path == "src/utils");

        let bad_touch = execute_command("touch ../bad.txt", &state);
        assert!(!bad_touch.ok);
    }

    #[test]
    fn neofetch_returns_decorative_styled_banner() {
        let state = TerminalState::sample_phase1();
        let neo = execute_command("neofetch", &state);
        assert!(neo.ok && neo.internal);
        assert_eq!(neo.action, "none");
        assert_eq!(neo.styled_lines.len(), 9);
        assert!(neo.output.contains("XENON Studio"));
        assert!(neo.output.contains("Xbox Series S/X"));
        assert!(neo.styled_lines[8].iter().any(|s| s.tone == "danger"));
    }
}

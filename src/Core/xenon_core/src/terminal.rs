//! Honest internal terminal command interpreter for Xbox UWP AppContainer.
//!
//! Xbox UWP apps cannot spawn arbitrary OS binaries (`rustc`, `git`, `cmd`,
//! `python`). Every command clearly distinguishes internal operations from
//! unsupported OS-level execution.

use serde::{Deserialize, Serialize};

use crate::CORE_VERSION;

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct VirtualEntry {
    pub path: String,
    pub is_dir: bool,
    pub content: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct TerminalState {
    pub cwd: String,
    pub project_name: String,
    pub branch: String,
    pub entries: Vec<VirtualEntry>,
}

impl TerminalState {
    /// Sample Phase 1 state used for diagnostics & interactive shell validation.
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
pub struct TerminalOutput {
    pub ok: bool,
    pub internal: bool,
    pub command: String,
    pub output: String,
}

/// Executes a single command line strictly inside the internal interpreter.
pub fn execute_command(line: &str, state: &TerminalState) -> TerminalOutput {
    let trimmed = line.trim();
    if trimmed.is_empty() {
        return TerminalOutput {
            ok: true,
            internal: true,
            command: String::new(),
            output: String::new(),
        };
    }

    let parts: Vec<&str> = trimmed.split_whitespace().collect();
    let head = parts[0];

    match head {
        "help" => TerminalOutput {
            ok: true,
            internal: true,
            command: "help".to_string(),
            output: "[internal] Available commands:\n  help            Show this help\n  clear           Clear terminal view\n  pwd             Show current workspace path\n  ls              List virtual workspace entries\n  cat <file>      Display workspace file content\n  find <term>     Find paths matching term\n  grep <term>     Search file contents\n  project info    Show active project metadata\n  agent status    Show built-in agent roster status\n  git status      Show snapshot/branch status\n  diagnostics     Show runtime engine summary\n\nNote: Native OS commands (rustc, git, python, cmd) are blocked by the Xbox UWP sandbox. Use GitHub Actions for compilation and tests.".to_string(),
        },
        "clear" => TerminalOutput {
            ok: true,
            internal: true,
            command: "clear".to_string(),
            output: "[internal:clear]".to_string(),
        },
        "pwd" => TerminalOutput {
            ok: true,
            internal: true,
            command: "pwd".to_string(),
            output: format!("[internal] {}", state.cwd),
        },
        "ls" => {
            let mut lines = vec![format!("[internal] Entries in {}:", state.cwd)];
            for entry in &state.entries {
                let kind = if entry.is_dir { "DIR " } else { "FILE" };
                lines.push(format!("  {}  {}", kind, entry.path));
            }
            TerminalOutput {
                ok: true,
                internal: true,
                command: "ls".to_string(),
                output: lines.join("\n"),
            }
        }
        "cat" => {
            let target = parts.get(1).copied().unwrap_or("");
            if target.is_empty() {
                return TerminalOutput {
                    ok: false,
                    internal: true,
                    command: "cat".to_string(),
                    output: "[internal] Usage: cat <filename>".to_string(),
                };
            }
            match state
                .entries
                .iter()
                .find(|e| !e.is_dir && e.path.ends_with(target))
            {
                Some(entry) => TerminalOutput {
                    ok: true,
                    internal: true,
                    command: "cat".to_string(),
                    output: format!("[internal] {}\n{}", entry.path, entry.content),
                },
                None => TerminalOutput {
                    ok: false,
                    internal: true,
                    command: "cat".to_string(),
                    output: format!("[internal] File not found: {}", target),
                },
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
            TerminalOutput {
                ok: true,
                internal: true,
                command: "find".to_string(),
                output: if hits.is_empty() {
                    format!("[internal] No paths matching '{}'", term)
                } else {
                    format!("[internal] Matches:\n{}", hits.join("\n"))
                },
            }
        }
        "grep" => {
            let term = parts.get(1).copied().unwrap_or("").to_ascii_lowercase();
            if term.is_empty() {
                return TerminalOutput {
                    ok: false,
                    internal: true,
                    command: "grep".to_string(),
                    output: "[internal] Usage: grep <term>".to_string(),
                };
            }
            let hits: Vec<String> = state
                .entries
                .iter()
                .filter(|e| !e.is_dir && e.content.to_ascii_lowercase().contains(&term))
                .map(|e| format!("  {}: {}", e.path, e.content.replace('\n', " | ")))
                .collect();
            TerminalOutput {
                ok: true,
                internal: true,
                command: "grep".to_string(),
                output: if hits.is_empty() {
                    format!("[internal] No content matching '{}'", term)
                } else {
                    format!("[internal] Matches:\n{}", hits.join("\n"))
                },
            }
        }
        "project" if parts.get(1) == Some(&"info") => TerminalOutput {
            ok: true,
            internal: true,
            command: "project info".to_string(),
            output: format!(
                "[internal] Project: {} | Branch: {} | Entries: {} | Engine: xenon_core v{}",
                state.project_name,
                state.branch,
                state.entries.len(),
                CORE_VERSION
            ),
        },
        "agent" if parts.get(1) == Some(&"status") => TerminalOutput {
            ok: true,
            internal: true,
            command: "agent status".to_string(),
            output: "[internal] Main (adaptive) + 7 specialists (Arch, Dev, Res, Dbg, Rev, Tst, Doc) — all idle".to_string(),
        },
        "git" if parts.get(1) == Some(&"status") => TerminalOutput {
            ok: true,
            internal: true,
            command: "git status".to_string(),
            output: format!(
                "[internal] Branch '{}' (GitHub API sync is handled via GitHub module; native git.exe is unavailable on Xbox UWP)",
                state.branch
            ),
        },
        "diagnostics" => TerminalOutput {
            ok: true,
            internal: true,
            command: "diagnostics".to_string(),
            output: format!(
                "[internal] xenon_core v{} | arch={} | os={} | sandbox=UWP AppContainer",
                CORE_VERSION,
                std::env::consts::ARCH,
                std::env::consts::OS
            ),
        },
        other if matches!(other, "rustc" | "cargo" | "python" | "python3" | "node" | "npm" | "cmd" | "powershell" | "bash") => {
            TerminalOutput {
                ok: false,
                internal: false,
                command: other.to_string(),
                output: format!(
                    "[os-blocked] '{}' cannot execute inside the Xbox UWP AppContainer sandbox. Trigger a GitHub Actions workflow instead.",
                    other
                ),
            }
        }
        other => TerminalOutput {
            ok: false,
            internal: true,
            command: other.to_string(),
            output: format!("[internal] Unknown command '{}'. Type 'help' for available commands.", other),
        },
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
    }
}

//! Honest internal terminal command interpreter for Xbox UWP AppContainer.
//!
//! Features a quote-aware command parser, unified command catalog powering both
//! `help` and `terminal.suggest`, structured workspace actions (`mkdir`,
//! `touch`, `cd`, `open_diff`, `restore_checkpoint`), and the decorative
//! 2-Quiet + 1-Loud `neofetch` banner.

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
pub struct VirtualCheckpoint {
    pub id: String,
    pub file_path: String,
    #[serde(default)]
    pub created_at_utc: String,
    #[serde(default)]
    pub size_bytes: u64,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct VirtualTaskSummary {
    pub id: String,
    pub title: String,
    pub assigned_agent: String,
    pub status: String,
    #[serde(default)]
    pub blocked_by: Vec<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct TerminalState {
    pub cwd: String,
    pub project_name: String,
    pub branch: String,
    #[serde(default)]
    pub entries: Vec<VirtualEntry>,
    #[serde(default)]
    pub checkpoints: Vec<VirtualCheckpoint>,
    #[serde(default)]
    pub tasks: Vec<VirtualTaskSummary>,
}

impl TerminalState {
    /// Sample state used for diagnostics when no live workspace is passed.
    pub fn sample_phase1() -> Self {
        Self {
            cwd: "/workspace/RA".to_string(),
            project_name: "RA".to_string(),
            branch: "main".to_string(),
            entries: vec![
                VirtualEntry {
                    path: "README.md".to_string(),
                    is_dir: false,
                    content: "RA — Xbox Series S/X AI-first IDE".to_string(),
                },
                VirtualEntry {
                    path: "src/Core/xenon_core/Cargo.toml".to_string(),
                    is_dir: false,
                    content: format!("name = \"xenon_core\"\nversion = \"{}\"", CORE_VERSION),
                },
                VirtualEntry {
                    path: "src/UI/XenonStudio.Xbox".to_string(),
                    is_dir: true,
                    content: String::new(),
                },
            ],
            checkpoints: Vec::new(),
            tasks: Vec::new(),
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

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct TerminalSuggestion {
    pub text: String,
    pub display: String,
    pub kind: String,
    pub description: String,
    pub replace_start: usize,
}

struct CommandSpec {
    name: &'static str,
    usage: &'static str,
    description: &'static str,
}

const COMMAND_SPECS: &[CommandSpec] = &[
    CommandSpec {
        name: "help",
        usage: "help [topic]",
        description: "Afficher l'aide des commandes internes",
    },
    CommandSpec {
        name: "neofetch",
        usage: "neofetch",
        description: "Bannière décorative RA (sans sonde OS)",
    },
    CommandSpec {
        name: "clear",
        usage: "clear",
        description: "Effacer la sortie du terminal",
    },
    CommandSpec {
        name: "pwd",
        usage: "pwd",
        description: "Afficher le répertoire courant",
    },
    CommandSpec {
        name: "ls",
        usage: "ls",
        description: "Lister les fichiers du projet actif",
    },
    CommandSpec {
        name: "cd",
        usage: "cd <dir>",
        description: "Changer de répertoire virtuel",
    },
    CommandSpec {
        name: "cat",
        usage: "cat <file>",
        description: "Afficher le contenu d'un fichier",
    },
    CommandSpec {
        name: "mkdir",
        usage: "mkdir <dir>",
        description: "Créer un dossier dans le projet actif",
    },
    CommandSpec {
        name: "touch",
        usage: "touch <file>",
        description: "Créer un fichier vide dans le projet actif",
    },
    CommandSpec {
        name: "find",
        usage: "find <term>",
        description: "Chercher des chemins correspondants",
    },
    CommandSpec {
        name: "grep",
        usage: "grep <term>",
        description: "Chercher du texte dans les fichiers",
    },
    CommandSpec {
        name: "diff",
        usage: "diff <file> | diff help",
        description: "Ouvrir la vue Diff pour un fichier",
    },
    CommandSpec {
        name: "checkpoints list",
        usage: "checkpoints list",
        description: "Lister les points de restauration du projet",
    },
    CommandSpec {
        name: "checkpoints restore",
        usage: "checkpoints restore <id>",
        description: "Demander la restauration d'un checkpoint",
    },
    CommandSpec {
        name: "tasks list",
        usage: "tasks list | ready | blocked",
        description: "Afficher les tâches d'orchestration",
    },
    CommandSpec {
        name: "project info",
        usage: "project info",
        description: "Métadonnées du projet actif",
    },
    CommandSpec {
        name: "agent status",
        usage: "agent status",
        description: "État des agents enregistrés",
    },
    CommandSpec {
        name: "git status",
        usage: "git status",
        description: "Statut local (synchronisation GitHub en Phase 6)",
    },
    CommandSpec {
        name: "diagnostics",
        usage: "diagnostics",
        description: "Résumé du moteur xenon_core",
    },
];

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

/// Quote-aware command tokenizer rejecting shell pipelines/redirections cleanly.
pub fn parse_command_line(line: &str) -> Result<Vec<String>, String> {
    let mut args = Vec::new();
    let mut current = String::new();
    let mut quote: Option<char> = None;
    let mut in_token = false;
    let mut chars = line.chars().peekable();

    while let Some(c) = chars.next() {
        match quote {
            Some(q) => {
                if c == '\\' && q == '"' {
                    if let Some(esc) = chars.next() {
                        current.push(esc);
                    }
                } else if c == q {
                    quote = None;
                } else {
                    current.push(c);
                }
            }
            None => match c {
                ' ' | '\t' => {
                    if in_token {
                        args.push(std::mem::take(&mut current));
                        in_token = false;
                    }
                }
                '"' | '\'' => {
                    quote = Some(c);
                    in_token = true;
                }
                '|' | ';' | '>' | '<' => {
                    return Err(
                        "[internal] Les pipelines et redirections shell ne sont pas supportés dans la sandbox Xbox UWP."
                            .to_string(),
                    );
                }
                '&' if chars.peek() == Some(&'&') => {
                    return Err(
                        "[internal] Les chaînes de commandes '&&' ne sont pas supportées."
                            .to_string(),
                    );
                }
                _ => {
                    current.push(c);
                    in_token = true;
                }
            },
        }
    }

    if quote.is_some() {
        return Err("[internal] Guillemet non fermé dans la commande.".to_string());
    }
    if in_token {
        args.push(current);
    }
    Ok(args)
}

fn is_safe_rel_path(path: &str) -> bool {
    let norm = path.replace('\\', "/");
    !norm.is_empty()
        && !norm.contains("..")
        && !norm.starts_with('/')
        && !norm
            .chars()
            .any(|c| matches!(c, ':' | '*' | '?' | '"' | '<' | '>' | '|') || (c as u32) < 0x20)
}

fn build_neofetch() -> TerminalOutput {
    // Purely decorative, TV-readable (<= 66 columns). Ultraviolet Voltage palette.
    let ver_line = format!("{} (UWP-safe)", CORE_VERSION);
    let rows: Vec<Vec<StyledSpan>> = vec![
        vec![
            span("     ╭─────╮      ", "indigo"),
            span("RA", "primary"),
            span(" · Ultraviolet Voltage", "volt"),
        ],
        vec![
            span("   ╱  ", "indigo"),
            span("▀▀▀", "volt"),
            span("   ╲    ", "indigo"),
            span("──────────────────────────────", "muted"),
        ],
        vec![
            span("  │  ", "indigo"),
            span("╱", "volt"),
            span("   ", "muted"),
            span("●", "volt"),
            span("    ", "muted"),
            span("    ", "indigo"),
            span("Version   · ", "volt"),
            span(&ver_line, "primary"),
        ],
        vec![
            span("  │ ", "indigo"),
            span("╱", "volt"),
            span("         │   ", "indigo"),
            span("Platform  · ", "volt"),
            span("Xbox Series S/X (UWP x64)", "primary"),
        ],
        vec![
            span("  │", "indigo"),
            span("╱", "volt"),
            span("          │   ", "indigo"),
            span("Core      · ", "volt"),
            span("Rust (xenon_core · native)", "primary"),
        ],
        vec![
            span("  ", "muted"),
            span("╱", "volt"),
            span("   ╲____╱    ", "indigo"),
            span("UI        · ", "volt"),
            span("WinUI 2.8 · Ultraviolet Voltage", "primary"),
        ],
        vec![
            span("                  ", "muted"),
            span("AI        · ", "volt"),
            span("Google Gemini (Dynamic API)", "primary"),
        ],
        vec![
            span("                  ", "muted"),
            span("Input     · ", "volt"),
            span("Gamepad · Mouse · Keyboard", "secondary"),
        ],
        vec![
            span("                  ", "muted"),
            span("Palette   · ", "volt"),
            span("██ ", "muted"),
            span("██ ", "indigo"),
            span("██", "volt"),
            span("  (Ink Navy · Indigo · Volt)", "muted"),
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

/// Returns command and workspace path suggestions for interactive autocomplete.
pub fn suggest_commands(
    prefix: &str,
    state: &TerminalState,
    limit: usize,
) -> Vec<TerminalSuggestion> {
    let cap = limit.clamp(1, 20);
    let trimmed = prefix.trim_start();
    let lower = trimmed.to_ascii_lowercase();
    let mut out = Vec::new();

    // Path completion for file-taking commands
    for cmd in ["cat ", "cd ", "diff ", "find "] {
        if let Some(rest) = lower.strip_prefix(cmd) {
            let replace_start = prefix.len() - rest.len();
            for entry in &state.entries {
                if cmd == "cd " && !entry.is_dir {
                    continue;
                }
                if entry.path.to_ascii_lowercase().contains(rest) {
                    let formatted = if entry.path.contains(' ') {
                        format!("\"{}\"", entry.path)
                    } else {
                        entry.path.clone()
                    };
                    out.push(TerminalSuggestion {
                        text: format!("{}{}", cmd, formatted),
                        display: entry.path.clone(),
                        kind: if entry.is_dir { "dir" } else { "file" }.to_string(),
                        description: if entry.is_dir {
                            "Dossier du projet"
                        } else {
                            "Fichier du projet"
                        }
                        .to_string(),
                        replace_start,
                    });
                    if out.len() >= cap {
                        return out;
                    }
                }
            }
            return out;
        }
    }

    // Command prefix matches first, then substring matches
    for spec in COMMAND_SPECS {
        if lower.is_empty() || spec.name.starts_with(&lower) {
            out.push(TerminalSuggestion {
                text: spec.name.to_string(),
                display: spec.usage.to_string(),
                kind: "command".to_string(),
                description: spec.description.to_string(),
                replace_start: 0,
            });
            if out.len() >= cap {
                return out;
            }
        }
    }
    if out.len() < cap && !lower.is_empty() {
        for spec in COMMAND_SPECS {
            if !spec.name.starts_with(&lower) && spec.name.contains(&lower) {
                out.push(TerminalSuggestion {
                    text: spec.name.to_string(),
                    display: spec.usage.to_string(),
                    kind: "command".to_string(),
                    description: spec.description.to_string(),
                    replace_start: 0,
                });
                if out.len() >= cap {
                    return out;
                }
            }
        }
    }

    out
}

/// Executes a single command line strictly inside the internal interpreter.
pub fn execute_command(line: &str, state: &TerminalState) -> TerminalOutput {
    let trimmed = line.trim();
    if trimmed.is_empty() {
        return result(true, true, "", "none", "", String::new());
    }

    let parts = match parse_command_line(trimmed) {
        Ok(p) => p,
        Err(err) => return result(false, true, trimmed, "none", "", err),
    };
    if parts.is_empty() {
        return result(true, true, "", "none", "", String::new());
    }
    let head = parts[0].as_str();
    let arg1 = parts.get(1).map(String::as_str).unwrap_or("");
    let arg2 = parts.get(2).map(String::as_str).unwrap_or("");

    match head {
        "neofetch" => build_neofetch(),
        "help" => {
            if !arg1.is_empty() {
                if let Some(spec) = COMMAND_SPECS.iter().find(|s| s.name.starts_with(arg1)) {
                    return result(
                        true,
                        true,
                        "help",
                        "none",
                        "",
                        format!("[internal] {} — {}", spec.usage, spec.description),
                    );
                }
            }
            let mut lines = vec!["[internal] Commandes internes disponibles :".to_string()];
            for spec in COMMAND_SPECS {
                lines.push(format!("  {:<24} {}", spec.usage, spec.description));
            }
            lines.push(
                "\nNote : Les compilateurs OS (rustc, git, python, cmd) sont bloqués par la sandbox Xbox UWP."
                    .to_string(),
            );
            result(true, true, "help", "none", "", lines.join("\n"))
        }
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
            let mut lines = vec![format!("[internal] Entrées dans {} :", state.cwd)];
            for entry in &state.entries {
                let kind = if entry.is_dir { "DIR " } else { "FILE" };
                lines.push(format!("  {}  {}", kind, entry.path));
            }
            result(true, true, "ls", "none", "", lines.join("\n"))
        }
        "cd" => {
            let target = if arg1.is_empty() { "/" } else { arg1 };
            if target.contains("..") && target != ".." {
                return result(
                    false,
                    true,
                    "cd",
                    "none",
                    "",
                    "[internal] Traversée multi-niveaux interdite.".to_string(),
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
            if !is_safe_rel_path(arg1) {
                return result(
                    false,
                    true,
                    "mkdir",
                    "none",
                    "",
                    "[internal] Usage : mkdir <dossier-relatif>".to_string(),
                );
            }
            result(
                true,
                true,
                "mkdir",
                "mkdir",
                arg1,
                format!("[internal] Dossier créé : '{}'", arg1),
            )
        }
        "touch" => {
            if !is_safe_rel_path(arg1) {
                return result(
                    false,
                    true,
                    "touch",
                    "none",
                    "",
                    "[internal] Usage : touch <fichier-relatif>".to_string(),
                );
            }
            result(
                true,
                true,
                "touch",
                "touch",
                arg1,
                format!("[internal] Fichier créé : '{}'", arg1),
            )
        }
        "cat" => {
            if arg1.is_empty() {
                return result(
                    false,
                    true,
                    "cat",
                    "none",
                    "",
                    "[internal] Usage : cat <fichier>".to_string(),
                );
            }
            let suffix = format!("/{}", arg1);
            match state
                .entries
                .iter()
                .find(|e| !e.is_dir && (e.path == arg1 || e.path.ends_with(&suffix)))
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
                    format!("[internal] Fichier introuvable : {}", arg1),
                ),
            }
        }
        "find" => {
            let term = arg1.to_ascii_lowercase();
            let hits: Vec<String> = state
                .entries
                .iter()
                .filter(|e| term.is_empty() || e.path.to_ascii_lowercase().contains(&term))
                .map(|e| format!("  {}", e.path))
                .collect();
            let out = if hits.is_empty() {
                format!("[internal] Aucun chemin correspondant à '{}'", term)
            } else {
                format!("[internal] Résultats :\n{}", hits.join("\n"))
            };
            result(true, true, "find", "none", "", out)
        }
        "grep" => {
            let term = arg1.to_ascii_lowercase();
            if term.is_empty() {
                return result(
                    false,
                    true,
                    "grep",
                    "none",
                    "",
                    "[internal] Usage : grep <terme>".to_string(),
                );
            }
            let hits: Vec<String> = state
                .entries
                .iter()
                .filter(|e| !e.is_dir && e.content.to_ascii_lowercase().contains(&term))
                .map(|e| format!("  {}: {}", e.path, e.content.replace('\n', " | ")))
                .collect();
            let out = if hits.is_empty() {
                format!("[internal] Aucun contenu correspondant à '{}'", term)
            } else {
                format!("[internal] Résultats :\n{}", hits.join("\n"))
            };
            result(true, true, "grep", "none", "", out)
        }
        "diff" => {
            if arg1.is_empty() || arg1 == "help" {
                return result(
                    true,
                    true,
                    "diff",
                    "none",
                    "",
                    "[internal] Usage : diff <fichier> — ouvre la comparaison checkpoint dans Workspaces."
                        .to_string(),
                );
            }
            if !state.entries.iter().any(|e| !e.is_dir && e.path == arg1) {
                return result(
                    false,
                    true,
                    "diff",
                    "none",
                    "",
                    format!("[internal] Fichier introuvable : {}", arg1),
                );
            }
            result(
                true,
                true,
                "diff",
                "open_diff",
                arg1,
                format!("[internal] Ouverture du Diff pour '{}'", arg1),
            )
        }
        "checkpoints" => match arg1 {
            "list" | "" => {
                if state.checkpoints.is_empty() {
                    result(
                        true,
                        true,
                        "checkpoints list",
                        "none",
                        "",
                        "[internal] Aucun checkpoint enregistré pour ce projet.".to_string(),
                    )
                } else {
                    let mut lines = vec!["[internal] Checkpoints :".to_string()];
                    for ck in &state.checkpoints {
                        lines.push(format!(
                            "  {}  {}  ({} o)  {}",
                            ck.id, ck.file_path, ck.size_bytes, ck.created_at_utc
                        ));
                    }
                    result(true, true, "checkpoints list", "none", "", lines.join("\n"))
                }
            }
            "restore" if !arg2.is_empty() => result(
                true,
                true,
                "checkpoints restore",
                "restore_checkpoint",
                arg2,
                format!("[internal] Demande de restauration du checkpoint '{}'", arg2),
            ),
            _ => result(
                true,
                true,
                "checkpoints help",
                "none",
                "",
                "[internal] Usage : checkpoints list | checkpoints restore <id>".to_string(),
            ),
        },
        "tasks" => {
            if arg1 == "help" {
                return result(
                    true,
                    true,
                    "tasks help",
                    "none",
                    "",
                    "[internal] Usage : tasks list | tasks ready | tasks blocked".to_string(),
                );
            }
            let filtered: Vec<&VirtualTaskSummary> = state
                .tasks
                .iter()
                .filter(|t| match arg1 {
                    "ready" => t.status == "pending" && t.blocked_by.is_empty(),
                    "blocked" => !t.blocked_by.is_empty(),
                    _ => true,
                })
                .collect();
            if filtered.is_empty() {
                result(
                    true,
                    true,
                    "tasks",
                    "none",
                    "",
                    "[internal] Aucune tâche correspondante.".to_string(),
                )
            } else {
                let mut lines = vec!["[internal] Tâches :".to_string()];
                for t in filtered {
                    let blk = if t.blocked_by.is_empty() {
                        String::new()
                    } else {
                        format!(" [bloqué: {}]", t.blocked_by.join(", "))
                    };
                    lines.push(format!(
                        "  {} [{}] ({}) {}{}",
                        t.id, t.status, t.assigned_agent, t.title, blk
                    ));
                }
                result(true, true, "tasks", "none", "", lines.join("\n"))
            }
        }
        "project" if arg1 == "info" => result(
            true,
            true,
            "project info",
            "none",
            "",
            format!(
                "[internal] Projet : {} | Branche : {} | Entrées : {} | Moteur : xenon_core v{}",
                state.project_name,
                state.branch,
                state.entries.len(),
                CORE_VERSION
            ),
        ),
        "agent" if arg1 == "status" => result(
            true,
            true,
            "agent status",
            "none",
            "",
            "[internal] Main (orchestrateur) + 7 spécialistes (Arch, Dev, Res, Dbg, Rev, Tst, Doc)"
                .to_string(),
        ),
        "git" if arg1 == "status" => result(
            true,
            true,
            "git status",
            "none",
            "",
            format!(
                "[internal] Branche '{}' (statut local indicatif — sync API dans onglet GitHub)",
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
                    "[os-blocked] '{}' ne peut pas s'exécuter dans la sandbox Xbox UWP AppContainer.",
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
                "[internal] Commande inconnue '{}'. Tapez 'help' pour voir les commandes.",
                other
            ),
        ),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_quotes_and_rejects_pipelines() {
        let args = parse_command_line("cat \"My Notes.md\"").unwrap();
        assert_eq!(args, vec!["cat", "My Notes.md"]);
        assert!(parse_command_line("ls | grep foo").is_err());
        assert!(parse_command_line("echo \"unclosed").is_err());
    }

    #[test]
    fn distinguishes_internal_and_os_blocked_commands() {
        let state = TerminalState::sample_phase1();
        let help = execute_command("help", &state);
        assert!(help.ok && help.internal);

        let rustc = execute_command("rustc --version", &state);
        assert!(!rustc.ok && !rustc.internal);
        assert!(rustc.output.contains("[os-blocked]"));

        let cat = execute_command("cat README.md", &state);
        assert!(cat.ok && cat.output.contains("RA"));

        let mk = execute_command("mkdir src/utils", &state);
        assert!(mk.ok && mk.action == "mkdir" && mk.target_path == "src/utils");

        assert!(!execute_command("touch ../bad.txt", &state).ok);
        assert!(!execute_command("touch bad:name.txt", &state).ok);
    }

    #[test]
    fn suggests_commands_and_paths() {
        let state = TerminalState::sample_phase1();
        let cmds = suggest_commands("ch", &state, 5);
        assert!(!cmds.is_empty());
        assert!(cmds.iter().any(|c| c.text.starts_with("checkpoints")));

        let files = suggest_commands("cat read", &state, 5);
        assert!(files.iter().any(|f| f.display == "README.md"));
    }

    #[test]
    fn neofetch_returns_decorative_styled_banner() {
        let state = TerminalState::sample_phase1();
        let neo = execute_command("neofetch", &state);
        assert!(neo.ok && neo.internal);
        assert_eq!(neo.action, "none");
        assert_eq!(neo.styled_lines.len(), 9);
        assert!(neo.output.contains("RA"));
        assert!(neo.output.contains(CORE_VERSION));
        assert!(neo.styled_lines[8].iter().any(|s| s.tone == "volt"));
    }
}

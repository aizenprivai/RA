//! Stateful multi-agent orchestration engine, task DAG, comms log, prompt
//! templates, custom agents, and validated Skill/Plugin manifests.

use std::collections::{BTreeMap, BTreeSet, VecDeque};

use serde::{Deserialize, Serialize};

use crate::permissions::{
    ApprovalChoice, PermissionKind, PermissionPolicy, PermissionPolicySnapshot,
};

pub const MAX_COMM_ENTRIES: usize = 200;
pub const SCHEMA_VERSION: u32 = 1;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum AgentStatus {
    Idle,
    Working,
    WaitingApproval,
    Error,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct AgentProfile {
    pub id: String,
    pub display_name: String,
    pub pill_label: String,
    pub role: String,
    pub system_prompt: String,
    pub adaptive_coordinator: bool,
    pub custom: bool,
    pub status: AgentStatus,
    pub allowed_permissions: Vec<PermissionKind>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct AgentPillSummary {
    pub id: String,
    pub pill_label: String,
    pub display_name: String,
    pub status: AgentStatus,
    pub pulsing: bool,
}

#[derive(Debug, Clone, Deserialize)]
pub struct CustomAgentRequest {
    pub id: String,
    pub display_name: String,
    pub pill_label: String,
    pub role: String,
    pub system_prompt: String,
    #[serde(default)]
    pub allowed_permissions: Vec<PermissionKind>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum TaskStatus {
    Pending,
    Running,
    WaitingApproval,
    Completed,
    Failed,
    Cancelled,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct TaskStep {
    pub title: String,
    #[serde(default = "default_step_status")]
    pub status: TaskStatus,
    #[serde(default)]
    pub logs: Vec<String>,
}

fn default_step_status() -> TaskStatus {
    TaskStatus::Pending
}

fn default_priority() -> u8 {
    1
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct TaskItem {
    pub id: String,
    pub title: String,
    #[serde(default)]
    pub description: String,
    pub assigned_agent: String,
    pub status: TaskStatus,
    #[serde(default)]
    pub depends_on: Vec<String>,
    #[serde(default = "default_priority")]
    pub priority: u8,
    #[serde(default)]
    pub created_seq: u64,
    #[serde(default)]
    pub steps: Vec<TaskStep>,
    #[serde(default)]
    pub summary: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct TaskView {
    #[serde(flatten)]
    pub task: TaskItem,
    pub blocked_by: Vec<String>,
    pub failed_dependencies: Vec<String>,
    pub is_blocked: bool,
    pub is_ready: bool,
}

#[derive(Debug, Clone, Deserialize)]
pub struct CreateTaskRequest {
    #[serde(default)]
    pub id: String,
    pub title: String,
    #[serde(default)]
    pub description: String,
    pub assigned_agent: String,
    #[serde(default)]
    pub depends_on: Vec<String>,
    #[serde(default = "default_priority")]
    pub priority: u8,
    #[serde(default)]
    pub steps: Vec<TaskStep>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct TaskGraphView {
    pub order: Vec<String>,
    pub ready: Vec<String>,
    pub blocked: Vec<String>,
    pub has_cycle: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum MessageKind {
    Handoff,
    Finding,
    ApprovalRequest,
    Decision,
    Blocker,
    Summary,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct AgentMessage {
    pub seq: u64,
    #[serde(default)]
    pub task_id: Option<String>,
    pub from_agent: String,
    pub to_agent: String,
    pub kind: MessageKind,
    pub summary: String,
    #[serde(default)]
    pub artifacts: Vec<String>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct AgentCommDigest {
    pub agent_id: String,
    pub sent: usize,
    pub received: usize,
    pub latest: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct PromptTemplate {
    pub id: String,
    pub name: String,
    pub category: String,
    #[serde(default)]
    pub target_agent: Option<String>,
    pub template: String,
    #[serde(default)]
    pub variables: Vec<String>,
    #[serde(default)]
    pub builtin: bool,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct SkillDefinition {
    pub id: String,
    pub name: String,
    pub description: String,
    pub instructions: String,
    #[serde(default)]
    pub required_permissions: Vec<PermissionKind>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct PluginManifest {
    pub id: String,
    pub name: String,
    pub version: String,
    #[serde(default)]
    pub skills: Vec<SkillDefinition>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct OrchestrationSnapshot {
    #[serde(default = "default_schema_version")]
    pub schema_version: u32,
    #[serde(default)]
    pub next_seq: u64,
    #[serde(default)]
    pub custom_agents: Vec<AgentProfile>,
    #[serde(default)]
    pub tasks: Vec<TaskItem>,
    #[serde(default)]
    pub communications: Vec<AgentMessage>,
    #[serde(default)]
    pub custom_prompt_templates: Vec<PromptTemplate>,
    #[serde(default)]
    pub permission_policy: PermissionPolicySnapshot,
    #[serde(default)]
    pub installed_plugins: Vec<PluginManifest>,
}

fn default_schema_version() -> u32 {
    SCHEMA_VERSION
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct RestoreReport {
    pub custom_agents: usize,
    pub tasks: usize,
    pub communications: usize,
    pub custom_prompt_templates: usize,
    pub plugins: usize,
    pub warnings: Vec<String>,
}

fn is_valid_id(raw: &str) -> bool {
    !raw.is_empty()
        && raw
            .chars()
            .all(|c| c.is_ascii_alphanumeric() || c == '-' || c == '_')
}

/// Validates a declarative Skill/Plugin manifest before loading it into the sandbox.
pub fn validate_plugin_manifest(manifest: &PluginManifest) -> Result<(), Vec<String>> {
    let mut errors = Vec::new();
    if !is_valid_id(manifest.id.trim()) {
        errors.push("Plugin id must use only alphanumeric characters, '-' or '_'".to_string());
    }
    if manifest.name.trim().is_empty() {
        errors.push("Plugin name cannot be empty".to_string());
    }
    if manifest.version.trim().is_empty() {
        errors.push("Plugin version cannot be empty".to_string());
    }
    for skill in &manifest.skills {
        if !is_valid_id(skill.id.trim()) {
            errors.push(format!("Invalid skill id '{}'", skill.id));
        }
        if skill.instructions.trim().is_empty() {
            errors.push(format!("Skill '{}' instructions cannot be empty", skill.id));
        }
        if skill
            .required_permissions
            .contains(&PermissionKind::CredentialAccess)
        {
            errors.push(format!(
                "Skill '{}' cannot request CredentialAccess",
                skill.id
            ));
        }
    }
    if errors.is_empty() {
        Ok(())
    } else {
        Err(errors)
    }
}

fn extract_template_vars(template: &str) -> Vec<String> {
    let mut vars = BTreeSet::new();
    let mut rest = template;
    while let Some(open) = rest.find("{{") {
        let after_open = &rest[open + 2..];
        if let Some(close) = after_open.find("}}") {
            let name = after_open[..close].trim();
            if is_valid_id(name) {
                vars.insert(name.to_string());
            }
            rest = &after_open[close + 2..];
        } else {
            break;
        }
    }
    vars.into_iter().collect()
}

fn builtin_prompts() -> Vec<PromptTemplate> {
    vec![
        PromptTemplate {
            id: "review-diff".to_string(),
            name: "Revue de diff".to_string(),
            category: "review".to_string(),
            target_agent: Some("reviewer".to_string()),
            template: "Analyse le diff de {{file}} et signale bugs, risques Xbox UWP et régressions."
                .to_string(),
            variables: vec!["file".to_string()],
            builtin: true,
        },
        PromptTemplate {
            id: "diagnose-error".to_string(),
            name: "Diagnostic d'erreur".to_string(),
            category: "debug".to_string(),
            target_agent: Some("debugger".to_string()),
            template: "Identifie la cause racine de l'erreur suivante dans {{context}} :\n{{error}}"
                .to_string(),
            variables: vec!["context".to_string(), "error".to_string()],
            builtin: true,
        },
        PromptTemplate {
            id: "uwp-safety-audit".to_string(),
            name: "Audit compatibilité Xbox UWP".to_string(),
            category: "architecture".to_string(),
            target_agent: Some("architect".to_string()),
            template: "Vérifie la compatibilité Xbox Series S UWP (.NET Native x64 / AppContainer) de {{module}}."
                .to_string(),
            variables: vec!["module".to_string()],
            builtin: true,
        },
        PromptTemplate {
            id: "write-unit-tests".to_string(),
            name: "Tests unitaires".to_string(),
            category: "testing".to_string(),
            target_agent: Some("tester".to_string()),
            template: "Propose des tests unitaires déterministes pour {{target}} (cas nominal et cas d'erreur)."
                .to_string(),
            variables: vec!["target".to_string()],
            builtin: true,
        },
        PromptTemplate {
            id: "handoff-summary".to_string(),
            name: "Résumé de transfert".to_string(),
            category: "orchestration".to_string(),
            target_agent: Some("main".to_string()),
            template: "Résume l'avancement de {{task}} en 3 points concis pour le prochain agent."
                .to_string(),
            variables: vec!["task".to_string()],
            builtin: true,
        },
    ]
}

pub struct AgentRegistry {
    agents: Vec<AgentProfile>,
}

impl AgentRegistry {
    /// Initializes the adaptive Main Agent plus all 7 specialized built-in agents.
    pub fn with_defaults() -> Self {
        let defaults = vec![
            AgentProfile {
                id: "main".to_string(),
                display_name: "Orchestrateur".to_string(),
                pill_label: "Main".to_string(),
                role: "Coordinateur adaptatif : traite les petites demandes directement et délègue les tâches complexes.".to_string(),
                system_prompt: "Coordinate XENON Studio tasks clearly, safely, and honestly.".to_string(),
                adaptive_coordinator: true,
                custom: false,
                status: AgentStatus::Idle,
                allowed_permissions: vec![PermissionKind::ReadFile],
            },
            AgentProfile {
                id: "architect".to_string(),
                display_name: "Architecte".to_string(),
                pill_label: "Arch".to_string(),
                role: "Architecture système, frontières Rust/UWP et décisions techniques.".to_string(),
                system_prompt: "Design modular, maintainable Xbox-compatible architectures.".to_string(),
                adaptive_coordinator: false,
                custom: false,
                status: AgentStatus::Idle,
                allowed_permissions: vec![PermissionKind::ReadFile],
            },
            AgentProfile {
                id: "developer".to_string(),
                display_name: "Développeur".to_string(),
                pill_label: "Dev".to_string(),
                role: "Implémentation, refactoring et évolution du code.".to_string(),
                system_prompt: "Write clean, well-tested code matching repository conventions.".to_string(),
                adaptive_coordinator: false,
                custom: false,
                status: AgentStatus::Idle,
                allowed_permissions: vec![
                    PermissionKind::ReadFile,
                    PermissionKind::ModifyFile,
                    PermissionKind::CreateFile,
                ],
            },
            AgentProfile {
                id: "research".to_string(),
                display_name: "Recherche".to_string(),
                pill_label: "Res".to_string(),
                role: "Documentation officielle API, compatibilité Xbox UWP et SDK.".to_string(),
                system_prompt: "Verify platform capabilities honestly using official documentation.".to_string(),
                adaptive_coordinator: false,
                custom: false,
                status: AgentStatus::Idle,
                allowed_permissions: vec![PermissionKind::ReadFile, PermissionKind::NetworkAccess],
            },
            AgentProfile {
                id: "debugger".to_string(),
                display_name: "Débogueur".to_string(),
                pill_label: "Dbg".to_string(),
                role: "Analyse d'erreurs, diagnostics et isolation des causes racines.".to_string(),
                system_prompt: "Diagnose failures rigorously from logs and stack traces.".to_string(),
                adaptive_coordinator: false,
                custom: false,
                status: AgentStatus::Idle,
                allowed_permissions: vec![PermissionKind::ReadFile],
            },
            AgentProfile {
                id: "reviewer".to_string(),
                display_name: "Relecteur".to_string(),
                pill_label: "Rev".to_string(),
                role: "Qualité du code, sécurité, vie privée et revue d'architecture.".to_string(),
                system_prompt: "Audit diffs for correctness, safety, and maintainability.".to_string(),
                adaptive_coordinator: false,
                custom: false,
                status: AgentStatus::Idle,
                allowed_permissions: vec![PermissionKind::ReadFile],
            },
            AgentProfile {
                id: "tester".to_string(),
                display_name: "Testeur".to_string(),
                pill_label: "Tst".to_string(),
                role: "Tests unitaires/intégration, régressions et critères de validation.".to_string(),
                system_prompt: "Write deterministic tests and report exact execution results.".to_string(),
                adaptive_coordinator: false,
                custom: false,
                status: AgentStatus::Idle,
                allowed_permissions: vec![PermissionKind::ReadFile, PermissionKind::BuildOperation],
            },
            AgentProfile {
                id: "documentation".to_string(),
                display_name: "Documentation".to_string(),
                pill_label: "Doc".to_string(),
                role: "README, CHANGELOG, ROADMAP et guides techniques.".to_string(),
                system_prompt: "Produce concise, accurate French-first documentation.".to_string(),
                adaptive_coordinator: false,
                custom: false,
                status: AgentStatus::Idle,
                allowed_permissions: vec![PermissionKind::ReadFile, PermissionKind::ModifyFile],
            },
        ];
        Self { agents: defaults }
    }

    pub fn all_agents(&self) -> &[AgentProfile] {
        &self.agents
    }

    pub fn pill_summaries(&self) -> Vec<AgentPillSummary> {
        self.agents
            .iter()
            .filter(|a| a.id != "main")
            .map(|a| AgentPillSummary {
                id: a.id.clone(),
                pill_label: a.pill_label.clone(),
                display_name: a.display_name.clone(),
                status: a.status,
                pulsing: a.status == AgentStatus::Working,
            })
            .collect()
    }

    pub fn contains(&self, id: &str) -> bool {
        self.agents.iter().any(|a| a.id == id)
    }

    pub fn create_custom_agent(&mut self, req: CustomAgentRequest) -> Result<AgentProfile, String> {
        let id = req.id.trim().to_ascii_lowercase();
        if !is_valid_id(&id) {
            return Err("Custom agent id must be alphanumeric with '-' or '_'".to_string());
        }
        if self.contains(&id) {
            return Err(format!("Agent id '{}' already exists", id));
        }
        let disp = req.display_name.trim();
        let role = req.role.trim();
        if disp.is_empty() || role.is_empty() {
            return Err("Custom agent display_name and role are required".to_string());
        }
        if req
            .allowed_permissions
            .contains(&PermissionKind::CredentialAccess)
        {
            return Err("Custom agents cannot request CredentialAccess".to_string());
        }

        let trimmed_pill = req.pill_label.trim();
        let pill_label: String = if trimmed_pill.is_empty() {
            disp.chars().take(3).collect()
        } else {
            trimmed_pill.chars().take(4).collect()
        };

        let profile = AgentProfile {
            id,
            display_name: disp.to_string(),
            pill_label,
            role: role.to_string(),
            system_prompt: req.system_prompt.trim().to_string(),
            adaptive_coordinator: false,
            custom: true,
            status: AgentStatus::Idle,
            allowed_permissions: req.allowed_permissions,
        };
        self.agents.push(profile.clone());
        Ok(profile)
    }
}

/// Stateful coordinator owning agents, task DAG, comms log, prompt templates,
/// plugins, and permission policy. Serializes cleanly via `snapshot`/`restore`.
pub struct OrchestrationEngine {
    pub registry: AgentRegistry,
    pub tasks: Vec<TaskItem>,
    pub communications: Vec<AgentMessage>,
    pub prompts: Vec<PromptTemplate>,
    pub permissions: PermissionPolicy,
    pub installed_plugins: Vec<PluginManifest>,
    next_seq: u64,
}

impl Default for OrchestrationEngine {
    fn default() -> Self {
        Self::new()
    }
}

impl OrchestrationEngine {
    pub fn new() -> Self {
        Self {
            registry: AgentRegistry::with_defaults(),
            tasks: Vec::new(),
            communications: Vec::new(),
            prompts: builtin_prompts(),
            permissions: PermissionPolicy::new(),
            installed_plugins: Vec::new(),
            next_seq: 1,
        }
    }

    fn alloc_seq(&mut self) -> u64 {
        let s = self.next_seq;
        self.next_seq = self.next_seq.saturating_add(1);
        s
    }

    fn sync_agent_statuses(&mut self) {
        for agent in &mut self.registry.agents {
            let mut has_waiting = false;
            let mut has_running = false;
            let mut has_error = false;
            for task in &self.tasks {
                if task.assigned_agent == agent.id {
                    match task.status {
                        TaskStatus::WaitingApproval => has_waiting = true,
                        TaskStatus::Running => has_running = true,
                        TaskStatus::Failed => has_error = true,
                        _ => {}
                    }
                }
            }
            agent.status = if has_waiting {
                AgentStatus::WaitingApproval
            } else if has_running {
                AgentStatus::Working
            } else if has_error {
                AgentStatus::Error
            } else {
                AgentStatus::Idle
            };
        }
    }

    pub fn delete_custom_agent(&mut self, id: &str) -> Result<(), String> {
        let clean = id.trim().to_ascii_lowercase();
        let pos = self
            .registry
            .agents
            .iter()
            .position(|a| a.id == clean)
            .ok_or_else(|| format!("Agent '{}' not found", clean))?;
        if !self.registry.agents[pos].custom {
            return Err("Cannot delete built-in agent".to_string());
        }
        let busy = self
            .tasks
            .iter()
            .any(|t| t.assigned_agent == clean && t.status == TaskStatus::Running);
        if busy {
            return Err(format!("Agent '{}' has running tasks", clean));
        }
        self.registry.agents.remove(pos);
        Ok(())
    }

    fn build_task_view(&self, task: &TaskItem) -> TaskView {
        let status_map: BTreeMap<&str, TaskStatus> = self
            .tasks
            .iter()
            .map(|t| (t.id.as_str(), t.status))
            .collect();
        let mut blocked_by = Vec::new();
        let mut failed_deps = Vec::new();
        for dep in &task.depends_on {
            match status_map.get(dep.as_str()).copied() {
                Some(TaskStatus::Completed) => {}
                Some(TaskStatus::Failed) | Some(TaskStatus::Cancelled) => {
                    blocked_by.push(dep.clone());
                    failed_deps.push(dep.clone());
                }
                _ => blocked_by.push(dep.clone()),
            }
        }
        let is_blocked = !blocked_by.is_empty();
        let is_ready = task.status == TaskStatus::Pending && !is_blocked;
        TaskView {
            task: task.clone(),
            blocked_by,
            failed_dependencies: failed_deps,
            is_blocked,
            is_ready,
        }
    }

    fn detect_cycle(tasks: &[TaskItem]) -> Option<Vec<String>> {
        let adj: BTreeMap<&str, Vec<&str>> = tasks
            .iter()
            .map(|t| {
                (
                    t.id.as_str(),
                    t.depends_on.iter().map(String::as_str).collect(),
                )
            })
            .collect();
        let mut color: BTreeMap<&str, u8> = BTreeMap::new(); // 0=white,1=gray,2=black
        let mut stack: Vec<String> = Vec::new();

        fn dfs<'a>(
            node: &'a str,
            adj: &BTreeMap<&'a str, Vec<&'a str>>,
            color: &mut BTreeMap<&'a str, u8>,
            stack: &mut Vec<String>,
        ) -> Option<Vec<String>> {
            color.insert(node, 1);
            stack.push(node.to_string());
            if let Some(deps) = adj.get(node) {
                for dep in deps {
                    match color.get(dep).copied().unwrap_or(0) {
                        1 => {
                            let mut cycle = stack.clone();
                            cycle.push((*dep).to_string());
                            return Some(cycle);
                        }
                        0 => {
                            if let Some(c) = dfs(dep, adj, color, stack) {
                                return Some(c);
                            }
                        }
                        _ => {}
                    }
                }
            }
            stack.pop();
            color.insert(node, 2);
            None
        }

        for t in tasks {
            if color.get(t.id.as_str()).copied().unwrap_or(0) == 0 {
                if let Some(c) = dfs(t.id.as_str(), &adj, &mut color, &mut stack) {
                    return Some(c);
                }
            }
        }
        None
    }

    pub fn create_task(&mut self, req: CreateTaskRequest) -> Result<TaskView, String> {
        let title = req.title.trim();
        if title.is_empty() {
            return Err("Task title cannot be empty".to_string());
        }
        let agent = req.assigned_agent.trim().to_ascii_lowercase();
        if !self.registry.contains(&agent) {
            return Err(format!("Assigned agent '{}' does not exist", agent));
        }

        let seq = self.alloc_seq();
        let id = if req.id.trim().is_empty() {
            format!("task-{}", seq)
        } else {
            req.id.trim().to_string()
        };
        if !is_valid_id(&id) {
            return Err("Task id must be alphanumeric with '-' or '_'".to_string());
        }
        if self.tasks.iter().any(|t| t.id == id) {
            return Err(format!("Task id '{}' already exists", id));
        }
        for dep in &req.depends_on {
            if dep == &id {
                return Err(format!("Task '{}' cannot depend on itself", id));
            }
            if !self.tasks.iter().any(|t| t.id == *dep) {
                return Err(format!("Dependency task '{}' does not exist", dep));
            }
        }

        let item = TaskItem {
            id,
            title: title.to_string(),
            description: req.description.trim().to_string(),
            assigned_agent: agent,
            status: TaskStatus::Pending,
            depends_on: req.depends_on,
            priority: req.priority.min(3),
            created_seq: seq,
            steps: req.steps,
            summary: String::new(),
        };
        self.tasks.push(item.clone());
        if let Some(cycle) = Self::detect_cycle(&self.tasks) {
            self.tasks.pop();
            return Err(format!("Dependency cycle detected: {}", cycle.join(" -> ")));
        }
        self.sync_agent_statuses();
        Ok(self.build_task_view(&item))
    }

    pub fn list_tasks(
        &self,
        agent_filter: Option<&str>,
        status_filter: Option<TaskStatus>,
    ) -> Vec<TaskView> {
        self.tasks
            .iter()
            .filter(|t| agent_filter.map(|a| t.assigned_agent == a).unwrap_or(true))
            .filter(|t| status_filter.map(|s| t.status == s).unwrap_or(true))
            .map(|t| self.build_task_view(t))
            .collect()
    }

    pub fn transition_task(
        &mut self,
        id: &str,
        next: TaskStatus,
        note: Option<&str>,
        step_index: Option<usize>,
        summary: Option<&str>,
    ) -> Result<TaskView, String> {
        let idx = self
            .tasks
            .iter()
            .position(|t| t.id == id)
            .ok_or_else(|| format!("Task '{}' not found", id))?;

        let current_view = self.build_task_view(&self.tasks[idx]);
        let current = current_view.task.status;

        let allowed = matches!(
            (current, next),
            (TaskStatus::Pending, TaskStatus::Running)
                | (TaskStatus::Pending, TaskStatus::Cancelled)
                | (TaskStatus::Running, TaskStatus::WaitingApproval)
                | (TaskStatus::Running, TaskStatus::Completed)
                | (TaskStatus::Running, TaskStatus::Failed)
                | (TaskStatus::Running, TaskStatus::Cancelled)
                | (TaskStatus::WaitingApproval, TaskStatus::Running)
                | (TaskStatus::WaitingApproval, TaskStatus::Failed)
                | (TaskStatus::WaitingApproval, TaskStatus::Cancelled)
                | (TaskStatus::Failed, TaskStatus::Pending)
                | (TaskStatus::Cancelled, TaskStatus::Pending)
        );
        if !allowed {
            return Err(format!(
                "Invalid task transition from {:?} to {:?}",
                current, next
            ));
        }
        if current == TaskStatus::Pending && next == TaskStatus::Running && current_view.is_blocked
        {
            return Err(format!(
                "Task blocked by: {}",
                current_view.blocked_by.join(", ")
            ));
        }

        let task = &mut self.tasks[idx];
        task.status = next;
        if let Some(s) = summary {
            if !s.trim().is_empty() {
                task.summary = s.trim().to_string();
            }
        }
        if let (Some(si), Some(log_note)) = (step_index, note) {
            if let Some(step) = task.steps.get_mut(si) {
                step.status = next;
                if !log_note.trim().is_empty() {
                    step.logs.push(log_note.trim().to_string());
                }
            }
        }
        let cloned = task.clone();
        self.sync_agent_statuses();
        Ok(self.build_task_view(&cloned))
    }

    pub fn task_graph(&self) -> TaskGraphView {
        let mut indegree: BTreeMap<&str, usize> = BTreeMap::new();
        let mut dependents: BTreeMap<&str, Vec<&str>> = BTreeMap::new();
        for t in &self.tasks {
            indegree.entry(t.id.as_str()).or_insert(0);
            for dep in &t.depends_on {
                *indegree.entry(t.id.as_str()).or_insert(0) += 1;
                dependents
                    .entry(dep.as_str())
                    .or_default()
                    .push(t.id.as_str());
            }
        }

        let mut queue: VecDeque<&str> = indegree
            .iter()
            .filter(|(_, deg)| **deg == 0)
            .map(|(id, _)| *id)
            .collect();
        let mut order = Vec::new();
        while let Some(node) = queue.pop_front() {
            order.push(node.to_string());
            if let Some(children) = dependents.get(node) {
                for child in children {
                    if let Some(deg) = indegree.get_mut(child) {
                        *deg = deg.saturating_sub(1);
                        if *deg == 0 {
                            queue.push_back(child);
                        }
                    }
                }
            }
        }

        let has_cycle = order.len() != self.tasks.len();
        let mut ready = Vec::new();
        let mut blocked = Vec::new();
        for t in &self.tasks {
            let v = self.build_task_view(t);
            if v.is_ready {
                ready.push(t.id.clone());
            } else if v.is_blocked && t.status == TaskStatus::Pending {
                blocked.push(t.id.clone());
            }
        }

        TaskGraphView {
            order,
            ready,
            blocked,
            has_cycle,
        }
    }

    pub fn post_message(
        &mut self,
        task_id: Option<String>,
        from_agent: &str,
        to_agent: &str,
        kind: MessageKind,
        summary: &str,
        artifacts: Vec<String>,
    ) -> Result<AgentMessage, String> {
        if summary.trim().is_empty() {
            return Err("Message summary cannot be empty".to_string());
        }
        let seq = self.alloc_seq();
        let msg = AgentMessage {
            seq,
            task_id,
            from_agent: from_agent.trim().to_ascii_lowercase(),
            to_agent: to_agent.trim().to_ascii_lowercase(),
            kind,
            summary: summary.trim().to_string(),
            artifacts,
        };
        self.communications.push(msg.clone());
        if self.communications.len() > MAX_COMM_ENTRIES {
            let overflow = self.communications.len() - MAX_COMM_ENTRIES;
            self.communications.drain(0..overflow);
        }
        Ok(msg)
    }

    pub fn comms_summary(
        &self,
        task_filter: Option<&str>,
        limit: usize,
    ) -> (Vec<AgentMessage>, Vec<AgentCommDigest>) {
        let filtered: Vec<AgentMessage> = self
            .communications
            .iter()
            .filter(|m| {
                task_filter
                    .map(|tf| m.task_id.as_deref() == Some(tf))
                    .unwrap_or(true)
            })
            .cloned()
            .collect();
        let cap = limit.min(MAX_COMM_ENTRIES);
        let skip = filtered.len().saturating_sub(cap);
        let recent = filtered[skip..].to_vec();

        let mut digest_map: BTreeMap<String, AgentCommDigest> = BTreeMap::new();
        for m in &filtered {
            let from_entry =
                digest_map
                    .entry(m.from_agent.clone())
                    .or_insert_with(|| AgentCommDigest {
                        agent_id: m.from_agent.clone(),
                        sent: 0,
                        received: 0,
                        latest: String::new(),
                    });
            from_entry.sent += 1;
            from_entry.latest = m.summary.clone();

            let to_entry =
                digest_map
                    .entry(m.to_agent.clone())
                    .or_insert_with(|| AgentCommDigest {
                        agent_id: m.to_agent.clone(),
                        sent: 0,
                        received: 0,
                        latest: String::new(),
                    });
            to_entry.received += 1;
        }
        (recent, digest_map.into_values().collect())
    }

    pub fn list_prompts(&self, category: Option<&str>) -> Vec<PromptTemplate> {
        self.prompts
            .iter()
            .filter(|p| {
                category
                    .map(|c| p.category.eq_ignore_ascii_case(c))
                    .unwrap_or(true)
            })
            .cloned()
            .collect()
    }

    pub fn upsert_prompt(&mut self, mut tpl: PromptTemplate) -> Result<PromptTemplate, String> {
        tpl.id = tpl.id.trim().to_ascii_lowercase();
        if !is_valid_id(&tpl.id) || tpl.name.trim().is_empty() || tpl.template.trim().is_empty() {
            return Err("Prompt template requires valid id, name, and template text".to_string());
        }
        if self.prompts.iter().any(|p| p.id == tpl.id && p.builtin) {
            return Err("Cannot overwrite built-in prompt template".to_string());
        }
        tpl.builtin = false;
        tpl.variables = extract_template_vars(&tpl.template);
        if let Some(existing) = self.prompts.iter_mut().find(|p| p.id == tpl.id) {
            *existing = tpl.clone();
        } else {
            self.prompts.push(tpl.clone());
        }
        Ok(tpl)
    }

    pub fn delete_prompt(&mut self, id: &str) -> Result<(), String> {
        let pos = self
            .prompts
            .iter()
            .position(|p| p.id == id)
            .ok_or_else(|| format!("Prompt template '{}' not found", id))?;
        if self.prompts[pos].builtin {
            return Err("Cannot delete built-in prompt template".to_string());
        }
        self.prompts.remove(pos);
        Ok(())
    }

    pub fn render_prompt(
        &self,
        id: &str,
        variables: &BTreeMap<String, String>,
    ) -> Result<(String, Vec<String>), String> {
        let tpl = self
            .prompts
            .iter()
            .find(|p| p.id == id)
            .ok_or_else(|| format!("Prompt template '{}' not found", id))?;
        let mut rendered = tpl.template.clone();
        let mut missing = Vec::new();
        for var in &tpl.variables {
            let token = format!("{{{{{}}}}}", var);
            if let Some(val) = variables.get(var) {
                rendered = rendered.replace(&token, val);
            } else {
                missing.push(var.clone());
            }
        }
        Ok((rendered, missing))
    }

    pub fn record_permission(&mut self, kind: PermissionKind, choice: ApprovalChoice) {
        self.permissions.record_user_choice(kind, choice);
    }

    pub fn snapshot(&self) -> OrchestrationSnapshot {
        OrchestrationSnapshot {
            schema_version: SCHEMA_VERSION,
            next_seq: self.next_seq,
            custom_agents: self
                .registry
                .agents
                .iter()
                .filter(|a| a.custom)
                .cloned()
                .collect(),
            tasks: self.tasks.clone(),
            communications: self.communications.clone(),
            custom_prompt_templates: self
                .prompts
                .iter()
                .filter(|p| !p.builtin)
                .cloned()
                .collect(),
            permission_policy: self.permissions.snapshot(),
            installed_plugins: self.installed_plugins.clone(),
        }
    }

    pub fn restore(&mut self, snap: OrchestrationSnapshot) -> RestoreReport {
        let mut warnings = Vec::new();
        let mut fresh = Self::new();
        fresh.next_seq = snap.next_seq.max(1);

        // 1. Re-validate custom agents
        let mut restored_agents = 0usize;
        for agent in snap.custom_agents {
            let req = CustomAgentRequest {
                id: agent.id,
                display_name: agent.display_name,
                pill_label: agent.pill_label,
                role: agent.role,
                system_prompt: agent.system_prompt,
                allowed_permissions: agent.allowed_permissions,
            };
            match fresh.registry.create_custom_agent(req) {
                Ok(_) => restored_agents += 1,
                Err(e) => warnings.push(format!("Skipped custom agent: {}", e)),
            }
        }

        // 2. Re-validate plugins
        let mut restored_plugins = 0usize;
        for plugin in snap.installed_plugins {
            match validate_plugin_manifest(&plugin) {
                Ok(()) => {
                    fresh.installed_plugins.push(plugin);
                    restored_plugins += 1;
                }
                Err(errs) => warnings.push(format!("Skipped plugin: {}", errs.join("; "))),
            }
        }

        // 3. Restore permissions (always strips CredentialAccess)
        fresh.permissions.restore(&snap.permission_policy);

        // 4. Restore tasks (reject cycles safely)
        let mut restored_tasks = 0usize;
        if Self::detect_cycle(&snap.tasks).is_some() {
            warnings.push("Skipped task list due to detected dependency cycle.".to_string());
        } else {
            for t in snap.tasks {
                fresh.tasks.push(t);
                restored_tasks += 1;
            }
        }

        // 5. Restore communications (bounded)
        let skip_comm = snap.communications.len().saturating_sub(MAX_COMM_ENTRIES);
        fresh.communications = snap.communications[skip_comm..].to_vec();

        // 6. Restore custom prompt templates
        let mut restored_prompts = 0usize;
        for tpl in snap.custom_prompt_templates {
            match fresh.upsert_prompt(tpl) {
                Ok(_) => restored_prompts += 1,
                Err(e) => warnings.push(format!("Skipped prompt: {}", e)),
            }
        }

        fresh.sync_agent_statuses();
        let report = RestoreReport {
            custom_agents: restored_agents,
            tasks: restored_tasks,
            communications: fresh.communications.len(),
            custom_prompt_templates: restored_prompts,
            plugins: restored_plugins,
            warnings,
        };
        *self = fresh;
        report
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn creates_custom_agent_and_rejects_credential_access() {
        let mut reg = AgentRegistry::with_defaults();
        assert_eq!(reg.all_agents().len(), 8);

        let denied = reg.create_custom_agent(CustomAgentRequest {
            id: "bad-agent".to_string(),
            display_name: "Bad".to_string(),
            pill_label: "Bad".to_string(),
            role: "Should fail".to_string(),
            system_prompt: "test".to_string(),
            allowed_permissions: vec![PermissionKind::CredentialAccess],
        });
        assert!(denied.is_err());

        let created = reg.create_custom_agent(CustomAgentRequest {
            id: "perf-auditor".to_string(),
            display_name: "Perf Auditor".to_string(),
            pill_label: "Perf".to_string(),
            role: "Memory & frame pacing checks".to_string(),
            system_prompt: "Optimize for Xbox Series S.".to_string(),
            allowed_permissions: vec![PermissionKind::ReadFile],
        });
        assert!(created.is_ok());
        assert_eq!(reg.all_agents().len(), 9);
    }

    #[test]
    fn enforces_task_dependencies_and_topological_order() {
        let mut eng = OrchestrationEngine::new();
        let t1 = eng
            .create_task(CreateTaskRequest {
                id: "design".to_string(),
                title: "Design".to_string(),
                description: String::new(),
                assigned_agent: "architect".to_string(),
                depends_on: vec![],
                priority: 2,
                steps: vec![],
            })
            .unwrap();
        assert!(t1.is_ready);

        let t2 = eng
            .create_task(CreateTaskRequest {
                id: "build".to_string(),
                title: "Build".to_string(),
                description: String::new(),
                assigned_agent: "developer".to_string(),
                depends_on: vec!["design".to_string()],
                priority: 1,
                steps: vec![],
            })
            .unwrap();
        assert!(t2.is_blocked);
        assert!(eng
            .transition_task("build", TaskStatus::Running, None, None, None)
            .is_err());

        eng.transition_task("design", TaskStatus::Running, None, None, None)
            .unwrap();
        eng.transition_task("design", TaskStatus::Completed, None, None, None)
            .unwrap();
        let graph = eng.task_graph();
        assert!(!graph.has_cycle);
        assert_eq!(graph.order, vec!["design", "build"]);
        assert_eq!(graph.ready, vec!["build"]);
    }

    #[test]
    fn validates_plugin_manifest_including_backslash() {
        let bad = PluginManifest {
            id: "bad\\plugin".to_string(),
            name: String::new(),
            version: String::new(),
            skills: vec![SkillDefinition {
                id: "bad:id".to_string(),
                name: "x".to_string(),
                description: String::new(),
                instructions: String::new(),
                required_permissions: vec![PermissionKind::CredentialAccess],
            }],
        };
        let errs = validate_plugin_manifest(&bad).unwrap_err();
        assert!(errs.len() >= 5);
    }

    #[test]
    fn snapshot_roundtrip_and_prompt_rendering() {
        let mut eng = OrchestrationEngine::new();
        eng.registry
            .create_custom_agent(CustomAgentRequest {
                id: "shader".to_string(),
                display_name: "Shader".to_string(),
                pill_label: "Shd".to_string(),
                role: "HLSL".to_string(),
                system_prompt: "Check".to_string(),
                allowed_permissions: vec![PermissionKind::ReadFile],
            })
            .unwrap();
        let mut vars = BTreeMap::new();
        vars.insert("file".to_string(), "src/lib.rs".to_string());
        let (rendered, missing) = eng.render_prompt("review-diff", &vars).unwrap();
        assert!(rendered.contains("src/lib.rs"));
        assert!(missing.is_empty());

        let snap = eng.snapshot();
        let mut eng2 = OrchestrationEngine::new();
        let report = eng2.restore(snap);
        assert_eq!(report.custom_agents, 1);
        assert!(eng2.registry.contains("shader"));
    }
}

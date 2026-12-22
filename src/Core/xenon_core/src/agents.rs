//! Multi-agent orchestration registry, custom agents, skills/plugins, and task timelines.

use serde::{Deserialize, Serialize};

use crate::permissions::PermissionKind;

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
    pub status: TaskStatus,
    pub logs: Vec<String>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct TaskItem {
    pub id: String,
    pub title: String,
    pub assigned_agent: String,
    pub status: TaskStatus,
    pub steps: Vec<TaskStep>,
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

/// Validates a declarative Skill/Plugin manifest before loading it into the sandbox.
pub fn validate_plugin_manifest(manifest: &PluginManifest) -> Result<(), Vec<String>> {
    let mut errors = Vec::new();
    if manifest.id.trim().is_empty() || manifest.id.contains("..") || manifest.id.contains('/') {
        errors.push("Invalid plugin id".to_string());
    }
    if manifest.name.trim().is_empty() {
        errors.push("Plugin name cannot be empty".to_string());
    }
    if manifest.version.trim().is_empty() {
        errors.push("Plugin version cannot be empty".to_string());
    }
    for skill in &manifest.skills {
        if skill.id.trim().is_empty() {
            errors.push("Skill id cannot be empty".to_string());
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

pub struct AgentRegistry {
    agents: Vec<AgentProfile>,
}

impl AgentRegistry {
    /// Initializes the adaptive Main Agent plus all 7 specialized built-in agents.
    pub fn with_defaults() -> Self {
        let defaults = vec![
            AgentProfile {
                id: "main".to_string(),
                display_name: "Main Agent".to_string(),
                pill_label: "Main".to_string(),
                role: "Adaptive coordinator: handles small edits directly and orchestrates complex tasks across specialists.".to_string(),
                system_prompt: "Coordinate XENON Studio tasks clearly, safely, and honestly.".to_string(),
                adaptive_coordinator: true,
                custom: false,
                status: AgentStatus::Idle,
                allowed_permissions: vec![PermissionKind::ReadFile],
            },
            AgentProfile {
                id: "architect".to_string(),
                display_name: "Architect".to_string(),
                pill_label: "Arch".to_string(),
                role: "System design, UWP/Rust boundaries, and technical decisions.".to_string(),
                system_prompt: "Design modular, maintainable Xbox-compatible architectures.".to_string(),
                adaptive_coordinator: false,
                custom: false,
                status: AgentStatus::Idle,
                allowed_permissions: vec![PermissionKind::ReadFile],
            },
            AgentProfile {
                id: "developer".to_string(),
                display_name: "Developer".to_string(),
                pill_label: "Dev".to_string(),
                role: "Implementation, refactoring, and clean feature development.".to_string(),
                system_prompt: "Write clean, well-tested code matching repository conventions.".to_string(),
                adaptive_coordinator: false,
                custom: false,
                status: AgentStatus::Idle,
                allowed_permissions: vec![PermissionKind::ReadFile, PermissionKind::ModifyFile, PermissionKind::CreateFile],
            },
            AgentProfile {
                id: "research".to_string(),
                display_name: "Research".to_string(),
                pill_label: "Res".to_string(),
                role: "Official API documentation, Xbox UWP compatibility, and SDK research.".to_string(),
                system_prompt: "Verify platform capabilities honestly using official documentation.".to_string(),
                adaptive_coordinator: false,
                custom: false,
                status: AgentStatus::Idle,
                allowed_permissions: vec![PermissionKind::ReadFile, PermissionKind::NetworkAccess],
            },
            AgentProfile {
                id: "debugger".to_string(),
                display_name: "Debugger".to_string(),
                pill_label: "Dbg".to_string(),
                role: "Error analysis, crash diagnostics, and root-cause isolation.".to_string(),
                system_prompt: "Diagnose failures rigorously from logs and stack traces.".to_string(),
                adaptive_coordinator: false,
                custom: false,
                status: AgentStatus::Idle,
                allowed_permissions: vec![PermissionKind::ReadFile],
            },
            AgentProfile {
                id: "reviewer".to_string(),
                display_name: "Reviewer".to_string(),
                pill_label: "Rev".to_string(),
                role: "Code quality, security, privacy, and architecture review.".to_string(),
                system_prompt: "Audit diffs for correctness, safety, and maintainability.".to_string(),
                adaptive_coordinator: false,
                custom: false,
                status: AgentStatus::Idle,
                allowed_permissions: vec![PermissionKind::ReadFile],
            },
            AgentProfile {
                id: "tester".to_string(),
                display_name: "Tester".to_string(),
                pill_label: "Tst".to_string(),
                role: "Unit/integration testing, regressions, and verification criteria.".to_string(),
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
                role: "README, CHANGELOG, ROADMAP, and technical guides.".to_string(),
                system_prompt: "Produce concise, accurate bilingual-ready documentation.".to_string(),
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

    /// Registers a new custom agent (e.g., created dynamically when requested via AI).
    pub fn create_custom_agent(&mut self, req: CustomAgentRequest) -> Result<AgentProfile, String> {
        let id = req.id.trim().to_ascii_lowercase();
        if id.is_empty()
            || !id
                .chars()
                .all(|c| c.is_ascii_alphanumeric() || c == '-' || c == '_')
        {
            return Err("Custom agent id must be alphanumeric with '-' or '_'".to_string());
        }
        if self.agents.iter().any(|a| a.id == id) {
            return Err(format!("Agent id '{}' already exists", id));
        }
        if req.display_name.trim().is_empty() || req.role.trim().is_empty() {
            return Err("Custom agent display_name and role are required".to_string());
        }
        if req
            .allowed_permissions
            .contains(&PermissionKind::CredentialAccess)
        {
            return Err("Custom agents cannot request CredentialAccess".to_string());
        }

        let pill_label = if req.pill_label.trim().is_empty() {
            req.display_name.chars().take(3).collect()
        } else {
            req.pill_label.chars().take(4).collect()
        };

        let profile = AgentProfile {
            id,
            display_name: req.display_name.trim().to_string(),
            pill_label,
            role: req.role.trim().to_string(),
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
    fn validates_plugin_manifest_rules() {
        let ok_manifest = PluginManifest {
            id: "xenon-rust-helpers".to_string(),
            name: "Rust Helpers".to_string(),
            version: "1.0.0".to_string(),
            skills: vec![SkillDefinition {
                id: "clippy-guide".to_string(),
                name: "Clippy Guide".to_string(),
                description: "Explain Clippy lints".to_string(),
                instructions: "Suggest minimal idiomatic Rust fixes.".to_string(),
                required_permissions: vec![PermissionKind::ReadFile],
            }],
        };
        assert!(validate_plugin_manifest(&ok_manifest).is_ok());

        let bad_manifest = PluginManifest {
            id: "../escape".to_string(),
            name: "".to_string(),
            version: "".to_string(),
            skills: vec![SkillDefinition {
                id: "steal".to_string(),
                name: "Steal".to_string(),
                description: "".to_string(),
                instructions: "bad".to_string(),
                required_permissions: vec![PermissionKind::CredentialAccess],
            }],
        };
        let errs = validate_plugin_manifest(&bad_manifest).unwrap_err();
        assert!(errs.len() >= 4);
    }
}

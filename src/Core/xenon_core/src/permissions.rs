//! Granular permission policy engine & audit log for autonomous agents.

use std::collections::HashSet;

use serde::{Deserialize, Serialize};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum PermissionKind {
    ReadFile,
    ModifyFile,
    CreateFile,
    DeleteFile,
    NetworkAccess,
    GitOperation,
    BuildOperation,
    DeployOperation,
    CredentialAccess,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum ApprovalChoice {
    AllowOnce,
    AllowSession,
    Deny,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Decision {
    Allow,
    RequireApproval,
    Deny,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct AuditEntry {
    pub kind: PermissionKind,
    pub target: String,
    pub decision: Decision,
}

#[derive(Debug, Default)]
pub struct PermissionPolicy {
    session_allows: HashSet<PermissionKind>,
    hard_denies: HashSet<PermissionKind>,
    audit_log: Vec<AuditEntry>,
}

impl PermissionPolicy {
    pub fn new() -> Self {
        Self::default()
    }

    /// Evaluates whether `kind` on `target` may execute automatically.
    ///
    /// Credential access is always denied unless explicitly overridden at runtime
    /// by a user confirmation; destructive or external operations always require approval.
    pub fn evaluate(&mut self, kind: PermissionKind, target: &str) -> Decision {
        let decision = if self.hard_denies.contains(&kind) {
            Decision::Deny
        } else if kind == PermissionKind::CredentialAccess {
            Decision::Deny
        } else if self.session_allows.contains(&kind) {
            Decision::Allow
        } else {
            match kind {
                PermissionKind::ReadFile => Decision::Allow,
                PermissionKind::ModifyFile
                | PermissionKind::CreateFile
                | PermissionKind::DeleteFile
                | PermissionKind::NetworkAccess
                | PermissionKind::GitOperation
                | PermissionKind::BuildOperation
                | PermissionKind::DeployOperation => Decision::RequireApproval,
                PermissionKind::CredentialAccess => Decision::Deny,
            }
        };

        self.audit_log.push(AuditEntry {
            kind,
            target: target.to_string(),
            decision,
        });
        decision
    }

    /// Records the user's explicit choice from the Xenon Cockpit approval modal.
    pub fn record_user_choice(&mut self, kind: PermissionKind, choice: ApprovalChoice) {
        match choice {
            ApprovalChoice::AllowOnce => {}
            ApprovalChoice::AllowSession => {
                if kind != PermissionKind::CredentialAccess {
                    self.session_allows.insert(kind);
                    self.hard_denies.remove(&kind);
                }
            }
            ApprovalChoice::Deny => {
                self.session_allows.remove(&kind);
                self.hard_denies.insert(kind);
            }
        }
    }

    pub fn audit_log(&self) -> &[AuditEntry] {
        &self.audit_log
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn enforces_safe_defaults_and_session_grants() {
        let mut policy = PermissionPolicy::new();
        assert_eq!(
            policy.evaluate(PermissionKind::ReadFile, "README.md"),
            Decision::Allow
        );
        assert_eq!(
            policy.evaluate(PermissionKind::ModifyFile, "src/lib.rs"),
            Decision::RequireApproval
        );
        assert_eq!(
            policy.evaluate(PermissionKind::CredentialAccess, "gemini_key"),
            Decision::Deny
        );

        policy.record_user_choice(PermissionKind::ModifyFile, ApprovalChoice::AllowSession);
        assert_eq!(
            policy.evaluate(PermissionKind::ModifyFile, "src/lib.rs"),
            Decision::Allow
        );

        // Even session grant must not expose raw credentials to agents.
        policy.record_user_choice(
            PermissionKind::CredentialAccess,
            ApprovalChoice::AllowSession,
        );
        assert_eq!(
            policy.evaluate(PermissionKind::CredentialAccess, "gemini_key"),
            Decision::Deny
        );
        assert_eq!(policy.audit_log().len(), 5);
    }
}

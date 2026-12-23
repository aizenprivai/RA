//! Granular permission policy engine & bounded persistent audit log.

use std::collections::BTreeSet;

use serde::{Deserialize, Serialize};

pub const MAX_AUDIT_ENTRIES: usize = 500;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, PartialOrd, Ord, Serialize, Deserialize)]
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
    Reset,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum PermissionPosture {
    Ask,
    Session,
    #[serde(alias = "readonly")]
    ReadOnly,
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

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct PermissionPolicySnapshot {
    #[serde(default)]
    pub session_allows: Vec<PermissionKind>,
    #[serde(default)]
    pub hard_denies: Vec<PermissionKind>,
    #[serde(default)]
    pub audit_log: Vec<AuditEntry>,
}

#[derive(Debug, Default)]
pub struct PermissionPolicy {
    session_allows: BTreeSet<PermissionKind>,
    hard_denies: BTreeSet<PermissionKind>,
    audit_log: Vec<AuditEntry>,
}

impl PermissionPolicy {
    pub fn new() -> Self {
        Self::default()
    }

    /// Evaluates whether `kind` on `target` may execute automatically.
    ///
    /// Credential access is always denied to agents; destructive or external
    /// operations always require explicit approval unless granted for the session.
    pub fn evaluate(&mut self, kind: PermissionKind, target: &str) -> Decision {
        let blocked = self.hard_denies.contains(&kind) || kind == PermissionKind::CredentialAccess;
        let decision = if blocked {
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
        if self.audit_log.len() > MAX_AUDIT_ENTRIES {
            let overflow = self.audit_log.len() - MAX_AUDIT_ENTRIES;
            self.audit_log.drain(0..overflow);
        }
        decision
    }

    /// Records the user's explicit choice from the approval dialog.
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
            ApprovalChoice::Reset => {
                self.session_allows.remove(&kind);
                self.hard_denies.remove(&kind);
            }
        }
    }

    /// Resets a single permission kind back to its safe default policy.
    pub fn reset_kind(&mut self, kind: PermissionKind) {
        self.session_allows.remove(&kind);
        self.hard_denies.remove(&kind);
    }

    /// Resets all session overrides and hard denies back to safe defaults.
    pub fn reset_all(&mut self) {
        self.session_allows.clear();
        self.hard_denies.clear();
    }

    /// Applies one of the three high-level RA permission postures cleanly.
    ///
    /// - `Ask`: safe default (`ReadFile` allowed, mutating/external ops require approval,
    ///   `CredentialAccess` always denied).
    /// - `Session`: allows safe workspace writes (`ModifyFile`, `CreateFile`) for the session,
    ///   while keeping destructive (`DeleteFile`) and external (`GitOperation`, `BuildOperation`,
    ///   `DeployOperation`, `NetworkAccess`) operations gated by explicit approval.
    /// - `ReadOnly`: hard-denies all mutating and external operations; only `ReadFile` is allowed.
    pub fn apply_posture(&mut self, posture: PermissionPosture) {
        self.session_allows.clear();
        self.hard_denies.clear();

        match posture {
            PermissionPosture::Ask => {}
            PermissionPosture::Session => {
                self.session_allows.insert(PermissionKind::ModifyFile);
                self.session_allows.insert(PermissionKind::CreateFile);
            }
            PermissionPosture::ReadOnly => {
                self.hard_denies.insert(PermissionKind::ModifyFile);
                self.hard_denies.insert(PermissionKind::CreateFile);
                self.hard_denies.insert(PermissionKind::DeleteFile);
                self.hard_denies.insert(PermissionKind::GitOperation);
                self.hard_denies.insert(PermissionKind::BuildOperation);
                self.hard_denies.insert(PermissionKind::DeployOperation);
            }
        }
    }

    pub fn audit_log(&self) -> &[AuditEntry] {
        &self.audit_log
    }

    pub fn recent_audit(&self, limit: usize) -> Vec<AuditEntry> {
        let cap = limit.min(MAX_AUDIT_ENTRIES);
        let skip = self.audit_log.len().saturating_sub(cap);
        self.audit_log[skip..].to_vec()
    }

    pub fn session_allows(&self) -> Vec<PermissionKind> {
        self.session_allows.iter().copied().collect()
    }

    pub fn hard_denies(&self) -> Vec<PermissionKind> {
        self.hard_denies.iter().copied().collect()
    }

    pub fn snapshot(&self) -> PermissionPolicySnapshot {
        PermissionPolicySnapshot {
            session_allows: self.session_allows(),
            hard_denies: self.hard_denies(),
            audit_log: self.audit_log.clone(),
        }
    }

    /// Restores a snapshot while always stripping `CredentialAccess` from `session_allows`.
    pub fn restore(&mut self, snap: &PermissionPolicySnapshot) {
        self.session_allows = snap
            .session_allows
            .iter()
            .copied()
            .filter(|k| *k != PermissionKind::CredentialAccess)
            .collect();
        self.hard_denies = snap.hard_denies.iter().copied().collect();
        let skip = snap.audit_log.len().saturating_sub(MAX_AUDIT_ENTRIES);
        self.audit_log = snap.audit_log[skip..].to_vec();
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

    #[test]
    fn restore_strips_credential_access_and_caps_audit() {
        let mut policy = PermissionPolicy::new();
        let mut snap = PermissionPolicySnapshot {
            session_allows: vec![PermissionKind::ModifyFile, PermissionKind::CredentialAccess],
            hard_denies: vec![],
            audit_log: vec![],
        };
        for idx in 0..(MAX_AUDIT_ENTRIES + 25) {
            snap.audit_log.push(AuditEntry {
                kind: PermissionKind::ReadFile,
                target: format!("file_{}.rs", idx),
                decision: Decision::Allow,
            });
        }
        policy.restore(&snap);
        assert!(!policy
            .session_allows()
            .contains(&PermissionKind::CredentialAccess));
        assert_eq!(policy.audit_log().len(), MAX_AUDIT_ENTRIES);
    }

    #[test]
    fn postures_and_reset_enforce_clean_transitions() {
        let mut policy = PermissionPolicy::new();

        policy.apply_posture(PermissionPosture::Session);
        assert_eq!(
            policy.evaluate(PermissionKind::ModifyFile, "a.rs"),
            Decision::Allow
        );
        assert_eq!(
            policy.evaluate(PermissionKind::CreateFile, "b.rs"),
            Decision::Allow
        );
        assert_eq!(
            policy.evaluate(PermissionKind::DeleteFile, "a.rs"),
            Decision::RequireApproval
        );
        assert_eq!(
            policy.evaluate(PermissionKind::CredentialAccess, "secret"),
            Decision::Deny
        );

        policy.apply_posture(PermissionPosture::ReadOnly);
        assert_eq!(
            policy.evaluate(PermissionKind::ModifyFile, "a.rs"),
            Decision::Deny
        );
        assert_eq!(
            policy.evaluate(PermissionKind::CreateFile, "b.rs"),
            Decision::Deny
        );
        assert_eq!(
            policy.evaluate(PermissionKind::DeleteFile, "a.rs"),
            Decision::Deny
        );
        assert_eq!(
            policy.evaluate(PermissionKind::ReadFile, "a.rs"),
            Decision::Allow
        );

        // Cycling back to Ask clears hard denies cleanly (fixing the old ask -> deny bug)
        policy.apply_posture(PermissionPosture::Ask);
        assert_eq!(
            policy.evaluate(PermissionKind::ModifyFile, "a.rs"),
            Decision::RequireApproval
        );
        assert_eq!(
            policy.evaluate(PermissionKind::DeleteFile, "a.rs"),
            Decision::RequireApproval
        );

        policy.record_user_choice(PermissionKind::ModifyFile, ApprovalChoice::Deny);
        assert_eq!(
            policy.evaluate(PermissionKind::ModifyFile, "a.rs"),
            Decision::Deny
        );
        policy.record_user_choice(PermissionKind::ModifyFile, ApprovalChoice::Reset);
        assert_eq!(
            policy.evaluate(PermissionKind::ModifyFile, "a.rs"),
            Decision::RequireApproval
        );
    }
}

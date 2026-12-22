//! Transparent, token-budgeted AI context selector.

use serde::{Deserialize, Serialize};

#[derive(Debug, Clone, Deserialize)]
pub struct CandidateFile {
    pub path: String,
    #[serde(default)]
    pub preview: String,
    pub estimated_tokens: usize,
    #[serde(default)]
    pub is_active: bool,
    #[serde(default)]
    pub is_pinned: bool,
    #[serde(default)]
    pub recently_modified: bool,
}

#[derive(Debug, Clone, Deserialize)]
pub struct ContextRequest {
    pub query: String,
    pub token_budget: usize,
    pub files: Vec<CandidateFile>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct SelectedFile {
    pub path: String,
    pub estimated_tokens: usize,
    pub score: usize,
    pub reasons: Vec<String>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct ExcludedFile {
    pub path: String,
    pub reason: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct ContextSelection {
    pub token_budget: usize,
    pub used_tokens: usize,
    pub included: Vec<SelectedFile>,
    pub excluded: Vec<ExcludedFile>,
}

/// Scores and selects the most relevant files within `req.token_budget`.
pub fn select_context(req: &ContextRequest) -> ContextSelection {
    let query_terms: Vec<String> = req
        .query
        .to_ascii_lowercase()
        .split(|c: char| !c.is_alphanumeric() && c != '_')
        .filter(|s| s.len() >= 2)
        .map(str::to_string)
        .collect();

    let mut scored: Vec<(usize, &CandidateFile, Vec<String>)> = req
        .files
        .iter()
        .map(|f| {
            let mut score = 0usize;
            let mut reasons = Vec::new();
            if f.is_pinned {
                score += 100;
                reasons.push("pinned".to_string());
            }
            if f.is_active {
                score += 60;
                reasons.push("active_file".to_string());
            }
            if f.recently_modified {
                score += 25;
                reasons.push("recently_modified".to_string());
            }
            let path_l = f.path.to_ascii_lowercase();
            let prev_l = f.preview.to_ascii_lowercase();
            let mut hits = 0usize;
            for term in &query_terms {
                if path_l.contains(term) {
                    score += 30;
                    hits += 1;
                } else if prev_l.contains(term) {
                    score += 10;
                    hits += 1;
                }
            }
            if hits > 0 {
                reasons.push(format!("query_match:{}", hits));
            }
            (score, f, reasons)
        })
        .collect();

    scored.sort_by(|a, b| b.0.cmp(&a.0).then_with(|| a.1.path.cmp(&b.1.path)));

    let mut used = 0usize;
    let mut included = Vec::new();
    let mut excluded = Vec::new();

    for (score, file, reasons) in scored {
        if score == 0 && !file.is_pinned {
            excluded.push(ExcludedFile {
                path: file.path.clone(),
                reason: "low_relevance".to_string(),
            });
            continue;
        }
        if used.saturating_add(file.estimated_tokens) <= req.token_budget {
            used += file.estimated_tokens;
            included.push(SelectedFile {
                path: file.path.clone(),
                estimated_tokens: file.estimated_tokens,
                score,
                reasons,
            });
        } else {
            excluded.push(ExcludedFile {
                path: file.path.clone(),
                reason: "token_budget_exceeded".to_string(),
            });
        }
    }

    ContextSelection {
        token_budget: req.token_budget,
        used_tokens: used,
        included,
        excluded,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn prioritizes_pinned_and_matching_files_within_budget() {
        let req = ContextRequest {
            query: "fix diff hunk".to_string(),
            token_budget: 250,
            files: vec![
                CandidateFile {
                    path: "src/diff.rs".to_string(),
                    preview: "pub struct DiffHunk {}".to_string(),
                    estimated_tokens: 150,
                    is_active: false,
                    is_pinned: false,
                    recently_modified: false,
                },
                CandidateFile {
                    path: "README.md".to_string(),
                    preview: "overview".to_string(),
                    estimated_tokens: 100,
                    is_active: false,
                    is_pinned: true,
                    recently_modified: false,
                },
                CandidateFile {
                    path: "assets/logo.txt".to_string(),
                    preview: "none".to_string(),
                    estimated_tokens: 40,
                    is_active: false,
                    is_pinned: false,
                    recently_modified: false,
                },
            ],
        };
        let sel = select_context(&req);
        assert_eq!(sel.included.len(), 2);
        assert_eq!(sel.included[0].path, "README.md");
        assert_eq!(sel.included[1].path, "src/diff.rs");
        assert_eq!(sel.excluded.len(), 1);
        assert_eq!(sel.excluded[0].reason, "low_relevance");
    }
}

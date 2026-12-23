//! Line-based LCS diff engine for Code Studio diff previews and checkpoint comparisons.
//!
//! Uses a single contiguous flat DP buffer (`u32`) to reduce memory overhead and
//! heap fragmentation on Xbox Series S, with saturating arithmetic on hunk ranges.

use std::fmt::Write as _;

use serde::{Deserialize, Serialize};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum DiffLineKind {
    Context,
    Added,
    Removed,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct DiffLine {
    pub kind: DiffLineKind,
    pub old_line: Option<usize>,
    pub new_line: Option<usize>,
    pub text: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct DiffStats {
    pub added: usize,
    pub removed: usize,
    pub unchanged: usize,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct DiffHunk {
    pub old_start: usize,
    pub new_start: usize,
    pub lines: Vec<DiffLine>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct DiffResult {
    pub stats: DiffStats,
    pub hunks: Vec<DiffHunk>,
    pub unified: String,
}

/// Computes a structured diff and unified patch string between `old_text` and `new_text`.
pub fn compute_diff(old_text: &str, new_text: &str, context_lines: usize) -> DiffResult {
    let old_lines: Vec<&str> = old_text.lines().collect();
    let new_lines: Vec<&str> = new_text.lines().collect();
    let clamped_ctx = context_lines.min(100);

    let n = old_lines.len();
    let m = new_lines.len();

    let raw_lines = if n.saturating_mul(m) > 1_000_000 {
        compute_prefix_suffix_fallback(&old_lines, &new_lines)
    } else {
        let stride = m + 1;
        let mut dp = vec![0u32; (n + 1) * stride];
        for i in (0..n).rev() {
            for j in (0..m).rev() {
                dp[i * stride + j] = if old_lines[i] == new_lines[j] {
                    dp[(i + 1) * stride + j + 1] + 1
                } else {
                    dp[(i + 1) * stride + j].max(dp[i * stride + j + 1])
                };
            }
        }

        let mut out = Vec::new();
        let (mut i, mut j) = (0usize, 0usize);
        while i < n && j < m {
            if old_lines[i] == new_lines[j] {
                out.push(DiffLine {
                    kind: DiffLineKind::Context,
                    old_line: Some(i + 1),
                    new_line: Some(j + 1),
                    text: old_lines[i].to_string(),
                });
                i += 1;
                j += 1;
            } else if dp[(i + 1) * stride + j] >= dp[i * stride + j + 1] {
                out.push(DiffLine {
                    kind: DiffLineKind::Removed,
                    old_line: Some(i + 1),
                    new_line: None,
                    text: old_lines[i].to_string(),
                });
                i += 1;
            } else {
                out.push(DiffLine {
                    kind: DiffLineKind::Added,
                    old_line: None,
                    new_line: Some(j + 1),
                    text: new_lines[j].to_string(),
                });
                j += 1;
            }
        }
        while i < n {
            out.push(DiffLine {
                kind: DiffLineKind::Removed,
                old_line: Some(i + 1),
                new_line: None,
                text: old_lines[i].to_string(),
            });
            i += 1;
        }
        while j < m {
            out.push(DiffLine {
                kind: DiffLineKind::Added,
                old_line: None,
                new_line: Some(j + 1),
                text: new_lines[j].to_string(),
            });
            j += 1;
        }
        out
    };

    let mut stats = DiffStats {
        added: 0,
        removed: 0,
        unchanged: 0,
    };
    for line in &raw_lines {
        match line.kind {
            DiffLineKind::Added => stats.added += 1,
            DiffLineKind::Removed => stats.removed += 1,
            DiffLineKind::Context => stats.unchanged += 1,
        }
    }

    let hunks = build_hunks(&raw_lines, clamped_ctx);
    let unified = format_unified(&hunks);

    DiffResult {
        stats,
        hunks,
        unified,
    }
}

fn compute_prefix_suffix_fallback(old_lines: &[&str], new_lines: &[&str]) -> Vec<DiffLine> {
    let mut prefix = 0usize;
    while prefix < old_lines.len()
        && prefix < new_lines.len()
        && old_lines[prefix] == new_lines[prefix]
    {
        prefix += 1;
    }

    let mut suffix = 0usize;
    while suffix < old_lines.len() - prefix
        && suffix < new_lines.len() - prefix
        && old_lines[old_lines.len() - 1 - suffix] == new_lines[new_lines.len() - 1 - suffix]
    {
        suffix += 1;
    }

    let mut out = Vec::new();
    for (idx, line) in old_lines.iter().take(prefix).enumerate() {
        out.push(DiffLine {
            kind: DiffLineKind::Context,
            old_line: Some(idx + 1),
            new_line: Some(idx + 1),
            text: (*line).to_string(),
        });
    }
    for (idx, line) in old_lines
        .iter()
        .enumerate()
        .take(old_lines.len() - suffix)
        .skip(prefix)
    {
        out.push(DiffLine {
            kind: DiffLineKind::Removed,
            old_line: Some(idx + 1),
            new_line: None,
            text: (*line).to_string(),
        });
    }
    for (idx, line) in new_lines
        .iter()
        .enumerate()
        .take(new_lines.len() - suffix)
        .skip(prefix)
    {
        out.push(DiffLine {
            kind: DiffLineKind::Added,
            old_line: None,
            new_line: Some(idx + 1),
            text: (*line).to_string(),
        });
    }
    for k in 0..suffix {
        let old_idx = old_lines.len() - suffix + k;
        let new_idx = new_lines.len() - suffix + k;
        out.push(DiffLine {
            kind: DiffLineKind::Context,
            old_line: Some(old_idx + 1),
            new_line: Some(new_idx + 1),
            text: old_lines[old_idx].to_string(),
        });
    }
    out
}

fn build_hunks(lines: &[DiffLine], context_lines: usize) -> Vec<DiffHunk> {
    let changed_indices: Vec<usize> = lines
        .iter()
        .enumerate()
        .filter(|(_, l)| l.kind != DiffLineKind::Context)
        .map(|(idx, _)| idx)
        .collect();

    if changed_indices.is_empty() {
        return Vec::new();
    }

    let mut ranges: Vec<(usize, usize)> = Vec::new();
    for idx in changed_indices {
        let start = idx.saturating_sub(context_lines);
        let end = idx
            .saturating_add(context_lines)
            .saturating_add(1)
            .min(lines.len());
        if let Some(last) = ranges.last_mut() {
            if start <= last.1 {
                last.1 = last.1.max(end);
                continue;
            }
        }
        ranges.push((start, end));
    }

    ranges
        .into_iter()
        .map(|(start, end)| {
            let slice = lines[start..end].to_vec();
            let old_start = slice.iter().find_map(|l| l.old_line).unwrap_or(0);
            let new_start = slice.iter().find_map(|l| l.new_line).unwrap_or(0);
            DiffHunk {
                old_start,
                new_start,
                lines: slice,
            }
        })
        .collect()
}

fn format_unified(hunks: &[DiffHunk]) -> String {
    let mut out = String::new();
    for hunk in hunks {
        let old_count = hunk.lines.iter().filter(|l| l.old_line.is_some()).count();
        let new_count = hunk.lines.iter().filter(|l| l.new_line.is_some()).count();
        let _ = writeln!(
            out,
            "@@ -{},{} +{},{} @@",
            hunk.old_start, old_count, hunk.new_start, new_count
        );
        for line in &hunk.lines {
            let prefix = match line.kind {
                DiffLineKind::Context => ' ',
                DiffLineKind::Added => '+',
                DiffLineKind::Removed => '-',
            };
            out.push(prefix);
            out.push_str(&line.text);
            out.push('\n');
        }
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn identical_inputs_produce_no_hunks() {
        let res = compute_diff("alpha\nbeta\n", "alpha\nbeta\n", 2);
        assert_eq!(res.stats.added, 0);
        assert_eq!(res.stats.removed, 0);
        assert_eq!(res.stats.unchanged, 2);
        assert!(res.hunks.is_empty());
        assert!(res.unified.is_empty());
    }

    #[test]
    fn detects_add_remove_and_handles_huge_context() {
        let old = "line1\nline2\nline3\n";
        let new = "line1\nline2_mod\nline3\nline4\n";
        let res = compute_diff(old, new, usize::MAX);
        assert_eq!(res.stats.added, 2);
        assert_eq!(res.stats.removed, 1);
        assert_eq!(res.hunks.len(), 1);
        assert!(res.unified.contains("-line2"));
        assert!(res.unified.contains("+line2_mod"));
        assert!(res.unified.contains("+line4"));
    }
}

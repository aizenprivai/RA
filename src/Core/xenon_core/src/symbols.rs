//! Code Studio intelligence: symbol outline extractor, bracket matching, and
//! deterministic whitespace/indentation formatter.
//!
//! Operates strictly in pure Rust with UTF-16 code-unit offsets so WinUI
//! `RichEditBox.Document.GetRange` aligns cleanly across `\r`, `\n`, `\r\n`,
//! and Unicode characters.

use serde::{Deserialize, Serialize};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum SymbolKind {
    Function,
    Method,
    Struct,
    Class,
    Interface,
    Trait,
    Enum,
    Impl,
    Module,
    Namespace,
    Constant,
    TypeAlias,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct SymbolInfo {
    pub name: String,
    pub kind: SymbolKind,
    pub line: usize,
    pub column: usize,
    pub utf16_start: usize,
    pub parent: Option<String>,
    pub detail: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct BracketMatchResult {
    pub matched: bool,
    pub unbalanced: bool,
    pub bracket: String,
    pub open_utf16: usize,
    pub close_utf16: usize,
    pub open_line: usize,
    pub close_line: usize,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct FormatResult {
    pub formatted: String,
    pub changed: bool,
    pub lines_modified: usize,
}

fn compact_detail(line: &str) -> String {
    let trimmed = line.trim();
    if trimmed.chars().count() <= 80 {
        trimmed.to_string()
    } else {
        let mut s: String = trimmed.chars().take(77).collect();
        s.push_str("...");
        s
    }
}

fn extract_ident(s: &str) -> Option<&str> {
    let trimmed = s.trim_start();
    let end = trimmed
        .find(|c: char| !c.is_alphanumeric() && c != '_')
        .unwrap_or(trimmed.len());
    if end == 0 {
        None
    } else {
        Some(&trimmed[..end])
    }
}

fn is_control_keyword(name: &str) -> bool {
    matches!(
        name,
        "if" | "for"
            | "foreach"
            | "while"
            | "switch"
            | "catch"
            | "using"
            | "lock"
            | "return"
            | "new"
            | "throw"
            | "else"
            | "match"
    )
}

fn strip_rust_modifiers(mut line: &str) -> &str {
    loop {
        line = line.trim_start();
        if let Some(rest) = line.strip_prefix("pub(") {
            if let Some(end) = rest.find(')') {
                line = &rest[end + 1..];
                continue;
            }
        }
        let mut stripped = false;
        for kw in [
            "pub ",
            "async ",
            "unsafe ",
            "const ",
            "extern \"C\" ",
            "extern ",
        ] {
            if let Some(rest) = line.strip_prefix(kw) {
                line = rest;
                stripped = true;
                break;
            }
        }
        if !stripped {
            return line;
        }
    }
}

fn push_symbol(
    out: &mut Vec<SymbolInfo>,
    name: &str,
    kind: SymbolKind,
    line_num: usize,
    raw_line: &str,
    line_utf16_start: usize,
    parent: Option<String>,
) {
    let col_utf16 = raw_line
        .find(name)
        .map(|b| raw_line[..b].encode_utf16().count())
        .unwrap_or(0);
    out.push(SymbolInfo {
        name: name.to_string(),
        kind,
        line: line_num,
        column: col_utf16 + 1,
        utf16_start: line_utf16_start + col_utf16,
        parent,
        detail: compact_detail(raw_line),
    });
}

fn normalize_lines_with_utf16(source: &str) -> Vec<(usize, String)> {
    let mut lines = Vec::new();
    let mut utf16_pos = 0usize;
    let bytes = source.as_bytes();
    let mut start = 0usize;
    let mut i = 0usize;
    while i < bytes.len() {
        if bytes[i] == b'\r' || bytes[i] == b'\n' {
            let line = source[start..i].to_string();
            lines.push((utf16_pos, line));
            let nl_len = if bytes[i] == b'\r' && i + 1 < bytes.len() && bytes[i + 1] == b'\n' {
                2
            } else {
                1
            };
            utf16_pos += source[start..i + nl_len].encode_utf16().count();
            i += nl_len;
            start = i;
        } else {
            i += 1;
        }
    }
    if start < bytes.len() || source.is_empty() {
        lines.push((utf16_pos, source[start..].to_string()));
    }
    lines
}

/// Extracts functions, methods, types, and namespaces/modules from source code.
pub fn extract_symbols(language: &str, source: &str) -> Vec<SymbolInfo> {
    let lang = language.to_ascii_lowercase();
    let mut out = Vec::new();
    let lines = normalize_lines_with_utf16(source);
    let mut brace_depth = 0usize;
    let mut scope_stack: Vec<(usize, String)> = Vec::new();
    let mut py_scope: Vec<(usize, String)> = Vec::new();
    let mut in_block_comment = false;

    for (idx, (line_u16, raw_line)) in lines.iter().enumerate() {
        let line_num = idx + 1;
        let trimmed = raw_line.trim();
        if trimmed.is_empty() {
            continue;
        }

        if in_block_comment {
            if trimmed.contains("*/") {
                in_block_comment = false;
            }
            continue;
        }
        if trimmed.starts_with("/*") && !trimmed.contains("*/") {
            in_block_comment = true;
            continue;
        }
        if trimmed.starts_with("//") || trimmed.starts_with('#') {
            continue;
        }

        match lang.as_str() {
            "rust" | "rs" => {
                let s = strip_rust_modifiers(trimmed);
                let parent = scope_stack.last().map(|(_, n)| n.clone());
                if let Some(rest) = s.strip_prefix("fn ") {
                    if let Some(name) = extract_ident(rest) {
                        let kind = if parent.is_some() {
                            SymbolKind::Method
                        } else {
                            SymbolKind::Function
                        };
                        push_symbol(&mut out, name, kind, line_num, raw_line, *line_u16, parent);
                    }
                } else if let Some(rest) = s.strip_prefix("struct ") {
                    if let Some(name) = extract_ident(rest) {
                        push_symbol(
                            &mut out,
                            name,
                            SymbolKind::Struct,
                            line_num,
                            raw_line,
                            *line_u16,
                            None,
                        );
                    }
                } else if let Some(rest) = s.strip_prefix("enum ") {
                    if let Some(name) = extract_ident(rest) {
                        push_symbol(
                            &mut out,
                            name,
                            SymbolKind::Enum,
                            line_num,
                            raw_line,
                            *line_u16,
                            None,
                        );
                    }
                } else if let Some(rest) = s.strip_prefix("trait ") {
                    if let Some(name) = extract_ident(rest) {
                        push_symbol(
                            &mut out,
                            name,
                            SymbolKind::Trait,
                            line_num,
                            raw_line,
                            *line_u16,
                            None,
                        );
                        if trimmed.contains('{') {
                            scope_stack.push((brace_depth + 1, name.to_string()));
                        }
                    }
                } else if let Some(rest) = s.strip_prefix("impl") {
                    let after_gen = rest
                        .trim_start()
                        .split_whitespace()
                        .find(|w| !w.starts_with('<'))
                        .unwrap_or("");
                    let target_name = if let Some((_, rhs)) = rest.split_once(" for ") {
                        extract_ident(rhs)
                    } else {
                        extract_ident(after_gen)
                    };
                    if let Some(name) = target_name {
                        push_symbol(
                            &mut out,
                            name,
                            SymbolKind::Impl,
                            line_num,
                            raw_line,
                            *line_u16,
                            None,
                        );
                        if trimmed.contains('{') {
                            scope_stack.push((brace_depth + 1, name.to_string()));
                        }
                    }
                } else if let Some(rest) = s.strip_prefix("mod ") {
                    if let Some(name) = extract_ident(rest) {
                        push_symbol(
                            &mut out,
                            name,
                            SymbolKind::Module,
                            line_num,
                            raw_line,
                            *line_u16,
                            None,
                        );
                    }
                } else if let Some(rest) = s.strip_prefix("type ") {
                    if let Some(name) = extract_ident(rest) {
                        push_symbol(
                            &mut out,
                            name,
                            SymbolKind::TypeAlias,
                            line_num,
                            raw_line,
                            *line_u16,
                            None,
                        );
                    }
                } else if brace_depth == 0 {
                    if let Some(rest) = trimmed
                        .strip_prefix("pub const ")
                        .or_else(|| trimmed.strip_prefix("const "))
                    {
                        if let Some(name) = extract_ident(rest) {
                            push_symbol(
                                &mut out,
                                name,
                                SymbolKind::Constant,
                                line_num,
                                raw_line,
                                *line_u16,
                                None,
                            );
                        }
                    }
                }
            }
            "csharp" | "cs" | "c#" => {
                let parent = scope_stack.last().map(|(_, n)| n.clone());
                let tokens: Vec<&str> = trimmed.split_whitespace().collect();
                for (ti, tok) in tokens.iter().enumerate() {
                    if let Some(next) = tokens.get(ti + 1) {
                        let kind = match *tok {
                            "namespace" => Some(SymbolKind::Namespace),
                            "class" | "record" => Some(SymbolKind::Class),
                            "struct" => Some(SymbolKind::Struct),
                            "interface" => Some(SymbolKind::Interface),
                            "enum" => Some(SymbolKind::Enum),
                            _ => None,
                        };
                        if let Some(k) = kind {
                            if let Some(name) = extract_ident(next) {
                                push_symbol(
                                    &mut out,
                                    name,
                                    k,
                                    line_num,
                                    raw_line,
                                    *line_u16,
                                    parent.clone(),
                                );
                                if trimmed.contains('{') && k != SymbolKind::Enum {
                                    scope_stack.push((brace_depth + 1, name.to_string()));
                                }
                            }
                            break;
                        }
                    }
                }
                if trimmed.contains('(') && !trimmed.contains(';') {
                    if let Some(paren_pos) = trimmed.find('(') {
                        let before = trimmed[..paren_pos].trim_end();
                        if let Some(method_name) = before.split_whitespace().last() {
                            if let Some(name) = extract_ident(method_name) {
                                if !is_control_keyword(name)
                                    && name != parent.as_deref().unwrap_or("")
                                    && tokens.len() >= 2
                                {
                                    push_symbol(
                                        &mut out,
                                        name,
                                        SymbolKind::Method,
                                        line_num,
                                        raw_line,
                                        *line_u16,
                                        parent,
                                    );
                                }
                            }
                        }
                    }
                }
            }
            "javascript" | "js" | "typescript" | "ts" => {
                let s = trimmed
                    .strip_prefix("export default ")
                    .or_else(|| trimmed.strip_prefix("export "))
                    .unwrap_or(trimmed);
                let s = s.strip_prefix("async ").unwrap_or(s);
                let parent = scope_stack.last().map(|(_, n)| n.clone());
                if let Some(rest) = s.strip_prefix("function ") {
                    if let Some(name) = extract_ident(rest) {
                        push_symbol(
                            &mut out,
                            name,
                            SymbolKind::Function,
                            line_num,
                            raw_line,
                            *line_u16,
                            parent,
                        );
                    }
                } else if let Some(rest) = s.strip_prefix("class ") {
                    if let Some(name) = extract_ident(rest) {
                        push_symbol(
                            &mut out,
                            name,
                            SymbolKind::Class,
                            line_num,
                            raw_line,
                            *line_u16,
                            None,
                        );
                        if trimmed.contains('{') {
                            scope_stack.push((brace_depth + 1, name.to_string()));
                        }
                    }
                } else if let Some(rest) = s.strip_prefix("interface ") {
                    if let Some(name) = extract_ident(rest) {
                        push_symbol(
                            &mut out,
                            name,
                            SymbolKind::Interface,
                            line_num,
                            raw_line,
                            *line_u16,
                            None,
                        );
                    }
                } else if let Some(rest) = s.strip_prefix("type ") {
                    if let Some(name) = extract_ident(rest) {
                        push_symbol(
                            &mut out,
                            name,
                            SymbolKind::TypeAlias,
                            line_num,
                            raw_line,
                            *line_u16,
                            None,
                        );
                    }
                } else if let Some(rest) = s.strip_prefix("const ") {
                    if rest.contains("=>") {
                        if let Some(name) = extract_ident(rest) {
                            push_symbol(
                                &mut out,
                                name,
                                SymbolKind::Function,
                                line_num,
                                raw_line,
                                *line_u16,
                                None,
                            );
                        }
                    }
                }
            }
            "python" | "py" => {
                let indent = raw_line.len() - raw_line.trim_start().len();
                while let Some((scope_indent, _)) = py_scope.last() {
                    if indent <= *scope_indent {
                        py_scope.pop();
                    } else {
                        break;
                    }
                }
                let s = trimmed.strip_prefix("async ").unwrap_or(trimmed);
                if let Some(rest) = s.strip_prefix("class ") {
                    if let Some(name) = extract_ident(rest) {
                        push_symbol(
                            &mut out,
                            name,
                            SymbolKind::Class,
                            line_num,
                            raw_line,
                            *line_u16,
                            None,
                        );
                        py_scope.push((indent, name.to_string()));
                    }
                } else if let Some(rest) = s.strip_prefix("def ") {
                    if let Some(name) = extract_ident(rest) {
                        let parent = py_scope.last().map(|(_, n)| n.clone());
                        let kind = if parent.is_some() {
                            SymbolKind::Method
                        } else {
                            SymbolKind::Function
                        };
                        push_symbol(&mut out, name, kind, line_num, raw_line, *line_u16, parent);
                    }
                }
            }
            _ => return Vec::new(),
        }

        // Update brace depth outside simple string literals
        let opens = raw_line.chars().filter(|c| *c == '{').count();
        let closes = raw_line.chars().filter(|c| *c == '}').count();
        brace_depth = brace_depth.saturating_add(opens);
        brace_depth = brace_depth.saturating_sub(closes);
        while let Some((d, _)) = scope_stack.last() {
            if brace_depth < *d {
                scope_stack.pop();
            } else {
                break;
            }
        }
    }

    out
}

fn scan_code_brackets(
    language: &str,
    source: &str,
    include_angles: bool,
) -> Vec<(char, usize, usize)> {
    let lang = language.to_ascii_lowercase();
    let hash_comments = matches!(
        lang.as_str(),
        "python" | "py" | "toml" | "yaml" | "yml" | "sh"
    );
    let mut result = Vec::new();
    let mut utf16 = 0usize;
    let mut line = 1usize;
    let bytes = source.as_bytes();
    let mut i = 0usize;

    while i < bytes.len() {
        let ch = source[i..].chars().next().unwrap_or('\0');
        let len = ch.len_utf8();

        if ch == '\n' {
            line += 1;
            utf16 += 1;
            i += 1;
            continue;
        }
        if ch == '\r' {
            if i + 1 < bytes.len() && bytes[i + 1] == b'\n' {
                i += 2;
                utf16 += 2;
            } else {
                i += 1;
                utf16 += 1;
            }
            line += 1;
            continue;
        }
        if (!hash_comments && source[i..].starts_with("//")) || (hash_comments && ch == '#') {
            while i < bytes.len() && bytes[i] != b'\n' && bytes[i] != b'\r' {
                let c = source[i..].chars().next().unwrap_or('\0');
                utf16 += c.len_utf16();
                i += c.len_utf8();
            }
            continue;
        }
        if source[i..].starts_with("/*") {
            utf16 += 2;
            i += 2;
            while i < bytes.len() && !source[i..].starts_with("*/") {
                let c = source[i..].chars().next().unwrap_or('\0');
                if c == '\n' {
                    line += 1;
                }
                utf16 += c.len_utf16();
                i += c.len_utf8();
            }
            if source[i..].starts_with("*/") {
                utf16 += 2;
                i += 2;
            }
            continue;
        }
        if ch == '"' || ch == '`' {
            let quote = ch;
            utf16 += ch.len_utf16();
            i += len;
            while i < bytes.len() {
                let c = source[i..].chars().next().unwrap_or('\0');
                let cl = c.len_utf8();
                utf16 += c.len_utf16();
                i += cl;
                if c == '\n' {
                    line += 1;
                }
                if c == '\\' && i < bytes.len() {
                    let esc = source[i..].chars().next().unwrap_or('\0');
                    utf16 += esc.len_utf16();
                    i += esc.len_utf8();
                    continue;
                }
                if c == quote {
                    break;
                }
            }
            continue;
        }

        let is_bracket = matches!(ch, '(' | ')' | '[' | ']' | '{' | '}')
            || (include_angles && matches!(ch, '<' | '>'));
        if is_bracket {
            result.push((ch, utf16, line));
        }

        utf16 += ch.len_utf16();
        i += len;
    }

    result
}

/// Finds the matching opening or closing bracket near `cursor_utf16`.
pub fn match_bracket(
    language: &str,
    source: &str,
    cursor_utf16: usize,
    include_angles: bool,
) -> BracketMatchResult {
    let empty = BracketMatchResult {
        matched: false,
        unbalanced: false,
        bracket: String::new(),
        open_utf16: 0,
        close_utf16: 0,
        open_line: 0,
        close_line: 0,
    };

    let brackets = scan_code_brackets(language, source, include_angles);
    let pos = brackets
        .iter()
        .position(|(_, off, _)| *off == cursor_utf16)
        .or_else(|| {
            if cursor_utf16 > 0 {
                brackets
                    .iter()
                    .position(|(_, off, _)| *off == cursor_utf16 - 1)
            } else {
                None
            }
        });

    let Some(idx) = pos else {
        return empty;
    };

    let (ch, off, ln) = brackets[idx];
    let (is_open, mate) = match ch {
        '(' => (true, ')'),
        '[' => (true, ']'),
        '{' => (true, '}'),
        '<' => (true, '>'),
        ')' => (false, '('),
        ']' => (false, '['),
        '}' => (false, '{'),
        '>' => (false, '<'),
        _ => return empty,
    };

    let mut depth = 0usize;
    if is_open {
        for &(c, m_off, m_ln) in &brackets[idx..] {
            if c == ch {
                depth += 1;
            } else if c == mate {
                depth -= 1;
                if depth == 0 {
                    return BracketMatchResult {
                        matched: true,
                        unbalanced: false,
                        bracket: ch.to_string(),
                        open_utf16: off,
                        close_utf16: m_off,
                        open_line: ln,
                        close_line: m_ln,
                    };
                }
            }
        }
    } else {
        for &(c, m_off, m_ln) in brackets[..=idx].iter().rev() {
            if c == ch {
                depth += 1;
            } else if c == mate {
                depth -= 1;
                if depth == 0 {
                    return BracketMatchResult {
                        matched: true,
                        unbalanced: false,
                        bracket: ch.to_string(),
                        open_utf16: m_off,
                        close_utf16: off,
                        open_line: m_ln,
                        close_line: ln,
                    };
                }
            }
        }
    }

    BracketMatchResult {
        matched: false,
        unbalanced: true,
        bracket: ch.to_string(),
        open_utf16: off,
        close_utf16: off,
        open_line: ln,
        close_line: ln,
    }
}

/// Deterministic, resilient indentation & whitespace formatter.
pub fn format_source(
    language: &str,
    source: &str,
    indent_size: usize,
    use_tabs: bool,
    collapse_blank_lines: bool,
) -> FormatResult {
    let lang = language.to_ascii_lowercase();
    let brace_lang = matches!(
        lang.as_str(),
        "rust"
            | "rs"
            | "csharp"
            | "cs"
            | "javascript"
            | "js"
            | "typescript"
            | "ts"
            | "css"
            | "json"
    );
    let unit = if use_tabs {
        "\t".to_string()
    } else {
        " ".repeat(indent_size.clamp(1, 8))
    };

    let normalized = source.replace("\r\n", "\n").replace('\r', "\n");
    let mut out_lines: Vec<String> = Vec::new();
    let mut depth = 0usize;
    let mut blank_run = 0usize;
    let mut modified = 0usize;

    for raw_line in normalized.split('\n') {
        let trimmed_end = raw_line.trim_end();
        if trimmed_end.is_empty() {
            blank_run += 1;
            if collapse_blank_lines && blank_run > 1 {
                modified += 1;
                continue;
            }
            if !raw_line.is_empty() {
                modified += 1;
            }
            out_lines.push(String::new());
            continue;
        }
        blank_run = 0;

        let formatted_line = if brace_lang {
            let content = trimmed_end.trim_start();
            let starts_close = content.starts_with('}') || content.starts_with(']');
            let effective_depth = if starts_close {
                depth.saturating_sub(1)
            } else {
                depth
            };
            let opens = content.chars().filter(|c| *c == '{' || *c == '[').count();
            let closes = content.chars().filter(|c| *c == '}' || *c == ']').count();
            depth = depth.saturating_add(opens).saturating_sub(closes);
            format!("{}{}", unit.repeat(effective_depth), content)
        } else if matches!(lang.as_str(), "python" | "py" | "yaml" | "yml") {
            let leading_tabs = trimmed_end.chars().take_while(|c| *c == '\t').count();
            if leading_tabs > 0 {
                format!(
                    "{}{}",
                    unit.repeat(leading_tabs),
                    &trimmed_end[leading_tabs..]
                )
            } else {
                trimmed_end.to_string()
            }
        } else {
            trimmed_end.to_string()
        };

        if formatted_line != raw_line {
            modified += 1;
        }
        out_lines.push(formatted_line);
    }

    let mut formatted = out_lines.join("\n");
    if !formatted.is_empty() && !formatted.ends_with('\n') {
        formatted.push('\n');
    }
    let changed = formatted != source;
    FormatResult {
        formatted,
        changed,
        lines_modified: modified,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn extracts_rust_symbols_with_parent_scope() {
        let src = "pub struct Engine {}\nimpl Engine {\n    pub fn run(&self) {}\n}\n";
        let syms = extract_symbols("rust", src);
        assert!(syms
            .iter()
            .any(|s| s.name == "Engine" && s.kind == SymbolKind::Struct));
        assert!(syms.iter().any(|s| {
            s.name == "run" && s.kind == SymbolKind::Method && s.parent.as_deref() == Some("Engine")
        }));
    }

    #[test]
    fn extracts_python_class_and_method() {
        let src = "class Cockpit:\n    def launch(self):\n        pass\n";
        let syms = extract_symbols("python", src);
        assert!(syms
            .iter()
            .any(|s| s.name == "Cockpit" && s.kind == SymbolKind::Class));
        assert!(syms.iter().any(|s| {
            s.name == "launch"
                && s.kind == SymbolKind::Method
                && s.parent.as_deref() == Some("Cockpit")
        }));
    }

    #[test]
    fn matches_brackets_ignoring_strings() {
        let src = "fn f() { let s = \"}\"; }";
        let open_pos = src.find('{').unwrap();
        let res = match_bracket("rust", src, open_pos, false);
        assert!(res.matched);
        assert_eq!(res.close_utf16, src.len() - 1);
    }

    #[test]
    fn formats_brace_code_deterministically() {
        let messy = "fn main() {\nprintln!(\"hi\");\n\n\n}\n";
        let res = format_source("rust", messy, 4, false, true);
        assert!(res.changed);
        assert!(res.formatted.contains("    println!(\"hi\");"));
        assert!(!res.formatted.contains("\n\n\n"));
    }
}

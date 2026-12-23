//! Fast multi-language syntax tokenizer for native XAML Code Studio rendering.
//!
//! Emits both UTF-8 byte spans and UTF-16 code-unit spans so WinRT/UWP
//! `RichEditBox.Document.GetRange(start, end)` aligns accurately with accented
//! characters and Unicode symbols. Handles Rust lifetimes (`'a`, `'static`)
//! separately from char literals.

use serde::{Deserialize, Serialize};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum TokenKind {
    Keyword,
    TypeName,
    StringLiteral,
    Comment,
    Number,
    Identifier,
    Punctuation,
    Whitespace,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Token {
    pub kind: TokenKind,
    pub start: usize,
    pub len: usize,
    pub utf16_start: usize,
    pub utf16_len: usize,
}

/// Detects the tokenizer language identifier from a file path or extension.
pub fn language_from_extension(path: &str) -> &'static str {
    let base = path.rsplit(['/', '\\']).next().unwrap_or(path);
    let ext = match base.rsplit_once('.') {
        Some((_, e)) => e.to_ascii_lowercase(),
        None => return "plain",
    };
    match ext.as_str() {
        "rs" => "rust",
        "cs" => "csharp",
        "xaml" | "xml" | "csproj" | "appxmanifest" | "resw" => "xaml",
        "html" | "htm" => "html",
        "css" => "css",
        "js" | "mjs" | "cjs" => "javascript",
        "ts" | "tsx" => "typescript",
        "py" => "python",
        "json" => "json",
        "toml" => "toml",
        "yml" | "yaml" => "yaml",
        "sh" => "sh",
        "md" => "markdown",
        _ => "plain",
    }
}

fn push_token(tokens: &mut Vec<Token>, source: &str, kind: TokenKind, start: usize, end: usize) {
    let slice = &source[start..end];
    let utf16_start = tokens
        .last()
        .map(|t| t.utf16_start + t.utf16_len)
        .unwrap_or(0);
    let utf16_len = slice.encode_utf16().count();
    tokens.push(Token {
        kind,
        start,
        len: end - start,
        utf16_start,
        utf16_len,
    });
}

/// Attempts to consume a Rust single-quoted char literal starting at `start`.
/// Returns `Some(end_byte_index)` if valid, or `None` if it is a lifetime (`'a`).
fn try_lex_rust_char(source: &str, start: usize) -> Option<usize> {
    let rest = &source[start + 1..];
    let mut chars = rest.char_indices();
    let (_, first) = chars.next()?;
    if first == '\\' {
        let (_, esc) = chars.next()?;
        if esc == 'u' {
            let (_, open) = chars.next()?;
            if open != '{' {
                return None;
            }
            let mut found_close = false;
            let mut last_idx = 0usize;
            for (idx, c) in chars.by_ref() {
                if c == '}' {
                    found_close = true;
                    last_idx = idx + c.len_utf8();
                    break;
                }
                if !c.is_ascii_hexdigit() && c != '_' {
                    return None;
                }
            }
            if !found_close {
                return None;
            }
            let after = &rest[last_idx..];
            if after.starts_with('\'') {
                return Some(start + 1 + last_idx + 1);
            }
            return None;
        }
        if esc == 'x' {
            let (_, h1) = chars.next()?;
            let (_, h2) = chars.next()?;
            if !h1.is_ascii_hexdigit() || !h2.is_ascii_hexdigit() {
                return None;
            }
            let (q_idx, q) = chars.next()?;
            return (q == '\'').then_some(start + 1 + q_idx + 1);
        }
        let (q_idx, q) = chars.next()?;
        return (q == '\'').then_some(start + 1 + q_idx + 1);
    }

    if first == '\'' || first == '\n' {
        return None;
    }
    let (q_idx, q) = chars.next()?;
    (q == '\'').then_some(start + 1 + q_idx + 1)
}

/// Tokenizes `source` into exact UTF-8 and UTF-16 spans for `language`.
pub fn tokenize(language: &str, source: &str) -> Vec<Token> {
    let lang = language.to_ascii_lowercase();
    let is_rust = matches!(lang.as_str(), "rust" | "rs");
    let is_python = matches!(lang.as_str(), "python" | "py");
    let is_js_ts = matches!(lang.as_str(), "javascript" | "js" | "typescript" | "ts");
    let hash_comments = matches!(
        lang.as_str(),
        "python" | "py" | "toml" | "yaml" | "yml" | "sh"
    );
    let slash_comments = !hash_comments
        && !matches!(
            lang.as_str(),
            "html" | "xml" | "xaml" | "markdown" | "md" | "plain"
        );
    let xml_comments = matches!(lang.as_str(), "html" | "xml" | "xaml");
    let keywords = keywords_for(&lang);

    let bytes = source.as_bytes();
    let mut i = 0usize;
    let mut tokens = Vec::new();

    while i < bytes.len() {
        let ch = source[i..].chars().next().unwrap_or('\0');
        let ch_len = ch.len_utf8();

        // Whitespace
        if ch.is_whitespace() {
            let start = i;
            while i < bytes.len() {
                let c = source[i..].chars().next().unwrap_or('\0');
                if !c.is_whitespace() {
                    break;
                }
                i += c.len_utf8();
            }
            push_token(&mut tokens, source, TokenKind::Whitespace, start, i);
            continue;
        }

        // XML/HTML comments: <!-- ... -->
        if xml_comments && source[i..].starts_with("<!--") {
            let start = i;
            i += 4;
            if let Some(end_rel) = source[i..].find("-->") {
                i += end_rel + 3;
            } else {
                i = bytes.len();
            }
            push_token(&mut tokens, source, TokenKind::Comment, start, i);
            continue;
        }

        // Line comments (// or #)
        if (slash_comments && source[i..].starts_with("//")) || (hash_comments && ch == '#') {
            let start = i;
            while i < bytes.len() && bytes[i] != b'\n' {
                i += 1;
            }
            push_token(&mut tokens, source, TokenKind::Comment, start, i);
            continue;
        }

        // Block comments (/* ... */)
        if slash_comments && source[i..].starts_with("/*") {
            let start = i;
            i += 2;
            if let Some(end_rel) = source[i..].find("*/") {
                i += end_rel + 2;
            } else {
                i = bytes.len();
            }
            push_token(&mut tokens, source, TokenKind::Comment, start, i);
            continue;
        }

        // Python triple-quoted strings ("""...""" or '''...''')
        if is_python && (source[i..].starts_with("\"\"\"") || source[i..].starts_with("'''")) {
            let delim = &source[i..i + 3];
            let start = i;
            i += 3;
            if let Some(end_rel) = source[i..].find(delim) {
                i += end_rel + 3;
            } else {
                i = bytes.len();
            }
            push_token(&mut tokens, source, TokenKind::StringLiteral, start, i);
            continue;
        }

        // Rust single-quote: char literal vs lifetime ('a / 'static)
        if is_rust && ch == '\'' {
            if let Some(end) = try_lex_rust_char(source, i) {
                push_token(&mut tokens, source, TokenKind::StringLiteral, i, end);
                i = end;
            } else {
                push_token(&mut tokens, source, TokenKind::Punctuation, i, i + ch_len);
                i += ch_len;
            }
            continue;
        }

        // String / template literals ("...", '...', or JS/TS `...`)
        if ch == '"' || ch == '\'' || (is_js_ts && ch == '`') {
            let quote = ch;
            let start = i;
            i += ch_len;
            while i < bytes.len() {
                let c = source[i..].chars().next().unwrap_or('\0');
                let l = c.len_utf8();
                i += l;
                if c == '\\' && i < bytes.len() {
                    let esc = source[i..].chars().next().unwrap_or('\0');
                    i += esc.len_utf8();
                    continue;
                }
                if c == quote {
                    break;
                }
            }
            push_token(&mut tokens, source, TokenKind::StringLiteral, start, i);
            continue;
        }

        // Numbers
        if ch.is_ascii_digit() {
            let start = i;
            while i < bytes.len() {
                let b = bytes[i];
                if b.is_ascii_alphanumeric() || b == b'_' || b == b'.' {
                    i += 1;
                } else {
                    break;
                }
            }
            push_token(&mut tokens, source, TokenKind::Number, start, i);
            continue;
        }

        // Identifiers / Keywords / Types
        if ch.is_alphabetic() || ch == '_' {
            let start = i;
            while i < bytes.len() {
                let c = source[i..].chars().next().unwrap_or('\0');
                if c.is_alphanumeric() || c == '_' {
                    i += c.len_utf8();
                } else {
                    break;
                }
            }
            let word = &source[start..i];
            let kind = if keywords.contains(&word) {
                TokenKind::Keyword
            } else if matches!(word.chars().next(), Some(c) if c.is_ascii_uppercase())
                && word.len() > 1
            {
                TokenKind::TypeName
            } else {
                TokenKind::Identifier
            };
            push_token(&mut tokens, source, kind, start, i);
            continue;
        }

        // Punctuation
        i += ch_len;
        push_token(&mut tokens, source, TokenKind::Punctuation, i - ch_len, i);
    }

    tokens
}

fn keywords_for(lang: &str) -> &'static [&'static str] {
    match lang {
        "rust" | "rs" => &[
            "as", "async", "await", "break", "const", "continue", "crate", "else", "enum",
            "extern", "false", "fn", "for", "if", "impl", "in", "let", "loop", "match", "mod",
            "move", "mut", "pub", "ref", "return", "self", "Self", "static", "struct", "super",
            "trait", "true", "type", "unsafe", "use", "where", "while",
        ],
        "csharp" | "cs" | "c#" => &[
            "abstract",
            "async",
            "await",
            "bool",
            "break",
            "case",
            "catch",
            "class",
            "const",
            "continue",
            "default",
            "else",
            "enum",
            "false",
            "finally",
            "for",
            "foreach",
            "if",
            "in",
            "int",
            "interface",
            "internal",
            "is",
            "namespace",
            "new",
            "null",
            "override",
            "private",
            "protected",
            "public",
            "readonly",
            "return",
            "sealed",
            "static",
            "string",
            "struct",
            "switch",
            "this",
            "throw",
            "true",
            "try",
            "using",
            "var",
            "void",
            "while",
        ],
        "javascript" | "js" | "typescript" | "ts" => &[
            "async",
            "await",
            "break",
            "case",
            "catch",
            "class",
            "const",
            "continue",
            "default",
            "else",
            "export",
            "extends",
            "false",
            "finally",
            "for",
            "from",
            "function",
            "if",
            "import",
            "in",
            "interface",
            "let",
            "new",
            "null",
            "of",
            "return",
            "static",
            "switch",
            "this",
            "throw",
            "true",
            "try",
            "type",
            "typeof",
            "undefined",
            "var",
            "while",
        ],
        "python" | "py" => &[
            "and", "as", "assert", "async", "await", "break", "class", "continue", "def", "elif",
            "else", "except", "False", "finally", "for", "from", "if", "import", "in", "is",
            "lambda", "None", "not", "or", "pass", "raise", "return", "True", "try", "while",
            "with", "yield",
        ],
        "json" => &["true", "false", "null"],
        "css" => &[
            "color",
            "background",
            "display",
            "flex",
            "grid",
            "margin",
            "padding",
            "border",
            "font",
            "width",
            "height",
            "position",
            "important",
        ],
        _ => &[],
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn tokenizes_rust_code_with_exact_coverage() {
        let src = "pub fn answer() -> i32 { 42 } // comment";
        let tokens = tokenize("rust", src);
        let total_len: usize = tokens.iter().map(|t| t.len).sum();
        assert_eq!(total_len, src.len());
        assert!(tokens
            .iter()
            .any(|t| t.kind == TokenKind::Keyword && &src[t.start..t.start + t.len] == "pub"));
        assert!(tokens
            .iter()
            .any(|t| t.kind == TokenKind::Number && &src[t.start..t.start + t.len] == "42"));
        assert!(tokens.iter().any(|t| t.kind == TokenKind::Comment));
    }

    #[test]
    fn distinguishes_rust_lifetimes_from_char_literals() {
        let src = "fn foo<'a>(x: &'a str) -> char { 'z' }";
        let tokens = tokenize("rust", src);
        assert!(tokens
            .iter()
            .any(|t| t.kind == TokenKind::Keyword && &src[t.start..t.start + t.len] == "fn"));
        assert!(
            tokens
                .iter()
                .any(|t| t.kind == TokenKind::StringLiteral
                    && &src[t.start..t.start + t.len] == "'z'")
        );
        assert!(!tokens
            .iter()
            .any(|t| t.kind == TokenKind::StringLiteral
                && src[t.start..t.start + t.len].contains("str")));
    }

    #[test]
    fn computes_accurate_utf16_spans_with_accents() {
        let src = "let clé = \"étoile\"; // café";
        let tokens = tokenize("rust", src);
        let total_utf16: usize = tokens.iter().map(|t| t.utf16_len).sum();
        assert_eq!(total_utf16, src.encode_utf16().count());
        let comment = tokens
            .iter()
            .find(|t| t.kind == TokenKind::Comment)
            .expect("comment token");
        let expected_start = src[..comment.start].encode_utf16().count();
        assert_eq!(comment.utf16_start, expected_start);
    }

    #[test]
    fn detects_language_from_extension() {
        assert_eq!(language_from_extension("src/lib.rs"), "rust");
        assert_eq!(language_from_extension("MainPage.xaml"), "xaml");
        assert_eq!(language_from_extension("dir.with.dots/README"), "plain");
        assert_eq!(language_from_extension("src\\app.ts"), "typescript");
    }

    #[test]
    fn tokenizes_python_strings_and_comments() {
        let src = "def hi():\n    return \"xenon\" # greet";
        let tokens = tokenize("python", src);
        assert!(tokens
            .iter()
            .any(|t| t.kind == TokenKind::Keyword && &src[t.start..t.start + t.len] == "def"));
        assert!(tokens.iter().any(|t| t.kind == TokenKind::StringLiteral));
        assert!(tokens.iter().any(|t| t.kind == TokenKind::Comment));
    }

    #[test]
    fn tokenizes_xaml_comments() {
        let src = "<!-- Xenon Cockpit -->\n<Grid />";
        let tokens = tokenize("xaml", src);
        assert_eq!(tokens[0].kind, TokenKind::Comment);
        assert!(tokens
            .iter()
            .any(|t| t.kind == TokenKind::TypeName && &src[t.start..t.start + t.len] == "Grid"));
    }
}

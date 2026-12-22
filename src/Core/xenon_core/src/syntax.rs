//! Fast multi-language syntax tokenizer for native XAML Code Studio rendering.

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
}

/// Tokenizes `source` into exact UTF-8 byte spans for the requested `language`.
pub fn tokenize(language: &str, source: &str) -> Vec<Token> {
    let lang = language.to_ascii_lowercase();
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
            tokens.push(Token {
                kind: TokenKind::Whitespace,
                start,
                len: i - start,
            });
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
            tokens.push(Token {
                kind: TokenKind::Comment,
                start,
                len: i - start,
            });
            continue;
        }

        // Line comments (// or #)
        if (slash_comments && source[i..].starts_with("//")) || (hash_comments && ch == '#') {
            let start = i;
            while i < bytes.len() && bytes[i] != b'\n' {
                i += 1;
            }
            tokens.push(Token {
                kind: TokenKind::Comment,
                start,
                len: i - start,
            });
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
            tokens.push(Token {
                kind: TokenKind::Comment,
                start,
                len: i - start,
            });
            continue;
        }

        // String literals ("..." or '...')
        if ch == '"' || ch == '\'' {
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
            tokens.push(Token {
                kind: TokenKind::StringLiteral,
                start,
                len: i - start,
            });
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
            tokens.push(Token {
                kind: TokenKind::Number,
                start,
                len: i - start,
            });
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
            } else if word
                .chars()
                .next()
                .map(|c| c.is_ascii_uppercase())
                .unwrap_or(false)
                && word.len() > 1
            {
                TokenKind::TypeName
            } else {
                TokenKind::Identifier
            };
            tokens.push(Token {
                kind,
                start,
                len: i - start,
            });
            continue;
        }

        // Punctuation
        i += ch_len;
        tokens.push(Token {
            kind: TokenKind::Punctuation,
            start: i - ch_len,
            len: ch_len,
        });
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

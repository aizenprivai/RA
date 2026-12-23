//! Starter project templates with safe path sanitization for XENON Studio.

use serde::{Deserialize, Serialize};

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct ProjectTemplateInfo {
    pub id: &'static str,
    pub name: &'static str,
    pub language: &'static str,
    pub description: &'static str,
    pub can_run_on_xbox: bool,
    pub build_strategy: &'static str,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct TemplateFile {
    pub relative_path: String,
    pub content: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct GeneratedTemplate {
    pub template_id: String,
    pub project_name: String,
    pub files: Vec<TemplateFile>,
}

/// Returns all built-in starter project templates.
pub fn list_templates() -> Vec<ProjectTemplateInfo> {
    vec![
        ProjectTemplateInfo {
            id: "rust-crate",
            name: "Rust Crate",
            language: "rust",
            description: "Fast library & binary crate structured for cloud CI builds.",
            can_run_on_xbox: false,
            build_strategy: "GitHub Actions (cargo test / x86_64-uwp-windows-msvc)",
        },
        ProjectTemplateInfo {
            id: "csharp-uwp",
            name: "C# / UWP Page",
            language: "csharp",
            description: "Native Xbox-ready WinUI 2.8 XAML page and code-behind.",
            can_run_on_xbox: true,
            build_strategy: "GitHub Actions (windows-2022 MSBuild MSIX x64)",
        },
        ProjectTemplateInfo {
            id: "web-ts",
            name: "Web TypeScript",
            language: "typescript",
            description: "Clean HTML, CSS, and TypeScript frontend starter project.",
            can_run_on_xbox: false,
            build_strategy: "Edit locally on Xbox; build/preview via GitHub Actions",
        },
        ProjectTemplateInfo {
            id: "python-app",
            name: "Python Script",
            language: "python",
            description: "Modular Python utility starter with helper module.",
            can_run_on_xbox: false,
            build_strategy: "Edit locally on Xbox; run tests via GitHub Actions",
        },
        ProjectTemplateInfo {
            id: "general-source",
            name: "General Project",
            language: "markdown",
            description: "Lightweight notes and documentation workspace.",
            can_run_on_xbox: true,
            build_strategy: "Local editing & AI orchestration",
        },
    ]
}

fn sanitize_project_name(raw: &str) -> Result<String, String> {
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return Err("Project name cannot be empty".to_string());
    }
    if trimmed.contains("..") || trimmed.contains('/') || trimmed.contains('\\') {
        return Err("Project name cannot contain path separators or '..'".to_string());
    }
    if !trimmed
        .chars()
        .all(|c| c.is_ascii_alphanumeric() || c == '-' || c == '_' || c == '.')
    {
        return Err("Project name must use letters, digits, '-', '_', or '.'".to_string());
    }
    Ok(trimmed.to_string())
}

/// Generates starter files for `template_id` using a validated `project_name`.
pub fn generate_template_files(
    template_id: &str,
    project_name: &str,
) -> Result<GeneratedTemplate, String> {
    let safe_name = sanitize_project_name(project_name)?;
    let crate_ident = safe_name.replace(['-', '.'], "_").to_ascii_lowercase();

    let files = match template_id {
        "rust-crate" => vec![
            TemplateFile {
                relative_path: "Cargo.toml".to_string(),
                content: format!(
                    "[package]\nname = \"{}\"\nversion = \"0.1.0\"\nedition = \"2021\"\n",
                    crate_ident
                ),
            },
            TemplateFile {
                relative_path: "src/lib.rs".to_string(),
                content: format!(
                    "//! {} core library.\n\npub fn greet(name: &str) -> String {{\n    format!(\"Hello, {{}}!\", name)\n}}\n\n#[cfg(test)]\nmod tests {{\n    use super::*;\n\n    #[test]\n    fn greets_user() {{\n        assert_eq!(greet(\"Xbox\"), \"Hello, Xbox!\");\n    }}\n}}\n",
                    safe_name
                ),
            },
            TemplateFile {
                relative_path: "src/main.rs".to_string(),
                content: format!(
                    "fn main() {{\n    println!(\"{{}}\", {}::greet(\"XENON Studio\"));\n}}\n",
                    crate_ident
                ),
            },
            TemplateFile {
                relative_path: "README.md".to_string(),
                content: format!(
                    "# {}\n\nCreated inside **XENON Studio** (Rust template).\nBuild & test remotely with GitHub Actions.\n",
                    safe_name
                ),
            },
        ],
        "csharp-uwp" => vec![
            TemplateFile {
                relative_path: "MainPage.xaml".to_string(),
                content: format!(
                    "<Page\n    x:Class=\"{}.MainPage\"\n    xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\n    xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">\n    <Grid Background=\"#0B0D12\">\n        <TextBlock Text=\"{}\" FontSize=\"28\" Foreground=\"#E8ECF4\" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" />\n    </Grid>\n</Page>\n",
                    crate_ident, safe_name
                ),
            },
            TemplateFile {
                relative_path: "MainPage.xaml.cs".to_string(),
                content: format!(
                    "using Windows.UI.Xaml.Controls;\n\nnamespace {}\n{{\n    public sealed partial class MainPage : Page\n    {{\n        public MainPage()\n        {{\n            this.InitializeComponent();\n        }}\n    }}\n}}\n",
                    crate_ident
                ),
            },
            TemplateFile {
                relative_path: "README.md".to_string(),
                content: format!(
                    "# {}\n\nNative UWP / WinUI 2.8 Xbox page scaffold.\nCompile via GitHub Actions `windows-2022`.\n",
                    safe_name
                ),
            },
        ],
        "web-ts" => vec![
            TemplateFile {
                relative_path: "index.html".to_string(),
                content: format!(
                    "<!doctype html>\n<html lang=\"en\">\n<head>\n  <meta charset=\"utf-8\" />\n  <title>{}</title>\n  <link rel=\"stylesheet\" href=\"styles.css\" />\n</head>\n<body>\n  <main id=\"app\">{}</main>\n  <script src=\"src/app.ts\"></script>\n</body>\n</html>\n",
                    safe_name, safe_name
                ),
            },
            TemplateFile {
                relative_path: "styles.css".to_string(),
                content: "body {\n  background: #0b0d12;\n  color: #e8ecf4;\n  font-family: sans-serif;\n}\n".to_string(),
            },
            TemplateFile {
                relative_path: "src/app.ts".to_string(),
                content: format!(
                    "export const projectName = \"{}\";\n\nexport function init(): string {{\n  return `Ready: ${{projectName}}`;\n}}\n",
                    safe_name
                ),
            },
            TemplateFile {
                relative_path: "package.json".to_string(),
                content: format!(
                    "{{\n  \"name\": \"{}\",\n  \"version\": \"0.1.0\",\n  \"private\": true\n}}\n",
                    crate_ident
                ),
            },
            TemplateFile {
                relative_path: "README.md".to_string(),
                content: format!("# {}\n\nWeb TypeScript starter project.\n", safe_name),
            },
        ],
        "python-app" => vec![
            TemplateFile {
                relative_path: "main.py".to_string(),
                content: format!(
                    "from xenon_utils import banner\n\nif __name__ == \"__main__\":\n    print(banner(\"{}\"))\n",
                    safe_name
                ),
            },
            TemplateFile {
                relative_path: "xenon_utils.py".to_string(),
                content: "def banner(title: str) -> str:\n    return f\"[XENON] {title}\"\n".to_string(),
            },
            TemplateFile {
                relative_path: "README.md".to_string(),
                content: format!("# {}\n\nPython starter project.\n", safe_name),
            },
        ],
        "general-source" => vec![
            TemplateFile {
                relative_path: "README.md".to_string(),
                content: format!("# {}\n\nGeneral XENON Studio project.\n", safe_name),
            },
            TemplateFile {
                relative_path: "notes.md".to_string(),
                content: "# Notes\n\n- Capture objectives, plans, and agent tasks here.\n".to_string(),
            },
        ],
        other => return Err(format!("Unknown template id: {}", other)),
    };

    Ok(GeneratedTemplate {
        template_id: template_id.to_string(),
        project_name: safe_name,
        files,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn generates_rust_template_and_rejects_traversal() {
        assert_eq!(list_templates().len(), 5);
        let gen = generate_template_files("rust-crate", "Xenon-Demo").expect("template");
        assert_eq!(gen.files.len(), 4);
        assert!(gen.files.iter().any(|f| f.relative_path == "Cargo.toml"));
        assert!(generate_template_files("rust-crate", "../escape").is_err());
        assert!(generate_template_files("missing", "demo").is_err());
    }
}

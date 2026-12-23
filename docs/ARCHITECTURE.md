# XENON Studio — Technical Architecture (`v0.3.0`)

## 1. Architectural Principles

1. **Xbox-first, standalone**: No PC backend, no remote desktop, no streamed UI. Application logic, orchestration, storage, and UI run natively on Xbox Series S / X (`x64`).
2. **Dual-layer architecture**:
   - **UI Layer**: Native C# **UWP XAML + WinUI 2.8** (`Microsoft.UI.Xaml` 2.8.6, `LangVersion=7.3`, `MinVersion=10.0.17763.0`) using **XENON Architectural Instrument** 4-layer styling, `Windows.UI.Composition` entrance transitions (`ReducedMotion` aware), and Xbox `XYFocus` + mouse/keyboard support. Zero `WebView2`, zero `ThemeShadow`.
   - **Core Engine**: **Rust** (`xenon_core` `v0.3.0`, `x86_64-uwp-windows-msvc`, `panic = "abort"`, `catch_unwind` FFI guards) exposing 10 self-tested subsystems through a versioned JSON/C-ABI boundary.
3. **Resilient local storage**: All state files use serialized atomic temp-file writes (`.tmp` → `.bak` → replace) in `ApplicationData.LocalFolder`, with SHA-256 integrity checks on checkpoints (50/project cap) and ZIP import/export.

## 2. Subsystems Overview

### Rust Core (`src/Core/xenon_core/`)
| Module | Responsibility |
| :--- | :--- |
| `diff.rs` | Flat contiguous `Vec<u32>` LCS diff engine & unified patch generator |
| `syntax.rs` | Multi-language UTF-16 syntax lexer (lifetimes, triple quotes, template strings) |
| `symbols.rs` | Symbol outline extractor, UTF-16 bracket matching, whitespace/indentation formatter |
| `templates.rs` | 5 starter project templates with path sanitization |
| `permissions.rs` | Granular policy engine, snapshots, capped audit log (500), strips `CredentialAccess` on restore |
| `agents.rs` | Stateful `OrchestrationEngine`: custom agents CRUD, Task DAG (DFS cycle detection + Kahn sort), inter-agent comms (200 cap), prompt templates, versioned snapshots |
| `context.rs` | Token-budgeted relevant file selector |
| `terminal.rs` | Quote-aware internal interpreter, unified `COMMAND_SPECS`, `terminal.suggest`, `diff`/`checkpoints`/`tasks`, decorative `neofetch` |
| `ffi.rs` | Safe C-ABI entrypoint with `catch_unwind(AssertUnwindSafe(...))` |

### UWP Services (`src/UI/XenonStudio.Xbox/Services/`)
| Service | Responsibility |
| :--- | :--- |
| `JsonHelpers.cs` | Null-safe WinRT `Windows.Data.Json` accessors (`.NET Native` safe) |
| `SettingsService.cs` | Atomic preferences (`xenon_state.json`), presets, densities, `ReducedMotion`, Gemini/GitHub/Portal config |
| `SecretsService.cs` | `Windows.Security.Credentials.PasswordVault` wrapper (`TryGetCredential`) |
| `WorkspaceService.cs` | Workspace/project CRUD, recursive folder move/rename, favorites/recents (`workspace_meta.json`), SHA-256 indexed checkpoints, orchestration snapshot, crash-recovery drafts |
| `PortabilityService.cs` | Picker-free ZIP export/import (`LocalFolder/exports` + optional USB mirror) with zip-slip & SHA-256 validation |
| `ActivityService.cs` | Atomic unified notifications & activity timeline (`xenon_activity.json`, 200 cap) |
| `GeminiDiscoveryService.cs` | Live `GET /v1beta/models` discovery |
| `GeminiChatService.cs` | Unary & cancellable SSE streaming (`IInputStream` + UTF-8 decoder), explicit file-disclosure gate, real `usageMetadata` history |
| `GitHubService.cs` | PAT + OAuth Device Flow, repos, branches, commits, issues, PRs, Actions runs |
| `DevicePortalService.cs` | Optional LAN client with private-LAN self-signed TLS opt-in guard, CSRF handshake, apps/launch/stop/history |
| `CompositionEffects.cs` | UWP `17763+` `Windows.UI.Composition` entrance transitions |
| `DiffCodeExtractor.cs` | Fenced code proposal extractor & colorized unified diff renderer |
| `LocalDiagnosticsService.cs` | LocalFolder R/W, PasswordVault, network checks, and `diagnostics.log` |

## 3. Sandbox & External Integrations

- **`broadFileSystemAccess` unsupported**: workspaces stay in `LocalFolder` with optional `removableStorage` USB mirroring.
- **No local compilers inside AppContainer**: builds and tests execute on GitHub Actions (`ubuntu-latest` + `windows-2022`).
- **Gemini Cloud Disclosure**: project files are never transmitted unless explicitly authorized via `ContentDialog`.
- **Device Portal Security**: self-signed cert bypass is refused for non-private IP hosts and never enabled by default.
- **Phase 1 Xbox Series S validation** remains explicitly **OPEN** pending final physical console confirmation.

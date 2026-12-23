# RA — Technical Architecture (`v0.4.0`)

## 1. Architectural Principles

1. **Xbox-first, standalone**: No PC backend, no remote desktop, no streamed UI. Logic, orchestration, storage, and UI run natively on Xbox Series S / X (`x64`).
2. **Unified Two-Mode Shell**: **Chat Mode** (default launch) and **Professional Mode** (8 domains) live inside one native `MainPage` sharing identical projects, conversations, agents, settings, and services.
3. **Preserved Technical Compatibility**:
   - Package Identity stays `Name="XENONStudio.Xbox"`, `Publisher="CN=XENON-Studio-Dev"` so CI signing (`CERT_SUBJECT` in `build-xbox-uwp.yml`) and Xbox Device Portal deployments remain compatible.
   - C# namespace (`XenonStudio.Xbox`) and native Rust DLL (`xenon_core.dll`) stay intact while all user-facing identity is **`RA`** (`v0.4.0.0`).
4. **Xbox UWP Startup Safety (proven live on `0.3.1.0`)**:
   - Radial `XYFocus*` links wired strictly in C# `OnPageLoaded` (no forward XAML `{Binding ElementName=...}`).
   - `IsFocusEngagementEnabled="True"` used ONLY on `RichEditBox` (never on `TextBox` or `PasswordBox`).
   - No `TabFocusNavigation="Cycle"` on `Border` containers.
   - Synchronous `App.WriteBootLog` (`LocalState/boot_log.txt`) traces `[BOOT 1]` through `[BOOT 10]`.
   - Zero `WebView2` control references and zero 1903-only `ThemeShadow`.

## 2. Subsystems Overview

### Rust Core (`src/Core/xenon_core/` `v0.4.0`)
| Module | Responsibility |
| :--- | :--- |
| `diff.rs` | Flat contiguous `Vec<u32>` LCS diff engine & unified patch generator |
| `syntax.rs` | Multi-language UTF-16 syntax lexer |
| `symbols.rs` | Symbol outline extractor, UTF-16 bracket matching, formatter |
| `templates.rs` | 5 starter project templates with path sanitization |
| `permissions.rs` | Granular policy engine, snapshots, capped audit log (500) |
| `agents.rs` | Stateful `OrchestrationEngine`: custom agents, Task DAG (cycle detection + Kahn sort), comms log, prompt templates |
| `context.rs` | Token-budgeted relevant file selector |
| `terminal.rs` | Quote-aware internal interpreter, `terminal.suggest`, `diff`/`checkpoints`/`tasks`, RA Ultraviolet Voltage `neofetch` |
| `ffi.rs` | Safe C-ABI entrypoint with `catch_unwind` guard |

### UWP Services (`src/UI/XenonStudio.Xbox/Services/`)
| Service | Responsibility |
| :--- | :--- |
| `ConversationService.cs` | **New in RA v0.4.0** — atomic `.tmp`/`.bak` persistence of `ConversationSession`s (`ra_conversations.json`, 40-session cap) |
| `SettingsService.cs` | Atomic preferences (`xenon_state.json`), including `active_mode` (`chat`/`pro`) and `active_conversation_id` |
| `DiffCodeExtractor.cs` | Editorial markdown renderer (`RenderMessageContent`: prose + recessed code wells with `Copier` & `Diff`) + colorized unified diff renderer |
| `JsonHelpers.cs` | Null-safe WinRT `Windows.Data.Json` helpers (`.NET Native` safe) |
| `SecretsService.cs` | `PasswordVault` wrapper |
| `WorkspaceService.cs` | Workspaces/projects CRUD, recursive move/rename, favorites/recents, SHA-256 checkpoints (50/proj cap), recovery drafts |
| `PortabilityService.cs` | ZIP export/import (Local + optional USB mirror) |
| `ActivityService.cs` | Unified activity timeline (`xenon_activity.json`, 200 cap) |
| `GeminiDiscoveryService.cs` | Live `GET /v1beta/models` discovery |
| `GeminiChatService.cs` | Unary & cancellable SSE streaming + explicit file-disclosure dialog + real token history |
| `GitHubService.cs` | PAT + OAuth Device Flow, commits, issues, PRs, Actions runs |
| `DevicePortalService.cs` | LAN Device Portal client (private-LAN self-signed opt-in, CSRF, list/launch/stop, history) |
| `CompositionEffects.cs` | UWP `17763+` `Windows.UI.Composition` entrance transitions |
| `LocalDiagnosticsService.cs` | LocalFolder R/W, PasswordVault, network checks, `diagnostics.log` |

## 3. Verification Levels (Honest Separation)

1. Static validation (`python3 scripts/verify_repo.py`)
2. Rust CI (`ubuntu-latest`: `fmt`, `clippy`, `cargo test`)
3. Windows UWP x64 packaging (`windows-2022`: `xenon_core.dll` + Release MSIX)
4. Live Device Portal install, launch & `boot_log.txt` inspection (`[BOOT 1..10]`)
5. Physical visual & controller confirmation on Xbox Series S (**Phase 1 kept OPEN until user confirms**)

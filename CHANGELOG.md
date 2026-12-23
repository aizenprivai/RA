# Changelog

All notable changes to **XENON Studio** are documented in this file.
Format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and [Semantic Versioning](https://semver.org/).

## [0.3.0-alpha.1] — 2026-12-23

### Added
- **AI-First Conversational Entry & Progressive Disclosure (Claude Code–inspired)**:
  - Launches directly into a calm, centered **Hero AI Composer** (**State 0** — no dashboard clutter, collapsible navigation rail toggled via `☰` / `Ctrl+B` / `GamepadView`, automatic focus on `HomePromptBox` for Xbox controllers).
  - Integrated inline composer controls directly around the prompt: **Agent Mode** (`ComposerAgentCombo` backed by Rust `OrchestrationEngine`), **Model selector** (`ComposerModelBtn` cycling discovered Gemini models), **Permission Posture** (`ComposerPermBtn` cycling `Demander` / `Session` / `Lecture seule` via real `permissions.decide`), **Project Context toggle** (`ComposerContextBtn` still enforcing explicit `ContentDialog` disclosure), quick prompt template picker, and 4 starter intent chips.
  - Once a conversation begins (**State 1**), progressively reveals the chronological streaming conversation thread, active session header bar (live agent badge, task status, real cumulative tokens, `Nouvelle session`), and the **Progressive Tool Drawer** with 4 recessed tabs (`Diff IA`, `Projet`, `Terminal`, `Activité`) — automatically focusing `Diff IA` whenever Gemini proposes a fenced code block.
  - Every prompt launched creates and transitions a genuine task inside Rust `OrchestrationEngine`, updating top-bar agent pills and the visual DAG canvas live.
- **XENON Architectural Instrument Design Language (`Themes/XenonCockpit.xaml`)**:
  - 4 spatial layers built strictly with UWP `10.0.17763+` native brushes (zero `ThemeShadow`, zero `WebView2`, zero `Inter`): **Atmospheric Horizon Wash** (overhead glow synced to real app state), **Machined Recessed Wells** (editor, terminal, diff viewer, DAG canvas, telemetry strip), **Beveled Anodized Panels** (specular rims on rails, inspector, instrument bezels), and **Frosted Acrylic Overlays**.
  - Added 3 adjustable information densities (**TV** / **Studio** / **Compact**) and a **`ReducedMotion`** toggle powering lightweight `Windows.UI.Composition` entrance transitions (`CompositionEffects.cs`).
- **Professional Software Design Patterns**:
  - **4 Adaptive Workspace Presets** (`Mission` | `Code` | `Orchestrate` | `Terminal`) in a recessed segmented bezel in the TopBar.
  - **Mission Control Telemetry Strip** (`HomeView`): live clickable readouts for active project, Rust checks, checkpoint budget, DAG task readiness, real Gemini tokens, and network state.
  - **Interactive AI Change Review** (`DiffCodeExtractor.cs`): detects fenced code blocks in Gemini responses, renders colorized unified diffs vs active file, applies with SHA-256 checkpoint, or rejects cleanly.
  - **Visual Task Dependency Graph Canvas** (`AgentsView`): topological depth layout with stepped orthogonal `Polyline` signal wires, port terminals, and clickable LED-status task nodes.
  - **Universal Searchable Command Palette** (`Y` / `Ctrl+K`): indexes all 11 views, 4 presets, real actions, and every file in the active project.
  - **Contextual Inspector**: adapts telemetry and 3 quick-action buttons to the active view, with progressive disclosure for Xbox sandbox boundaries.
  - **System Observability Meters & Filterable Timeline** (`DiagnosticsView`): real measured Rust checks, checkpoint budget (`N/50`), Gemini volume, and category filters (`Tout`/`IA`/`WS`/`Backup`/`Sys`).
- **Rust Core Engine `v0.3.0` (`src/Core/xenon_core/`)**:
  - New `symbols.rs` (symbol outline extractor, UTF-16 bracket matching, formatter).
  - Stateful `OrchestrationEngine` (`agents.rs`) with persistent custom agents CRUD, Task DAG cycle detection & Kahn sort, inter-agent comms summary, prompt templates, and versioned snapshot/restore.
  - Enhanced `terminal.rs` (quote-aware parser, unified `COMMAND_SPECS`, `terminal.suggest`, `diff`/`checkpoints`/`tasks`), `diff.rs` (flat `u32` DP buffer), `syntax.rs` (lifetimes, triple-quotes, templates), `permissions.rs` (policy snapshots & capped audit log), `ffi.rs` (`catch_unwind` guard), and **10/10** health checks.
- **UWP `v0.3.0.0` Services & Integrations**:
  - `JsonHelpers.cs`, `ActivityService.cs`, `GeminiChatService.cs` (unary + cancellable SSE streaming + explicit file disclosure dialog + real token history), `GitHubService.cs` (PAT + OAuth Device Flow + repos/branches/commits/issues/PRs/Actions), `DevicePortalService.cs` (strict private-LAN self-signed TLS opt-in + CSRF handshake + apps/launch/stop/history).
  - Upgraded `WorkspaceService.cs` (project delete, recursive folder move/rename, favorites/recents, SHA-256 indexed checkpoints with integrity-verified restore, orchestration persistence), `SettingsService.cs`, and `XenonCoreBridge.cs` (fixed `{passed}/{total}` count, `[In]` marshaling, NUL rejection, full v0.3.0 command wrappers).
  - Fixed UWP `.resw` keys to valid `Uid.Property` format (`fr-FR` / `en-US` 100% parity) with live runtime language switching, TV overscan safe-area padding on Xbox, and modal focus cycling.

### Fixed
- Resolved all `cargo fmt --check` diffs across 7 Rust source files from Milestone 1 CI run `51209264693`.
- Fixed `XenonCockpit.xaml` amber gradient stop hex spacing.
- **Phase 1 Xbox Series S validation remains explicitly OPEN** pending final physical confirmation.

## [0.2.0-alpha.1] — 2026-12-23

### Added
- **Phase 2 & Phase 3 — Xenon Cockpit Shell, Reliability, Native Code Studio & Personality**:
  - Recorded initial Xbox Series S launch report (4 diagnostic cards **OK**, controller responsive); **Phase 1 remains open pending final physical confirmation**.
  - **Horizon Synchrone**, **Cockpit Zen** (`LT+RT` / `Ctrl+Shift+Z`), decorative colored **`neofetch`**, atomic `.tmp`/`.bak` settings & file saves, crash-recovery drafts, Local/USB ZIP export/import, and `GET /v1beta/models` Gemini discovery.

## [0.1.0-alpha.1] — 2026-12-23

### Added
- **Phase 1 Technical Validation & Foundation**: Rust core engine, WinUI 2.8 UWP `x64` shell, GitHub Actions CI/CD, and Termux deployment scripts.

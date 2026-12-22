# XENON Studio — Roadmap

Each phase ends with measurable, verifiable completion criteria.

## Phase 1 — Technical Validation & Foundation *(in progress)*
- [x] Official repository structure, architecture docs, design tokens, and Git hygiene.
- [x] UWP-safe Rust core engine (`xenon_core`) with FFI contract, core subsystems, and tests.
- [x] Native UWP WinUI 2.8 `x64` shell ("Xenon Cockpit") with FR/EN parity, `XYFocus`, radial overlay, and graceful Rust bridge diagnostics.
- [x] GitHub Actions workflows (`ubuntu-latest` Rust CI + `windows-2022` Rust UWP + MSBuild MSIX packaging).
- [x] Termux Device Portal deployment CLI (`scripts/xbox_deploy.py`) with TLS fingerprint pinning.
- [ ] First green `ci-core-rust` and `build-xbox-uwp` GitHub Actions runs on remote repository `aizenprivai/XENON-Studio`.
- [ ] First successful sideload install & launch on Xbox Series S with `xenon_core_health_check` reporting `ok: true`.

## Phase 2 — Xenon Cockpit Shell & Platform Foundation
- Full persistent workspace/theme/density/language settings in `LocalFolder`.
- `PasswordVault` credential manager UI (Gemini API key, GitHub token, Device Portal config).
- Full Acrylic/Composition motion polish (120–180ms curves, opaque fallback toggle).
- Complete multi-section navigation shell (Home, Workspace, Projects, Agent Center, Code Studio, Terminal, GitHub, AI Providers, Diagnostics, Settings).

## Phase 3 — Workspaces, Projects & Native Code Studio
- Full workspace CRUD inside `LocalFolder` + USB import/export via `removableStorage` pickers.
- Multi-language project templates (Rust, C#/UWP, Web HTML/CSS/JS/TS, Python, generic).
- Native XAML/Composition Code Studio wired to Rust `syntax.rs` tokenizer (tabs, line numbers, find/replace, bracket matching, undo/redo, `Y` inline AI edit).
- Session restoration of open workspaces, projects, and editor tabs.

## Phase 4 — Gemini AI & Autonomous Multi-Agent System
- Official Google Gemini REST client with dynamic model discovery (`GET /v1beta/models`), SSE streaming, cancellation, retry, and real usage/token dashboard.
- Adaptive Main Agent + 7 specialized agents wired to Rust `agents.rs`, `context.rs`, and `permissions.rs`.
- AI-driven custom agent creation and declarative sandboxed Skill/Plugin loader.
- Parallel conversation tabs with searchable per-project history.

## Phase 5 — Diffs, Checkpoints, Terminal & Portability
- Interactive side-by-side/unified Diff viewer (*Accept All / Per File / Reject*) wired to Rust `diff.rs`.
- Automatic checkpoints before agent writes + crash-safe recovery & restore points.
- Persistent task timeline UI with expandable logs and retry/cancel controls.
- Full internal terminal connected to real workspace storage.
- Validated ZIP import/export and workspace backup/restore with metadata.

## Phase 6 — GitHub Integration & Cloud Workflows
- GitHub OAuth Device Flow (mobile-friendly approval, zero local server).
- Repo browsing/creation, commits, branches, push/pull, diffs, Issues, and PRs.
- GitHub Actions workflow monitoring and artifact retrieval directly in-app.

## Phase 7 — Xbox Device Portal & Controller Mastery
- Integrated optional Device Portal client (connectivity, device info, installed apps, deploy/launch/stop, diagnostics/logs, configurable IP).
- Final TV/monitor tuning on Xbox Series S and Series X.

## Phase 8 — Reliability, Offline Mode, Security & Performance
- End-to-end offline operation verification and clear online-service badges.
- Crash recovery, interrupted-operation safeguards, and secret-exposure audit.
- Memory and 60fps frame-pacing profiling on Xbox Series S.

## Phase 9 — Release V1
- Complete user & developer documentation, final release workflow, signed package, and project handover.

# Changelog

All notable changes to **XENON Studio** are documented in this file.
Format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and [Semantic Versioning](https://semver.org/).

## [0.2.0-alpha.1] — 2026-12-23

### Added
- **Phase 2 & Phase 3 — Xenon Cockpit Shell, Workspaces, Native Code Studio & Personality**:
  - Verified Phase 1 on real Xbox Series S hardware (all 4 diagnostic cards **OK** including `xenon_core.dll`, controller working).
  - **Horizon Synchrone**: calm 2px top-edge living telemetry bar reacting to idle, agent activity, save/test success, and warnings.
  - **Mode Cockpit Zen** (`LT+RT` / `Ctrl+Shift+Z` / rail & radial menu): hides chrome smoothly for distraction-free focus.
  - **Decorative `neofetch` command** inside the internal terminal: custom geometric XENON ASCII prism with `RichTextBlock` color spans and TV-readable layout (zero OS probing).
  - **Rust Core Engine (`xenon_core`)**: UTF-16 token spans + extension language detection (`syntax.rs`), 5 project starter templates with path sanitization (`templates.rs`), live workspace `TerminalState` with `mkdir`/`touch`/`cd` hints (`terminal.rs`), and 7/7 health checks.
  - **Real UWP Services**: `SettingsService` (`xenon_state.json` persistence + FR/EN + TV/Compact density + Acrylic toggle), `SecretsService` (`PasswordVault` for Gemini/GitHub/Portal), `WorkspaceService` (`LocalFolder` CRUD, search, automatic restore checkpoints), `PortabilityService` (validated ZIP import/export with SHA-256 metadata and zip-slip protection), `GeminiDiscoveryService` (live `GET /v1beta/models`), and `LocalDiagnosticsService` log viewer.
  - **9-Section Shell**: AI Center, Workspaces & Projects, native `RichEditBox` Code Studio (UTF-16 Rust highlighting, tabs, line numbers, undo/redo, find/replace, `Ctrl+S`), Agent Center (roster, custom agent creator, plugin validator), colored Terminal, AI Providers, GitHub, Diagnostics, and Settings.

## [0.1.0-alpha.1] — 2026-12-23

### Added
- **Phase 1 Technical Validation & Foundation**:
  - Repository structure, Git identity (`swa17448`), `.gitignore`, documentation (`README.md`, `ROADMAP.md`, `docs/ARCHITECTURE.md`, `docs/DESIGN_SYSTEM.md`, `docs/XBOX_DEV_MODE.md`), and GitHub issue templates.
  - **Rust Core Engine (`src/Core/xenon_core/`)**:
    - Safe C-ABI FFI layer (`xenon_core_version`, `xenon_core_health_check`, `xenon_core_dispatch_json`, `xenon_core_free_string`).
    - Line-based LCS diff engine, multi-language syntax tokenizer, granular permission policy engine, adaptive multi-agent registry with dynamic custom agents & declarative Skill/Plugin validation, token-budgeted AI context selector, and honest internal terminal interpreter.
    - Unit tests across every module plus end-to-end integration tests.
  - **Native Xbox UWP Application (`src/UI/XenonStudio.Xbox/`)**:
    - `XenonStudio.sln` and classic UWP `.csproj` targeting `x64`, Windows SDK `10.0.19041.0` (min `10.0.17763.0`), `Microsoft.NETCore.UniversalWindowsPlatform` 6.2.14, and WinUI 2.8 (`Microsoft.UI.Xaml` 2.8.6).
    - Xenon Cockpit design system resource dictionary (`Themes/XenonCockpit.xaml`), FR/EN `.resw` localization with 100% key parity, generated PNG brand assets, `Package.appxmanifest` with `internetClient`, `privateNetworkClientServer`, and `removableStorage` file-type associations.
    - Safe P/Invoke bridge (`XenonCoreBridge.cs`) with graceful fallback diagnostics if `xenon_core.dll` is unavailable.
    - Local diagnostics service (`LocalDiagnosticsService.cs`) validating `LocalFolder`, `PasswordVault`, device family, and network state.
    - Xenon Cockpit shell (`MainPage.xaml`) with discreet pulsing top-bar agent pills, `XYFocus` gamepad navigation (`LB/RB`, `Y`, `Menu` radial overlay), keyboard shortcuts, Phase 1 validation panel, and interactive internal terminal tester.
  - **GitHub Actions CI/CD**:
    - `ci-core-rust.yml` (`ubuntu-latest`): formatting, Clippy, and tests.
    - `build-xbox-uwp.yml` (`windows-2022`): Rust `x86_64-uwp-windows-msvc` nightly `-Z build-std` compilation, MSBuild `x64` Release UWP packaging, ephemeral self-signed dev cert signing (never uploaded), and artifact publishing.
  - **Termux Mobile Tooling (`scripts/`)**:
    - `scripts/generate_assets.py`: pure stdlib PNG generator for Xbox UWP assets.
    - `scripts/xbox_deploy.py`: pure stdlib Xbox Device Portal REST API deployment CLI with explicit TLS fingerprint pinning.
    - `scripts/verify_repo.py`: static validator for XML/XAML/manifest/resw parity, asset integrity, secret hygiene, and Python scripts.

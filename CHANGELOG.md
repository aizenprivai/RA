# Changelog

All notable changes to **XENON Studio** are documented in this file.
Format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and [Semantic Versioning](https://semver.org/).

## [0.2.0-alpha.1] — 2026-12-23

### Added
- **Phase 2 & Phase 3 — Xenon Cockpit Shell, Reliability, Native Code Studio & Personality**:
  - Recorded initial Xbox Series S launch report (4 diagnostic cards **OK**, controller responsive); **Phase 1 remains open pending final physical confirmation**.
  - **Horizon Synchrone**: calm 2px top-edge living telemetry bar reacting to real app states (idle, busy, success pulse, warning/recovery).
  - **Mode Cockpit Zen** (`LT+RT` / `Ctrl+Shift+Z` / rail & radial menu): hides chrome smoothly for distraction-free focus.
  - **Decorative `neofetch` command** inside the internal terminal: custom geometric XENON ASCII prism with `RichTextBlock` color spans and TV-readable layout (zero OS probing).
  - **Rust Core Engine (`xenon_core`)**: UTF-16 token spans + extension language detection (`syntax.rs`), 5 project starter templates with path sanitization (`templates.rs`), live workspace `TerminalState` with `mkdir`/`touch`/`cd` hints (`terminal.rs`), and 7/7 health checks.
  - **Reliability & Xbox-native Portability**: serialized atomic settings saves with `.bak` recovery (`SettingsService`), atomic temp-file source writes & crash-recovery draft storage (`WorkspaceService`), async `OnSuspending` deferral flush (`App.xaml.cs`), cross-project tab isolation (`EditorTabState.WorkspaceId`/`ProjectName`), `IsFocusEngagementEnabled="True"` on Code Studio `RichEditBox`, and picker-free ZIP export/import via `LocalFolder/exports` + optional `KnownFolders.RemovableDevices` USB mirror with zip-slip & SHA-256 verification (`PortabilityService`).
  - **9-Section Shell**: explicit separation between implemented features (Workspaces, native Code Studio, colored Terminal, `PasswordVault` + live Gemini `GET /v1beta/models`, Diagnostics log viewer, Settings) and pending phases (stateless Agent Center schema validator -> Phase 4, GitHub OAuth/sync -> Phase 6, in-app Device Portal -> Phase 7).
  - Applied strict **2 Quiet Colors + 1 Loud Color** design language (Obsidian `#0B0D12` + Cool Mist/Slate `#E6EAF2`/`#8F99AD`/`#586174` + sole Electric Blue accent `#38A1FF`; safety amber/coral reserved for warnings/delete only) across `XenonCockpit.xaml`, `MainPage.xaml`, `neofetch`, and generated PNG assets.
  - Fixed XAML `WMC9997` parse error on `PluginJsonBox` default JSON string and `rustfmt` formatting.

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

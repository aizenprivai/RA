# Changelog

All notable changes to **RA** (formerly *XENON Studio*) are documented in this file.
Format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added — RA-X-2.2 Real GGUF Readiness (Desktop-Validated, Xbox validation pending)
- Added official GGUF **Q5_0** (22 B/32) and **Q8_0** (34 B/32) DP4A GEMV shaders (`rax_gguf_q5_0_gemv_sm64.hlsl`, `rax_gguf_q8_0_gemv_sm64.hlsl`) with aligned-load helpers and D3D12 PSO/offload dispatch.
- Added Q5_0/Q8_0 dequantization, CPU/GPU MatVec, activation-simulation and self-test parity coverage; total **5 quantized kernels** (`Q4_0`, `Q5_0`, `Q8_0`, `Q4_K`, `Q6_K`) across 15/15 synthetic matrices (`kernel_max_exact_err = 0.000002`).
- Replaced greedy tokenization with byte-level GPT-2 **BPE merges** (`tokenizer.ggml.merges` ranks), special-token matching, tokenizer `add_bos_token` handling, and UTF-8-safe streaming decode.
- Added **ChatML** auto-detection (`chat_format` in engine status) and ChatML prompt formatting in `RaxLocalProvider` / CLI; EOS (`<|im_end|>`) stops generation cleanly.
- Validated on Desktop with real `Qwen2.5-0.5B-Instruct-Q4_K_M.gguf` (24 layers, dim 896, vocab 151,936, mixed Q8_0/Q5_0/Q6_K/Q4_K): coherent completion at `prefill 12.0 tok/s`, `decode 10.7 tok/s` on Intel UHD (`docs/RA_X_BENCHMARKS.md`, Desktop only — NOT Xbox Series S).
- Added automated Xbox validation pipeline: startup `RaxValidationService` consumes `LocalState/run_rax_validation.json`, runs real GPU generation on a GGUF in `LocalState/models/`, and writes strict-checked `LocalState/rax_validation_result.json`; `scripts/xbox_validate.py` and `./xbox validate` handle preflight, deployment, streaming model upload, launch, polling, and evidence download.
- Extended RA-X stream telemetry with `prefill_ms`, `decode_ms`, and `prefill_tok_s`, and surfaced `GpuUsed` plus prefill/decode timings through the bridge and `RaxLocalProvider`.
- Extended `scripts/xbox_deploy.py` with raw/streaming HTTP, LocalAppData folder/file helpers, installed-package resolution, and deployment/launch/stop primitives (stdlib only).
- Local Release x64 `.NET Native` MSIX build verified with `TargetPlatformVersion=10.0.26100.0`; package inspection confirmed `xenon_core.dll`, `rax_probe.dll`, and `rax_engine.dll` at package root (local package is unsigned; use the signed CI artifact for Device Portal deployment).

### Added — RA-X-2.1 Hybrid Q4_K/Q6_K Support
- Added Q4_K and Q6_K DP4A shaders + backend dispatch, Qwen2 attention biases (`attn_q/k/v.bias`) and NeoX split-half RoPE, tied `token_embd` output GPU offload, and Qwen2 architecture metadata (context/heads/embedding) parsing.
- Expanded synthetic self-test to hybrid Q4_K/Q6_K model with per-kernel exact parity checks.

## [0.4.0-alpha.1] — 2026-12-23

### Changed — PROJECT RA Complete Brand & Product Reinvention
- **New Brand Identity — `RA` (Solar Aperture)**:
  - Replaced all user-facing *XENON Studio* branding, tile artwork, splash screen, manifest `DisplayName`/`ShortName`, assembly metadata, and localization resources (`fr-FR` / `en-US`) with **`RA` (`0.4.0.0`)**.
  - Regenerated all 7 Xbox UWP PNG assets via `scripts/generate_assets.py` featuring the geometric **RA — Solar Aperture** emblem (Ink Navy `#171C2C`, Muted Indigo `#45465F` broken orbital ring + corner calibration ticks, Toxic Chartreuse `#B5FF00` upper eclipse crescent, cantilevered monolith ray, and optical-cut solar core).
  - Kept technical Package Identity (`XENONStudio.Xbox`), C# namespace, and native Rust library (`xenon_core.dll`) unchanged for CI signing and Xbox tooling compatibility.
- **Official Design System — ULTRAVIOLET VOLTAGE (`Themes/RaDesignSystem.xaml`)**:
  - Replaced `Themes/XenonCockpit.xaml` with a strict **70% Ink Navy (`#171C2C`) / 20% Muted Indigo (`#45465F`) / 10% Toxic Chartreuse (`#B5FF00`)** system.
  - Added machined anodized surfaces, specular rims, recessed `#0E121E` wells, atmospheric `RaSolarWashBrush` variants, Toxic Chartreuse controller focus visuals, `Bahnschrift` / `Segoe UI Variable Text` / `Cascadia Mono` typography, and Ultraviolet Voltage syntax colors.
- **Genuine Two-Mode Product Architecture (`Chat` ↔ `Pro`)**:
  - **Chat Mode** (default launch): minimal atmospheric screen with inline vector RA Solar Aperture emblem, quiet context line, and **minimal RA composer** with a **single `+` expandable menu drawer** (file attach toggle, Agent selector, Permission posture, Rust prompt templates, quick jumps), model pill, dynamic context badges, and solid `#B5FF00` `Lancer ↵` CTA.
  - **Editorial Conversation Stream (`DiffCodeExtractor.RenderMessageContent`)**: prose + recessed `#0E121E` code wells with language badge and inline **`Copier`** & **`Diff`** buttons (no oversized message cards).
  - **Persistent Conversation Sessions (`Services/ConversationService.cs`)**: atomic `.tmp`/`.bak` persistence to `LocalFolder/ra_conversations.json` (capped at 40 sessions) with collapsible **Sessions** sidebar (`Ctrl+B` / `GamepadView`).
  - **Collapsible Artifact & Tool Sheet** (`Diff IA` / `Fichiers` / `Terminal` / `Tâche`) right next to the chat stream.
  - **Professional Mode** (8 unified domains): `Projets`, `Code`, `Terminal`, `Agents`, `GitHub`, `Fournisseurs IA`, `Console & Build` (now including live `boot_log.txt` tail!), and `Paramètres` (with genuine TV/Studio/Compact font & rail scaling).
- **Rust Core `v0.4.0` (`src/Core/xenon_core/`)**:
  - Redesigned decorative 9-line `neofetch` ASCII emblem for **RA · Ultraviolet Voltage** with `"volt"` / `"indigo"` span tones and zero OS probing.
- **Preserved Xbox Series S Startup Fixes (from `v0.3.1.0`)**:
  - Kept Radial `XYFocus*` wiring strictly in C# `OnPageLoaded`, zero `IsFocusEngagementEnabled` on `TextBox`/`PasswordBox`, zero `TabFocusNavigation="Cycle"` on `Border`, `_isLoaded` toggle guards, and `App.WriteBootLog` + rethemed `ShowFatalFallback`.

## [0.3.1.0] — 2026-12-23

### Fixed
- Resolved Xbox Series S launch crash by removing forward `{Binding ElementName=...}` `XYFocus*` attributes in `MainPage.xaml` (moved to C# `OnPageLoaded`), removing `IsFocusEngagementEnabled="True"` from `TextBox`/`PasswordBox` (kept only on `RichEditBox`), removing `TabFocusNavigation="Cycle"` from `FindReplaceBar`, and guarding toggle handlers with `_isLoaded`.
- Added synchronous `App.WriteBootLog` (`LocalState/boot_log.txt`) and on-screen TV `App.ShowFatalFallback` diagnostics.
- Verified live on Xbox Series S (`PID 6172`, `[BOOT 1]` through `[BOOT 10] OnPageLoaded complete` in ~2.06 s).

## [0.3.0-alpha.1] — 2026-12-23

### Added
- *(Historical XENON Studio release)* Architectural Instrument theme, AI-first entry, Progressive Tool Drawer, Rust `xenon_core` `v0.3.0` (`symbols.rs`, stateful `OrchestrationEngine`, flat-buffer `diff.rs`), `GeminiChatService` SSE streaming, `GitHubService` OAuth Device Flow, `DevicePortalService`, `ActivityService`, and `CompositionEffects`.

## [0.2.0-alpha.1] — 2026-12-23

### Added
- *(Historical XENON Studio release)* Phase 2/3 foundations: Horizon Synchrone, Cockpit Zen, decorative `neofetch`, atomic `.tmp`/`.bak` persistence, recovery drafts, ZIP portability, and Gemini model discovery.

## [0.1.0-alpha.1] — 2026-12-23

### Added
- *(Historical XENON Studio release)* Phase 1 technical validation: Rust core, WinUI 2.8 UWP `x64` shell, GitHub Actions CI/CD, and Termux deployment scripts.

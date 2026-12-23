# RA

> Autonomous, AI-first, standalone development environment designed natively for **Xbox Series S / X** (Developer Mode).

**RA** (formerly *XENON Studio*) brings a commercial-grade, **ULTRAVIOLET VOLTAGE** development environment directly to Xbox — combining a minimal **Chat Mode** entry inspired by modern AI coding studios with a full 8-domain **Professional Mode** IDE, backed by the native UWP-safe **Rust core engine** (`xenon_core` `v0.4.0`), **Google Gemini** streaming AI, **GitHub / GitHub Actions** cloud compilation, and **Xbox Device Portal** deployment.

---

## Brand & Visual Identity — ULTRAVIOLET VOLTAGE

| Role | Token | Hex | Purpose |
| :--- | :--- | :--- | :--- |
| **Primary Quiet (70%)** | Ink Navy | `#171C2C` *(void `#0E121E`)* | Backgrounds, structural canvas, recessed wells |
| **Secondary Quiet (20%)** | Muted Indigo | `#45465F` | Bezels, architectural layering, borders, inactive states |
| **Dominant Signature (10%)** | Toxic Chartreuse | `#B5FF00` | Primary actions, active mode/tab bars, focus laser, live agent beacon, Solar Aperture logo |

---

## Core Architecture

- **Two Unified Modes (`src/UI/XenonStudio.Xbox/`)**:
  - **Chat Mode (default launch)**: Calm, minimal centered composer over atmospheric `RaSolarWashBrush` with a **single `+` expandable menu** (file attachment toggle, Agent selector, Permission posture cycle, Rust prompt templates, quick jumps), collapsible **Sessions** sidebar backed by atomic `ConversationService`, clean editorial message stream with recessed code wells (`Copier` & `Diff`), and collapsible right **Artifact & Tool Sheet** (`Diff IA` / `Fichiers` / `Terminal` / `Tâche`).
  - **Professional Mode**: 8 art-directed domains sharing identical projects, sessions, agents, and settings (`Projets`, `Code`, `Terminal`, `Agents`, `GitHub`, `Fournisseurs IA`, `Console & Build`, `Paramètres`).
- **Native UI Stack**: C# **UWP XAML + WinUI 2.8** (`x64`), custom **RA Solar Aperture** vector & PNG brand assets, `Windows.UI.Composition` entrance transitions (`ReducedMotion` aware), controller-first `XYFocus` (with Toxic Chartreuse focus laser), **no `WebView2`**, **no 1903-only `ThemeShadow`**.
- **Core Engine (`src/Core/xenon_core/` `v0.4.0`)**: UWP-safe Rust library (`cdylib` + `rlib`, `x86_64-uwp-windows-msvc`, `panic = "abort"`, `catch_unwind` FFI guards) with **10/10** self-tested subsystems (diff, syntax lexer, symbols/brackets/formatter, templates, permissions, stateful `OrchestrationEngine` DAG, context selector, quote-aware internal terminal & RA `neofetch`).
- **Technical Compatibility Note**: Package Identity (`Name="XENONStudio.Xbox"`, `Publisher="CN=XENON-Studio-Dev"`), C# namespace (`XenonStudio.Xbox`), and native DLL (`xenon_core.dll`) are preserved intentionally so CI signing, existing deployments, and Xbox tooling remain compatible. Visible branding, tiles, splash screen, `DisplayName`, and `ShortName` are all **`RA`** (`v0.4.0.0`).
- **Cloud Build (`/.github/workflows/`)**:
  - `ci-core-rust.yml` (`ubuntu-latest`): `cargo fmt`, `clippy`, and `cargo test`.
  - `build-xbox-uwp.yml` (`windows-2022`): compiles `xenon_core.dll` for `x86_64-uwp-windows-msvc`, packages Release `x64` UWP MSIX, signs with an ephemeral CI cert, and publishes `XenonStudio-Xbox-x64`.
- **Mobile Deployment (`./xbox` / `scripts/xbox_deploy.py`)**: Pure Python 3 stdlib CLI for Termux communicating with local Xbox Device Portal (`https://<ip>:11443`).

---

## Honest Xbox UWP Sandbox Limitations

| Capability | Xbox UWP Reality | RA Approach |
| :--- | :--- | :--- |
| Full OS filesystem (`broadFileSystemAccess`) | **Not supported on Xbox** | `ApplicationData.LocalFolder` workspaces + optional `removableStorage` USB mirror |
| Local compilers (`rustc`, `git`, `python`) | **Blocked inside AppContainer** | Cloud compilation & tests via GitHub Actions |
| WinUI 3 / `ThemeShadow` (1903+) | **Unsupported / incompatible with min 17763** | Native **UWP XAML + WinUI 2.8** + `Windows.UI.Composition` |
| WebView2 inside WinUI 2 on Xbox | **Known console crashes** | Pure native XAML (`RichEditBox` + `RichTextBlock`) |
| System-level console control | **Restricted** | Optional local Xbox Device Portal REST API (Developer Mode only) |

---

## Mobile Development Workflow (Termux)

```bash
python3 scripts/verify_repo.py
git push origin main
./xbox pull
./xbox deploy
./xbox validate --preflight-only
./xbox validate --model ~/models/Qwen2.5-0.5B-Instruct-Q4_K_M.gguf
```

---

## Implementation Status (`v0.4.0-alpha.1+`)

| Area | Status |
| :--- | :--- |
| Phase 1 Xbox Series S validation | **OPEN** — initial 4-card OK launch reported; final physical confirmation pending |
| `v0.3.1.0` Xbox startup fix & live `boot_log.txt` proof | **Verified live** (`PID 6172`, `[BOOT 1..10]` in ~2.06 s) |
| **Smoked Glass Observatory** design system (`#171C2C` / `#45465F` / `#B5FF00`) | Compiled locally — Awaiting Xbox validation |
| Rust `xenon_core` v0.4.0 (11/11 self-tests, Release FFI `panic = "unwind"`, enforceable postures, GGUF v2/v3 admission inspector) | Compiled & Tested (30 unit + 7 integration) — CI pending |
| **RA-X-2.2** native UWP AppContainer GGUF transformer engine (`rax_engine.dll` + `rax_probe.dll`, D3D12 `cs_6_4` DP4A Q4_0/Q5_0/Q8_0/Q4_K/Q6_K, byte-level BPE + ChatML, KV cache, live token streaming) | **Desktop-validated** (`Qwen2.5-0.5B-Instruct Q4_K_M` coherent output, 15/15 kernels parity); Xbox validation harness compiled (`RaxValidationService` + `./xbox validate`) — **Awaiting physical Xbox Series S validation** |
| Unified AI Provider Router (`IAiProvider`, multi-turn Gemini + Local RA-X Observatory) | Compiled locally — Awaiting Xbox validation |
| Chat Mode (minimal `+` composer, retry, failure-safe persistence, Cloud/Local switch, Artifact Sheet) | Compiled locally — Awaiting Xbox validation |
| Modular Professional Mode (8 domains across 8 `MainPage.*.cs` partials) | Compiled locally — Awaiting Xbox validation |
| Enforceable `PermissionGuardService` across workspace, terminal, AI diffs, agents, GitHub & Device Portal | Compiled locally — Awaiting Xbox validation |
| Native Code Studio (tabs, 280 ms debounced syntax highlighting, format, symbols, bracket match, recovery) | Compiled locally — Awaiting Xbox validation |
| Autonomous multi-step Agent Execution Loop (`AgentExecutionService`, 8 sandboxed tools + DAG execution) | Compiled locally — Awaiting Xbox validation |
| GitHub REST + OAuth Device Flow + Branch picker + REST Commit/Push + Actions Artifact ZIP download | Compiled locally — Awaiting Xbox validation |
| In-app Xbox Device Portal LAN client (zero hardcoded IP) | Compiled locally — Awaiting Xbox validation |

## Security

- Never commit `.pfx`, `.key`, `.env`, API keys, or Device Portal credentials.
- Runtime secrets on Xbox live exclusively in `Windows.Security.Credentials.PasswordVault`.
- Gemini requests never attach workspace files without explicit user `ContentDialog` approval.
- Device Portal self-signed TLS opt-in is strictly restricted to private LAN IP literals.

# XENON Studio

> Autonomous, AI-first, standalone development environment designed natively for **Xbox Series S / X** (Developer Mode).

XENON Studio combines a native **UWP XAML + WinUI 2.8** shell (**XENON Architectural Instrument**) with a fast, UWP-safe **Rust core engine** (`xenon_core` `v0.3.0`), orchestrated multi-agent AI powered by the official **Google Gemini API**, **GitHub / GitHub Actions** cloud compilation, and **Xbox Device Portal** deployment — engineered from an Android smartphone running **Termux** with **no mandatory physical PC**.

---

## Core Architecture

- **UI Layer (`src/UI/XenonStudio.Xbox/`)**: Native C# UWP + WinUI 2.8 (`x64`), 4-layer **Architectural Instrument** visual language (Atmospheric Horizon Wash, Machined Recessed Wells, Beveled Anodized Panels, Frosted Acrylic Overlays), `Windows.UI.Composition` entrance transitions (`ReducedMotion` toggle), 4 adaptive workspace presets (`Mission` / `Code` / `Orchestrate` / `Terminal`), 3 densities (`TV` / `Studio` / `Compact`), universal searchable palette (`Y` / `Ctrl+K`), contextual inspector, visual Task DAG canvas, `XYFocus` gamepad navigation, and live FR/EN localization. **No WebView2 and no 1903-only `ThemeShadow`**.
- **Core Engine (`src/Core/xenon_core/` `v0.3.0`)**: Pure UWP-safe Rust library (`cdylib` + `rlib`, targeting `x86_64-uwp-windows-msvc` with `panic = "abort"` and `catch_unwind` FFI guards). Exposes **10/10** self-tested subsystems:
  - Flat-buffer LCS diff engine (`diff.rs`)
  - Multi-language UTF-16 syntax lexer (`syntax.rs`)
  - Symbol outline extractor, bracket matching & formatter (`symbols.rs`)
  - 5 project starter templates (`templates.rs`)
  - Permission policy snapshots & capped audit log (`permissions.rs`)
  - Stateful `OrchestrationEngine`: custom agents, Task DAG with cycle detection & Kahn sort, inter-agent comms, prompt templates, plugins (`agents.rs`)
  - Token-budgeted AI context selector (`context.rs`)
  - Quote-aware internal terminal with `terminal.suggest`, `diff`, `checkpoints`, `tasks`, and decorative `neofetch` (`terminal.rs`)
- **Cloud Build (`/.github/workflows/`)**:
  - `ci-core-rust.yml` (`ubuntu-latest`): `cargo fmt`, `clippy`, and `cargo test`.
  - `build-xbox-uwp.yml` (`windows-2022`): compiles `xenon_core.dll` for `x86_64-uwp-windows-msvc`, packages Release `x64` UWP MSIX, signs with an ephemeral CI cert (never uploaded), and publishes `XenonStudio-Xbox-x64`.
- **Mobile Deployment (`./xbox` / `scripts/xbox_deploy.py`)**: Pure Python 3 stdlib CLI for Termux communicating with local Xbox Device Portal (`https://<ip>:11443`).

---

## Honest Xbox UWP Sandbox Limitations

| Capability | Xbox UWP Reality | XENON Studio Approach |
| :--- | :--- | :--- |
| Full OS filesystem (`broadFileSystemAccess`) | **Not supported on Xbox** | `ApplicationData.LocalFolder` workspaces + optional `removableStorage` USB mirror |
| Local compilers (`rustc`, `git`, `python`) | **Blocked inside AppContainer** | Cloud compilation & tests via GitHub Actions |
| WinUI 3 / `ThemeShadow` (1903+) | **Unsupported / incompatible with min 17763** | Native **UWP XAML + WinUI 2.8** + `Windows.UI.Composition` |
| WebView2 inside WinUI 2 on Xbox | **Known console crashes** | Pure native XAML (`RichEditBox` + `RichTextBlock`) |
| System-level console control | **Restricted** | Optional local Xbox Device Portal REST API (Developer Mode only) |

---

## Mobile Development Workflow (Xiaomi 15T / Termux)

```bash
python3 scripts/verify_repo.py
git push origin main
./xbox pull
./xbox deploy
```

---

## Implementation Status (`v0.3.0-alpha.1`)

| Area | Status |
| :--- | :--- |
| Phase 1 Xbox Series S validation | **OPEN** — initial 4-card OK launch reported; final physical confirmation pending |
| Rust `xenon_core` v0.3.0 (10/10 self-tests) | Implemented (CI verified on `ubuntu-latest` + `windows-2022`) |
| Architectural Instrument theme, AI-first conversational entry & Progressive Tool Drawer | Implemented — Awaiting Xbox validation (no FPS guarantee before benchmark) |
| Inline Agent Mode / Model / Permission Posture / Context composer + 4 starter intents | Implemented — Awaiting Xbox validation |
| 4 presets, 3 densities, Composition motion, Contextual Inspector, Universal Palette | Implemented — Awaiting Xbox validation |
| Workspaces CRUD, move/rename, favorites/recents, SHA-256 checkpoints & diff | Implemented — Awaiting Xbox validation |
| Native Code Studio (tabs, syntax, format, symbols, bracket match, recovery) | Implemented — Awaiting Xbox validation |
| Gemini REST/SSE streaming + disclosure + Interactive AI Change Review | Implemented — Awaiting Xbox validation |
| Stateful Agents, Visual Task DAG Canvas, comms, permissions, plugins | Implemented — Awaiting Xbox validation |
| Terminal (history, suggestions, copy, decorative `neofetch`) | Implemented — Awaiting Xbox validation |
| GitHub REST + OAuth Device Flow (repos/commits/issues/PRs/Actions) | Partially implemented (no in-app artifact download / git push) — Awaiting Xbox validation |
| In-app Xbox Device Portal LAN client | Implemented — Awaiting Xbox validation |
| Parallel multi-conversation thread tabs | Planned |

## Security

- Never commit `.pfx`, `.key`, `.env`, API keys, or Device Portal credentials.
- Runtime secrets on Xbox live exclusively in `Windows.Security.Credentials.PasswordVault`.
- Gemini requests never attach workspace files without explicit user `ContentDialog` approval.
- Device Portal self-signed TLS opt-in is strictly restricted to private LAN IP literals.

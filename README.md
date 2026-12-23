# XENON Studio

> Autonomous, AI-first, standalone development environment designed natively for **Xbox Series S / X** (Developer Mode).

XENON Studio combines a native **UWP XAML + WinUI 2.8** shell ("Xenon Cockpit") with a fast, UWP-safe **Rust core engine** (`xenon_core`), orchestrated multi-agent AI powered by the official **Google Gemini API**, **GitHub / GitHub Actions** cloud compilation, and **Xbox Device Portal** deployment — engineered from an Android smartphone running **Termux** with **no mandatory physical PC**.

---

## Core Architecture

- **UI Layer (`src/UI/XenonStudio.Xbox/`)**: Native C# UWP + WinUI 2.8 (`x64`), Acrylic transparency with solid fallback, native XAML `Storyboard` animations (frame-pacing / Composition optimization is a Phase 8 Xbox benchmark target), `XYFocus` gamepad navigation (`Left Stick`, `LB/RB`, `Y`, Radial Menu, `LT+RT` Cockpit Zen), mouse and keyboard support, and bilingual FR/EN resources. **No WebView2** (avoids known Xbox WinUI 2 crashes).
- **Core Engine (`src/Core/xenon_core/`)**: Pure UWP-safe Rust library (`cdylib` + `rlib`, targeting `x86_64-uwp-windows-msvc` with `panic = "abort"`). Exposes a safe JSON/C-ABI boundary for:
  - Line-based LCS diff generation *(UI viewer: Phase 5)*
  - Multi-language syntax tokenization with UTF-16 spans (Rust, C#, JS/TS, Python, HTML/XML/XAML, CSS, JSON, Markdown)
  - Project starter templates (5 languages with path sanitization)
  - Granular permission policy engine & audit log *(UI approval modal: Phase 4)*
  - Agent schema registry & Skill/Plugin manifest validator *(live Gemini execution: Phase 4)*
  - Token-budgeted AI context selector *(live orchestration: Phase 4)*
  - Honest internal terminal interpreter (live workspace commands + decorative colored `neofetch`)
- **Cloud Build (`/.github/workflows/`)**:
  - `ci-core-rust.yml` (`ubuntu-latest`): `cargo fmt`, `clippy`, and `cargo test`.
  - `build-xbox-uwp.yml` (`windows-2022`): compiles `xenon_core.dll` for `x86_64-uwp-windows-msvc`, copies it into the UWP package root, restores NuGet packages, signs with an ephemeral CI cert (or repository secret), builds Release `x64` sideload package, and publishes `XenonStudio-Xbox-x64` artifacts.
- **Mobile Deployment (`scripts/xbox_deploy.py`)**: Pure Python 3 stdlib CLI for Termux communicating with the local Xbox Device Portal REST API (`https://<ip>:11443`, initial default `https://192.168.1.16:11443`), with explicit TLS certificate fingerprint pinning and `auto-` CSRF-compliant authentication.

---

## Honest Xbox UWP Sandbox Limitations

XENON Studio never pretends Xbox supports unrestricted desktop Win32 APIs:

| Capability | Xbox UWP Reality | XENON Studio Approach |
| :--- | :--- | :--- |
| Full OS filesystem (`broadFileSystemAccess`) | **Not supported on Xbox** | `ApplicationData.LocalFolder` workspaces + `removableStorage` USB pickers |
| Local compilers (`rustc`, `git`, `python`) | **Blocked inside AppContainer** | Cloud compilation & tests via GitHub Actions (`windows-2022` / `ubuntu-latest`) |
| WinUI 3 / Windows App SDK | **Not supported on Xbox** | Native **UWP XAML + WinUI 2.8** |
| WebView2 inside WinUI 2 on Xbox | **Known console crashes** | Pure native XAML (`RichEditBox`) Code Studio |
| System-level console control | **Restricted** | Optional local Xbox Device Portal REST API (Developer Mode only) |

---

## Mobile Development Workflow (Xiaomi 15T / Termux)

1. Edit source in `~/projects/XENON-Studio` using Termux / `agy`.
2. Run local verification:
   ```bash
   python3 scripts/generate_assets.py
   python3 scripts/verify_repo.py
   ```
3. Commit and push to GitHub (`main`) to trigger cloud builds & tests.
4. Download the `XenonStudio-Xbox-x64` artifact from GitHub Actions.
5. Deploy directly to Xbox Developer Mode from Termux:
   ```bash
   python3 scripts/xbox_deploy.py config --host https://192.168.1.16:11443
   python3 scripts/xbox_deploy.py info
   ./xbox pull
   ./xbox deploy
   ```

See [docs/XBOX_DEV_MODE.md](docs/XBOX_DEV_MODE.md) for certificate pinning, security practices, and troubleshooting.

---

## Documentation

- [Architecture](docs/ARCHITECTURE.md)
- [Design System — Xenon Cockpit](docs/DESIGN_SYSTEM.md)
- [Xbox Developer Mode & Deployment](docs/XBOX_DEV_MODE.md)
- [Roadmap](ROADMAP.md)
- [Changelog](CHANGELOG.md)

## Security

- Never commit `.pfx`, `.key`, `.env`, API keys, or Device Portal credentials.
- Runtime secrets on Xbox are stored exclusively via `Windows.Security.Credentials.PasswordVault`.
- Gemini models are discovered dynamically via `GET https://generativelanguage.googleapis.com/v1beta/models` — never hardcoded.

## Implementation Status (`v0.2.0-alpha.1`)

| Area | Status |
| :--- | :--- |
| Phase 1 Xbox validation | **OPEN** — initial 4-card OK launch reported; final physical confirmation pending |
| Shell, Horizon Synchrone, Cockpit Zen | Implemented (XAML `Storyboard`; no Xbox FPS benchmark yet) |
| Atomic settings & file saves + crash recovery drafts | Implemented (`LocalFolder` `.tmp`/`.bak` + suspend flush) |
| Workspaces, 5 Rust templates, native Code Studio | Implemented (UTF-16 syntax highlighting, tabs, find/replace, undo/redo) |
| Xbox-native ZIP export/import (Local + USB mirror) | Implemented (zip-slip + SHA-256 verification on import) |
| Decorative terminal `neofetch` | Implemented (purely aesthetic, zero OS probing) |
| Gemini `PasswordVault` + `GET /v1beta/models` | Implemented |
| Gemini chat, SSE streaming, live multi-agent execution | Planned — Phase 4 |
| Diff viewer UI, checkpoint restore UI | Planned — Phase 5 |
| GitHub OAuth Device Flow, branches, PRs, Actions monitor | Planned — Phase 6 |
| In-app Xbox Device Portal client | Planned — Phase 7 (Termux `./xbox` CLI works today) |

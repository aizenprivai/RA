# RA

> Local-first, Xbox-first AI development environment engineered natively for **Xbox Series S / X** (Developer Mode) — powered by **RA-X**, our custom Direct3D 12 GPU inference engine.

**RA** unites three deeply integrated pillars inside a single **Smoked Glass Observatory** interface built for a television and an Xbox controller:

1. **Chat** — Centered minimal AI workspace (`Construisez le futur`) with persistent project-grouped conversations, unified Local-first / Cloud model selector, downward `+` tools flyout (project context, split terminal, read-only code viewer, system prompt), streaming responses, diff review, and 3-choice autonomy permissions (`Demander` / `Toujours autoriser` / `Refuser`).
2. **Terminal** — Real workspace-connected execution environment with filesystem navigation, file management, command history, 4 selectable **RA ASCII Art** banners (`Observatory`, `Monolith`, `Aperture`, `Cybergrid`), and live Split Terminal mode alongside Chat.
3. **Local AI (RA-X)** — Native Xbox UWP GGUF inference engine with Direct3D 12 `FL 11_0` / Shader Model 6.4 **DP4A** compute kernels, **100% GPU offload** on Xbox Series S (`SraKmd_arden`), CPU/GPU/Auto selection, HuggingFace GGUF search & streaming downloader, Series S / Series X compatibility catalog, and real hardware telemetry.

---

## Visual Identity — Smoked Glass Observatory

| Role | Token | Hex | Purpose |
| :--- | :--- | :--- | :--- |
| **Primary Quiet (~70%)** | Ink Navy | `#171C2C` *(void `#0E121E`)* | Atmospheric smoked canvas, recessed wells |
| **Secondary Quiet (~20%)** | Muted Indigo | `#45465F` | Translucent layers, specular borders, section eyebrows |
| **Dominant Signature (≤10%)** | Toxic Chartreuse | `#B5FF00` | Primary CTAs, active pillar, active GPU status, controller focus laser |

---

## Physical Xbox Series S Benchmarks (`RA-X 3.2`, `SraKmd_arden`)

Verified directly on a physical **Xbox Series S (500 GB, Developer Mode, Game designation)** at `ctx=2048` with `D3D_FEATURE_LEVEL_11_0`, **Shader Model 6.4 DP4A**, fixed Wave64, Dedicated Compute Queue, UMA, **3,801 MB** GPU budget, **136.4–145.2 GB/s** measured `DEFAULT` heap peak bandwidth, **Full-GPU Single-Command-List execution**, 2-row Wave64 `Q8_0`, vectorized Wave32 `Q5_0`, vectorized `Load4` 64-weight `Q6_K`/`Q4_K`, and parallel zero-barrier `RMSNorm+Q8` (3-run medians):

| Model (Official HuggingFace GGUF) | Engine | Size | GPU Offload | Prefill | Decode | TTFT | GPU Mem | Peak RAM | Result |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| **`Qwen2.5-0.5B-Instruct` (`Q4_K_M`)** | **RA-X 3.2** | 469 MB | **100%** (169/169) | **251.81 tok/s** | **104.55 tok/s** | **147 ms** | 446 MB | 1,097 MB | **PASS (11/11)** |
| **`Qwen2.5-Coder-1.5B-Instruct` (`Q4_K_M`)** | **RA-X 3.2** | 1.04 GB | **100%** (197/197) | **115.44 tok/s** | **59.42 tok/s** | **346 ms** | 1,076 MB | 2,342 MB | **PASS (11/11)** |
| `Qwen2.5-0.5B-Instruct` (`Q4_K_M`) | RA-X 3.1 | 469 MB | 100% (169/169) | 225.62 tok/s | 97.84 tok/s | 164 ms | 447 MB | 1,097 MB | PASS (11/11) |
| `Qwen2.5-0.5B-Instruct` (`Q4_K_M`) | RA-X 3.0 | 469 MB | 100% (169/169) | 101.15 tok/s | 57.27 tok/s | 366 ms | 447 MB | 1,097 MB | PASS (11/11) |
| `Qwen2.5-0.5B-Instruct` (`Q4_K_M`) | RA-X 2.2 | 469 MB | 100% (169/169) | 41.21 tok/s | 34.29 tok/s | — | 390 MB | 1,077 MB | PASS (11/11) |
| `Qwen2.5-Coder-1.5B-Instruct` (`Q4_K_M`) | RA-X 2.2 | 1.04 GB | 100% (197/197) | 18.03 tok/s | 16.36 tok/s | — | 954 MB | 2,303 MB | PASS (11/11) |

See [docs/RA_X_BENCHMARKS.md](docs/RA_X_BENCHMARKS.md) for full hardware telemetry and test methodology.

---

## Architecture Overview

- **Xbox UWP Shell (`src/UI/XenonStudio.Xbox/`)**: C# 7.3, WinUI 2.8.6, `.NET Native` compatible, Target SDK `10.0.19041.0` (Min `10.0.17763.0`), `Windows.UI.Composition` launch intro & subtle transitions (`ReducedMotion` aware), controller-first `XYFocus`, radial menu (`Menu`), quiet bottom-left shortcut capsules, and tiny pulsing bottom-right agent indicators. **Zero `WebView2`**, **zero `ThemeShadow`**.
- **RA-X Inference Engine (`src/Core/rax_engine/`, `src/Core/rax_probe/`)**: Native C++20/D3D12 UWP-safe engine (`rax_engine.dll` + `rax_probe.dll`) with HLSL `cs_6_4` DP4A kernels (`Q4_0`, `Q5_0`, `Q8_0`, `Q4_K`, `Q6_K`), byte-level BPE + ChatML tokenizer, KV-cache, streaming token callbacks, and automatic CPU fallback.
- **Rust Core (`src/Core/xenon_core/` `v0.4.0`)**: UWP-safe Rust library (`x86_64-uwp-windows-msvc`, `catch_unwind` FFI guards) powering diffs, syntax lexing, permissions, orchestration DAG, workspace templates, GGUF header inspection, and the internal terminal.
- **Technical Compatibility Note**: Package Identity (`Name="XENONStudio.Xbox"`, `Publisher="CN=XENON-Studio-Dev"`), C# namespace (`XenonStudio.Xbox`), and native DLLs (`xenon_core.dll`, `rax_engine.dll`, `rax_probe.dll`) are preserved intentionally for Xbox signing and tooling compatibility. All user-facing branding, icon, splash screen, `DisplayName`, and `ShortName` are **`RA`** (`v0.4.0.0`).
- **Deployment & Validation (`scripts/`)**:
  - `scripts/verify_repo.py`: Static XAML/XML/manifest/FR-EN/PNG/secret verification.
  - `scripts/xbox_deploy.py`: Pure Python 3 Xbox Device Portal CLI (TLS pinning, CSRF, deploy, launch, stop, uninstall, LocalState file transfer).
  - `scripts/xbox_validate.py`: Automated end-to-end physical Xbox RA-X model validation harness.

---

## Honest Xbox UWP Sandbox Limitations

| Capability | Xbox UWP Reality | RA Approach |
| :--- | :--- | :--- |
| Full OS filesystem (`broadFileSystemAccess`) | **Not supported on Xbox** | `ApplicationData.LocalFolder` workspaces + optional `removableStorage` USB mirror |
| Local OS compilers (`rustc`, `git`, `python`) | **Blocked inside AppContainer** | Workspace-connected internal terminal + GitHub / GitHub Actions integration |
| D3D12 Feature Level `12_0` / `11_1` | **Rejected (`0x887A0004`) on `SraKmd_arden` UWP** | Negotiate `FL 12_0 → 11_1 → 11_0` (exposes SM 6.4 DP4A + 3,801 MB UMA GPU) |
| WinUI 3 / `ThemeShadow` / `WebView2` | **Unsupported / unstable on Xbox UWP** | Pure native **UWP XAML + WinUI 2.8.6** + `Windows.UI.Composition` |

---

## Implementation Status (`v0.4.0`)

| Area | Status |
| :--- | :--- |
| **3-Pillar Smoked Glass Observatory UI** (Chat · Terminal · Local AI + Settings) | **Tested on Xbox Series S** (`[BOOT 1..10]` in ~2.9s, 0 errors) |
| **RA-X 2.2 D3D12 GPU Engine** (`FL 11_0`, SM 6.4 DP4A, 100% GPU offload) | **Tested on Xbox Series S** (`Qwen2.5-0.5B` 34.29 tok/s, `Qwen2.5-Coder-1.5B` 16.36 tok/s) |
| **HuggingFace GGUF Store & Streaming Downloader** (Series S / X presets + optional HF token) | **Implemented & Tested on Xbox Series S** |
| **Chat Experience** (`Construisez le futur`, centered empty composer, downward `+` flyout, persistent Projects→Conversations tree) | **Tested on Xbox Series S** |
| **Terminal & Split Terminal** (4 RA ASCII art styles, workspace commands, live side-by-side chat dock) | **Tested on Xbox Series S** |
| **UX/UI Design Laws & Principles Pass** (Fitts, Gestalt Proximity, Von Restorff, WCAG 10-foot TV, Status Toast) | **Tested on Xbox Series S** |
| **Rust Core `xenon_core` v0.4.0** (11/11 self-tests, permissions, orchestration DAG) | **Compiled, Tested & Running on Xbox Series S** |
| **Cloud AI (Gemini) + GitHub + Device Portal** | **Implemented & Compiled** (secondary to Local AI) |

---

## Security

- Never commit `.pfx`, `.cer`, `.key`, `.env`, API keys, or Device Portal credentials.
- Development signing certificates live strictly outside Git (`~/.config/xenon-studio/signing/`).
- Runtime secrets on Xbox live exclusively in `Windows.Security.Credentials.PasswordVault`.
- Workspace modifications follow explicit `Demander` / `Toujours autoriser` (revocable in 1 click) / `Refuser` permissions.

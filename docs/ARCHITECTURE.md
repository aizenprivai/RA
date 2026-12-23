# XENON Studio — Technical Architecture

## 1. Architectural Principles

1. **Xbox-first, standalone**: No PC backend, no remote desktop, no streamed UI. Application logic, orchestration, storage, and UI run natively on Xbox Series S / X (`x64`).
2. **Dual-layer performance architecture**:
   - **UI Layer**: Native C# **UWP XAML + WinUI 2.8** (`Microsoft.UI.Xaml` 2.8.6) with Acrylic transparency (solid fallback), native XAML `Storyboard` animations (frame-pacing / `Windows.UI.Composition` profiling is a **Phase 8** Xbox benchmark target), and Xbox `XYFocus` + mouse/keyboard support.
   - **Core Engine**: **Rust** (`xenon_core`, `x86_64-uwp-windows-msvc` target, `panic = "abort"`) for fast diffing, multi-language syntax lexing, permission enforcement, agent/task state machines, context budgeting, and internal terminal execution.
3. **Clean FFI Boundary**: The UI talks to `xenon_core.dll` through a single versioned C-ABI JSON router (`xenon_core_dispatch_json`) plus `xenon_core_version`, `xenon_core_health_check`, and `xenon_core_free_string`.
4. **Honest fallback strategy**: `x86_64-uwp-windows-msvc` is a Rust Tier-3 target requiring nightly + `-Z build-std=std,panic_abort`. Because the entire UI boundary is isolated in `XenonCoreBridge.cs`, Phase 1 validates real CI compilation and Xbox runtime loading before building heavy UI features on top. If an insurmountable OS blocker occurs, the same contract can be implemented in C++/WinRT or native C# without rewriting the UI layer.

## 2. System Diagram

```text
┌──────────────────────────────────────────────────────────────────────┐
│                   XENON Studio (UWP MSIX/APPX x64)                   │
├──────────────────────────────────────────────────────────────────────┤
│  UI Layer — C# UWP XAML + WinUI 2.8 (no WebView2)                    │
│  · Xenon Cockpit Shell, Acrylic, XAML Storyboard, Radial Menu        │
│  · XYFocus Gamepad (Left Stick / LB-RB / Y / Menu) + Mouse/Keyboard  │
│  · WinRT Adapters: LocalFolder, removableStorage, PasswordVault      │
├───────────────────────────────────┬──────────────────────────────────┤
│   P/Invoke C-ABI (XenonCoreBridge)│   Graceful fallback diagnostics  │
├───────────────────────────────────┴──────────────────────────────────┤
│  Core Engine — Rust (`xenon_core.dll`, x86_64-uwp-windows-msvc)      │
│  · diff.rs        — Line-based LCS diffs & unified patch formatting  │
│  · syntax.rs      — Multi-language tokenizer with exact spans        │
│  · permissions.rs — AllowOnce / AllowSession / Deny + audit log      │
│  · agents.rs      — Adaptive Main + 7 specialized + custom + skills  │
│  · context.rs     — Token-budgeted relevant file selector            │
│  · terminal.rs    — Honest internal command interpreter              │
└──────────────────────────────────────────────────────────────────────┘
        ▲                                              ▲
        │ Git push from Termux (Xiaomi 15T)            │ HTTPS LAN (Dev Mode)
        ▼                                              ▼
┌───────────────────────────────┐      ┌───────────────────────────────┐
│  GitHub + GitHub Actions      │      │  Xbox Device Portal           │
│  · ubuntu-latest: fmt/clippy/ │      │  Default: 192.168.1.16:11443  │
│    cargo test                 │      │  (configurable, optional)     │
│  · windows-2022: Rust UWP +   │      │  · Upload & install MSIX x64  │
│    MSBuild + MSIX signing     │      │  · Launch, stop, diagnostics  │
└───────────────────────────────┘      └───────────────────────────────┘
```

## 3. Sandbox & Platform Reality (Xbox Developer Mode)

Per official Microsoft Learn documentation:
- **`broadFileSystemAccess` is unsupported on Xbox.** XENON Studio stores workspaces in `ApplicationData.LocalFolder` and supports external USB drives via `DeviceCapability Name="removableStorage"` with explicit `uap:FileTypeAssociation` entries and system pickers.
- **WinUI 3 / Windows App SDK is unsupported on Xbox.** UWP XAML + WinUI 2.8 is the modern native UI framework supported on console.
- **WebView2 inside WinUI 2 on Xbox has known console crash issues.** Zero WebView2 components are referenced.
- **Process execution is restricted in AppContainer.** Native desktop compilers (`rustc`, `git`, `python`, `cmd`) cannot be spawned inside the Xbox app. The internal terminal clearly labels internal commands `[internal]` and delegates real builds/tests to GitHub Actions.
- **Local secrets** (Gemini API key, GitHub OAuth token, Device Portal credentials) must be stored in `Windows.Security.Credentials.PasswordVault` — never in source code, settings JSON, or logs.

## 4. External Integrations

- **Google Gemini API**: Official REST API (`https://generativelanguage.googleapis.com/v1beta/`). Model list discovery (`GET /v1beta/models`, `x-goog-api-key`) is **[Implemented]**. Unary `generateContent`, SSE `streamGenerateContent?alt=sse`, and real usage tracking are **[Planned — Phase 4]**.
- **GitHub API**: OAuth **Device Flow** and repo/Actions sync are **[Planned — Phase 6]** (`PasswordVault` token storage works today).
- **Xbox Device Portal**: Optional LAN integration (`scripts/xbox_deploy.py` + `./xbox` CLI **[Implemented]**; in-app client **[Planned — Phase 7]**).

## 5. C-ABI Contract (`xenon_core.dll`)

All exported symbols use `#[no_mangle] pub extern "C"` (`CallingConvention.Cdecl`):

| Symbol | Signature | Behavior |
| :--- | :--- | :--- |
| `xenon_core_version` | `() -> *mut c_char` | Returns heap-allocated UTF-8 crate version string |
| `xenon_core_health_check` | `() -> *mut c_char` | Runs self-tests across all 7 Rust subsystems (`diff`, `syntax`, `permissions`, `agents`, `context`, `terminal`, `templates`) and returns JSON report |
| `xenon_core_dispatch_json` | `(*const c_char) -> *mut c_char` | Dispatches `{"command": "...", "payload": {...}}` and returns `{"ok": bool, ...}` |
| `xenon_core_free_string` | `(*mut c_char)` | Safely frees strings allocated by `xenon_core` |

Every returned non-null pointer **must** be released via `xenon_core_free_string`. Panics abort cleanly (`panic = "abort"`) and never unwind across FFI.

# RA — Engineering Execution Plan

> **Master Implementation Roadmap for RA (Xbox Series S · UWP WinUI 2.8 · Rust Core · RA-X Inference Engine)**
>
> Last updated: `2026-12-23` · Baseline commit: `2bbd940` (`v0.4.0-alpha.1`)

---

## 1. Truthful Status Taxonomy

Every capability in this plan uses one of six non-interchangeable labels:

| Label | Definition |
| :--- | :--- |
| **Implemented in source** | Code exists in the repository; not yet verified by build/CI. |
| **Compiled** | Built locally on Windows 11 with MSBuild / Cargo with 0 errors. |
| **CI validated** | Passed GitHub Actions (`ci-core-rust.yml` and/or `build-xbox-uwp.yml`). |
| **Tested on Xbox** | Deployed and physically verified on Xbox Series S Developer Mode hardware. |
| **Prototype** | Experimental PoC or benchmark harness; not production-integrated. |
| **Planned** | Designed and sequenced; implementation not yet started. |

---

## 2. Verified Baseline Audit (`2bbd940`)

### 2.1 Development Environment Verified (Windows 11)
- **Rust**: `rustc 1.100.0`, `cargo 1.100.0`, `rustfmt`, `clippy` (`stable-x86_64-pc-windows-msvc`) — `cargo fmt --check`, `cargo clippy --all-targets -- -D warnings`, and `cargo test` (24 unit + 5 integration) **PASS**.
- **Visual Studio / MSBuild**: Visual Studio 2022 Build Tools `17.14.42`, MSBuild `17.14.60`, UWP XAML targets + `.NET Native` Framework 1.3 / Runtime 1.4, Windows SDK `10.0.26100.0` — local Debug x64 MSIX build (`TargetPlatformVersion=10.0.26100.0`, preserving `10.0.19041.0` csproj default for CI/Xbox) **PASS**; local unsigned Release x64 `.NET Native` MSIX build also **PASS** and packages `xenon_core.dll`, `rax_probe.dll`, and `rax_engine.dll` at root (CI signing still required for sideload).
- **Static verification**: `python scripts/verify_repo.py` — **PASS** (0 errors; 40 FR/EN `.resw` keys, 7 PNG assets, 19 C# files wired in `.csproj`).
- **Host hardware note**: Dev PC is Intel Pentium Gold 7505 (2C/4T) + Intel UHD Graphics. Any desktop RA-X benchmark results **must** be labeled `Desktop (Pentium Gold 7505 / Intel UHD)` and strictly separated from Xbox Series S (Zen 2 / RDNA 2 20 CU) measurements.

### 2.2 Technical Constraints (Non-Negotiable)
- Xbox UWP (`Windows.Universal`), **WinUI 2.8.6**, **C# 7.3**, **.NET Native** (Release x64).
- Target SDK `10.0.19041.0`, Min SDK `10.0.17763.0`.
- Explicit `.csproj` file registration for every `.cs`, `.xaml`, resource dictionary, and `.resw`.
- Zero `WebView2`, zero 1903-only `ThemeShadow`, zero `IsFocusEngagementEnabled="True"` on `TextBox`/`PasswordBox`, zero forward `{Binding ElementName=...}` `XYFocus*` links in XAML.
- Preserved technical identity (`Name="XENONStudio.Xbox"`, `Publisher="CN=XENON-Studio-Dev"`, namespace `XenonStudio.Xbox`, native `xenon_core.dll`) with user-facing identity **RA**.
- Existing atomic `.tmp`/`.bak` persistence formats (`xenon_state.json`, `ra_conversations.json`, `xenon_activity.json`, `gemini_history.json`, `device_portal_history.json`, `xenon_orchestration.json`) preserved with backward compatibility.

### 2.3 Verified Codebase Findings (from Direct Source Audit)
1. **Rust FFI panic handling broken in Release**: `src/Core/xenon_core/Cargo.toml` sets `panic = "abort"` and `build-xbox-uwp.yml` builds with `-Z build-std=std,panic_abort`, rendering `catch_unwind` in `ffi.rs` inert in Release builds.
2. **Permission posture not enforced & cycling bug**: `OnCyclePermissionPostureClick` sends `"deny"` when cycling back to `"ask"`, `PermissionPolicy` lacks posture/reset semantics, and `MainPage.xaml.cs` never evaluates `permissions.check` before file edits, deletions, AI diff apply, GitHub writes, or Device Portal actions.
3. **Chat cancellation/failure loses conversation state**: `SendGeminiPromptAsync` only calls `ConversationService.SaveSessionAsync` on `result.Ok`; cancelled or failed turns are never persisted (losing both the user prompt and partial streamed output).
4. **Model discovery persistence missing**: `_discoveredModels` is purely in-memory; restarting RA or going offline empties the list.
5. **Lifecycle cleanup incomplete**: `MainPage` subscribes to `Window.Current.Activated` and `ActivityService.EntryRecorded` without `Unloaded` cleanup, leaks `_autoSaveTimer` on reload, and does not safely cancel/dispose `_geminiCts`/`_githubCts`.
6. **Hardcoded Device Portal IP**: `"https://192.168.1.16:11443"` is hardcoded in `StudioModels.cs`, `SettingsService.cs`, and `MainPage.xaml.cs`.
7. **Monolithic UI code-behind**: `MainPage.xaml.cs` is 3,538 lines (single partial class owning all 10+ domains).
8. **Single-turn Gemini requests**: `GeminiChatService` only sends the latest prompt string without conversation history turns.
9. **Agent orchestration is state-tracking only**: Rust DAG and comms work cleanly, but no autonomous tool-calling execution loop exists yet.
10. **Editor performance**: `OnCodeEditorTextChanged` calls `UpdateLineNumbers` and `RebuildEditorTabsStrip` on every keystroke; syntax highlighting is full-document synchronous.
11. **Terminal framing**: Internal workspace command emulator (`terminal.rs`), not an OS shell — must stay honest and clearly labeled.
12. **GitHub integration gaps**: Missing branch selector, file/tree browsing, REST commit/push, and Actions artifact download.
13. **Design evolution needed**: Current `RaDesignSystem.xaml` is clean flat-anodized Ultraviolet Voltage; needs evolution into **Smoked Glass Observatory** bold premium glassmorphism while strictly preserving Ink Navy (`#171C2C`, 70%), Muted Indigo (`#45465F`, 20%), and Toxic Chartreuse (`#B5FF00`, ≤10%).

---

## 3. RA-X Technical Feasibility Assessment (Xbox Series S)

### 3.1 Hardware & UWP AppContainer Reality (Verified via Microsoft Docs & MIT `gianlucamazza/xllama` Reference Audit)
- **CPU**: AMD Zen 2 (8C/16T hardware; UWP Dev Mode thread & bandwidth ceiling ~12–13 GB/s effective CPU DRAM bandwidth).
- **GPU**: Custom AMD RDNA 2, 20 CUs, 10 GB GDDR6 Unified Memory Architecture (`UMA=1`, `CacheCoherentUMA=1`, **Shader Model 6.4+** with `dot4add_i8packed` hardware DP4A).
- **No NPU** on Xbox Series S; **no Vulkan**, **no JIT (`PAGE_EXECUTE_*`)**, **no runtime `dlopen`** of unsigned DLLs inside Xbox AppContainer.
- **Critical Memory Budget Finding**:
  - Standard UWP **App Mode** is capped at **~1 GB RAM** (insufficient for local LLMs).
  - **Game Mode** (`<rescap:Capability Name="expandedResources" />` + package designated as *Game* in Xbox Dev Mode / Device Portal) unlocks **~5 GB total RAM** and a measured **3,801 MB GPU budget** (`QueryVideoMemoryInfo(LOCAL).Budget`).
- **Empirical Backend Comparison (from `xllama` MIT Series S measurements)**:
  - **DirectML (`DirectML.dll` ≤ 1.15.x)**: Unsuitable as primary low-bit decode engine — `MatMulNBits` is non-fused (`DML_DEQUANTIZE` INT4→FP16 + FP16 GEMM), collapsing SmolLM2-360M INT4 decode to ~8.8 tok/s (vs 68 tok/s CPU INT4) and lacking cross-turn KV cache reuse.
  - **Custom Direct3D 12 Compute Shaders (`cs_6_4` HLSL + `dot4add_i8packed`)**: Achieves **143.06 GB/s packed Q4_K GEMV** headless and **118.7 GB/s inside the XAML UI process** alongside the compositor (~60.8 µs round-trip median).
    - **Crucial UMA nuance**: Even with `CacheCoherentUMA=1`, CPU-visible `UPLOAD`/`CUSTOM` heaps read at only ~57.8 GB/s (0.40× `DEFAULT` heap). **Model weights must be placed in `DEFAULT` heaps**; only small activations cross upload/readback buffers.
    - **Measured Series S throughput baseline (`xllama`)**: LFM2.5-1.2B Q4_0 = **79.8 tok/s** (D3D12 GPU) vs 41.7 tok/s (CPU), 861 MB RAM; LFM2-2.6B Q4_K_M = **39.0 tok/s** (D3D12 GPU) vs 19.1 tok/s (CPU), 1,705 MB RAM; Qwen2.5-Coder-1.5B Q4_K_M = **27.5 tok/s** (CPU), 1,171 MB RAM; LFM2.5-8B-A1B MoE UD-IQ3_S = **14.5 tok/s** (CPU), 3,553 MB RAM.
  - **Storage / I/O**: UWP `mmap` provides no benefit for GGUF in AppContainer (buffered heap reads + D3D12 upload win); per-file 2 GB boundaries and local disk quotas must be respected; NVMe SSD expert streaming is viable for sparse MoE models.

### 3.2 RA-X Engineering Strategy
RA-X will **not** be a superficial wrapper around stock `llama.cpp`, nor a speculative rewrite without measurements. It follows a strict **benchmark-gated progression**:
1. **Probe first (`RA-X-0`)**: Build a minimal native UWP D3D12 compute probe (`rax_probe`) measuring real device capabilities (SM 6.4+, UMA, `QueryVideoMemoryInfo`), `DEFAULT` vs `UPLOAD` heap bandwidth, and in-XAML sync latency.
2. **Kernel micro-benchmarks (`RA-X-1`)**: Benchmark custom HLSL `cs_6_4` quantized GEMV (`Q4_0`, `Q4_K`, `Q6_K` using `dot4add_i8packed`) against CPU AVX2 baseline; verify numerical parity (float32 reference tolerance).
3. **Minimal inference & baseline comparison (`RA-X-2`)**: Compare a minimal GGUF inference loop and fused D3D12 compute ops (RMSNorm+Mul, SwiGLU, Q8 activation quant, RoPE, Flash Decode, KV-cache quantization, hybrid CPU/GPU scheduling) against the `llama.cpp` / `xllama` baseline. Only promote custom kernels that deliver measurable speed or memory wins.
4. **First-class RA integration (`RA-X-3`)**: Integrate RA-X behind RA's unified `IAiProvider` interface (Phase P2), with local model catalog, resumable SHA-256 verified downloads into `LocalFolder/models/`, memory admission checks against live Xbox budgets, streaming chat, agent execution, and live tok/s + VRAM/RAM telemetry.

---

## 4. Integrated Dependency Map & Phase Ordering

```
P1 (Core Correctness, Lifecycle, FFI Panic Safety, Enforceable Permissions)
 │
 ├──► P2 (Unified AI Provider Architecture, Multi-Turn Chat, Local/Cloud Routing)
 │     │
 │     ├──► P3 (Architecture Decomposition — Split MainPage.xaml.cs into Controllers)
 │     │     │
 │     │     ├──► P5 (Real Autonomous Agent Execution Loop & Sandboxed Tools)
 │     │     ├──► P6 (Code Studio Performance & Workspace Console Polish)
 │     │     └──► P7 (GitHub & Device Portal Completions)
 │     │
 │     └──► P4 (RA-X Research, D3D12 Compute PoC, Benchmarks & Local AI Runtime)
 │           │
 │           └──► feeds Local AI Provider into P2 Router, P5 Agents & P8 Local AI UI
 │
 └──► P8 ("Smoked Glass Observatory" Bold Premium Glassmorphism Redesign)
       │
       └──► P9 (Performance Profiling, Controller UX & Physical Xbox Series S Validation)
```

*Note: New UI introduced during P1–P7 already follows Smoked Glass Observatory principles (70/20/10 palette, layered translucent depth, ten-foot controller focus), preparing cleanly for the full P8 visual pass.*

---

## 5. Phased Execution Plan & Acceptance Criteria

### Phase P1 — Core Correctness, Lifecycle Safety, Rust FFI Panic Safety & Enforceable Permissions *(Compiled — Milestone 1 complete, CI & Xbox validation pending)*
- **Rust Core (`src/Core/xenon_core/`)**:
  - [x] Changed `[profile.release]` `panic = "unwind"` in `Cargo.toml` and `-Z build-std=std,panic_unwind` in `.github/workflows/build-xbox-uwp.yml` so `ffi.rs` `catch_unwind` actively protects Release builds.
  - [x] Enhanced `ffi.rs` panic capture & added explicit FFI panic-guard unit tests (verified in both Debug and `--release`).
  - [x] Added `ApprovalChoice::Reset`, `PermissionPosture` (`ask` / `session` / `readonly`), `permissions.posture`, and `permissions.reset` commands in `permissions.rs` and `lib.rs` with unit & integration tests.
- **UWP Services & Lifecycle (`src/UI/XenonStudio.Xbox/`)**:
  - [x] Added `Services/PermissionGuardService.cs` (registered in `.csproj`) and wired `XenonCoreBridge.CheckPermission`, `ApplyPermissionPosture`, `ResetPermission`.
  - [x] Enforced `PermissionGuardService` across AI diff apply, file/folder create, rename/move, file/project delete, editor save in read-only mode, full & sheet terminal mutating commands (`mkdir`/`touch`), GitHub issue creation, and Device Portal launch/stop.
  - [x] Fixed `OnCyclePermissionPostureClick` to call `ApplyPermissionPosture` (eliminating the `"ask"` → `"deny"` bug).
  - [x] Fixed chat persistence in `SendGeminiPromptAsync`: user turn persisted immediately; cancelled (with partial streamed text) and failed turns persisted so conversations are never lost.
  - [x] Persisted discovered Gemini models atomically to `LocalFolder/gemini_models_cache.json` and hydrated on startup.
  - [x] Removed hardcoded `"https://192.168.1.16:11443"` default across `StudioModels.cs`, `SettingsService.cs`, `MainPage.xaml`, and `MainPage.xaml.cs`.
  - [x] Completed `MainPage` `Unloaded` & `FlushBeforeSuspendAsync` cleanup (unsubscribe `Window.Current.Activated` & `ActivityService.EntryRecorded`, stop `_autoSaveTimer`, cancel/dispose `_geminiCts` and `_githubCts`, safe `try/catch` in `async void` handlers).
- **Verification**:
  - Rust: `cargo fmt --check`, `cargo clippy --all-targets -- -D warnings`, `cargo test` (Debug + Release: 28 unit + 6 integration tests) — **PASS**.
  - Static: `python scripts/verify_repo.py` — **PASS (0 errors)**.
  - UWP: Local MSBuild Debug + Release x64 builds (`TargetPlatformVersion=10.0.26100.0`) — **Compiled (0 errors)**; Release MSIX verified to contain `xenon_core.dll`, `rax_probe.dll`, `rax_engine.dll`.
  - CI & Physical Xbox Series S testing — **Pending**.

### Phase P2 — Unified AI Provider Architecture & Multi-Turn Chat Reliability *(Compiled — Milestone 2 complete, CI & Xbox validation pending)*
- [x] Introduced `Services/AI/IAiProvider.cs`, `AiProviderModels.cs`, `AiRouterService.cs`, `GeminiAiProvider.cs`, `RaxLocalProvider.cs`, and `Interop/RaxEngineBridge.cs` (all registered in `.csproj`).
- [x] Added multi-turn conversation history (`HistoryTurns`) to `GeminiChatService.cs` + `AiRouterService.BuildHistoryTurns(...)` (token-bounded alternating `user`/`model` turns, skipping cancelled/error markers).
- [x] Added **Retry last prompt** (`HeaderRetryBtn`), real `tok/s` telemetry on completed responses, and **Cloud Gemini ↔ Local RA-X** provider toggle (`DrawerProviderBtn` + `LOCAL · RA-X` badge) in Chat Mode.
- [x] Added `ActiveAiProvider` & `SelectedLocalModel` to `AppSettings` and `SettingsService` with full backward compatibility.

### Phase P3 — Application Architecture & Maintainability *(Compiled — Milestone 3 complete)*
- [x] Decomposed monolithic `MainPage.xaml.cs` (3,983 lines → 662 lines) into 8 cohesive domain partials (`MainPage.xaml.cs`, `MainPage.Chat.cs`, `MainPage.Navigation.cs`, `MainPage.Workspace.cs`, `MainPage.CodeStudio.cs`, `MainPage.Agents.cs`, `MainPage.Terminal.cs`, `MainPage.Integrations.cs`), all explicitly registered in `XenonStudio.Xbox.csproj` with zero behavioral regressions.

### Phase P4 — RA-X Xbox-Native Inference Engine & Local AI Runtime *(In Progress — Stage P4.1 Prototype Compiled & Benchmarked on Desktop)*
- **Stage P4.1 (`RA-X-0` Probe & Q4_0 DP4A Micro-Benchmark)** *(Prototype — Compiled & Desktop-benchmarked; Xbox validation pending)*:
  - [x] Built `src/Core/rax_probe/` with HLSL `cs_6_0` bandwidth stream, `cs_6_0` Q4_0 fallback, and `cs_6_4` `dot4add_i8packed` Q4_0 × Q8_0 GEMV shaders + strict UWP AppContainer `rax_probe.dll` (verified zero desktop `KERNEL32.dll`/`VCRUNTIME140.dll` imports via `dumpbin`) + `rax_probe_cli.exe`.
  - [x] Wired `RaxEngineBridge.RunHardwareProbe()` into `RaxLocalProvider` and `Console & Build → Diagnostics`, and added CI staging in `.github/workflows/build-xbox-uwp.yml`.
  - [x] Recorded reproducible Desktop baseline (`docs/RA_X_BENCHMARKS.md`: `14.796 GB/s` / `47.346 GFLOP/s` Q4_0 DP4A GEMV on Intel UHD, `q4_parity_ok = true`, `max_abs_err = 0.000011`).
  - [ ] Physical Xbox Series S `rax_probe.dll` run (`Awaiting Xbox validation`).
- **Stage P4.2 (`RA-X-1` Kernel Benchmark & GGUF Inspector)** *(Prototype — Compiled & Desktop-benchmarked; Xbox validation pending)*:
  - [x] Built pure Rust GGUF v2/v3 binary header & tensor-table inspector (`src/Core/xenon_core/src/gguf.rs`, `gguf.inspect_header` FFI command, health check #11) with Series S App Mode vs Game Mode admission analysis, integrated into `RaxLocalProvider.ListModelsAsync()`.
  - [x] Expanded `src/Core/rax_probe/` (`RA-X-1.0`) with verified `cs_6_4` Q4_K asymmetric super-block DP4A GEMV (`16.682 GB/s`), fused RMSNorm+Mul (`14.575 GB/s`), and fused SwiGLU (`17.640 GB/s`) — all 4 GPU kernels passing exact CPU numerical parity (`docs/RA_X_BENCHMARKS.md`).
- **Stage P4.3 (`RA-X-2` Inference Engine)** *(Prototype — `RA-X-2.2` compiled, UWP AppContainer-verified, synthetic parity + real desktop GGUF validated; Xbox benchmarks pending)*:
  - [x] Built standalone C++17 + D3D12 `cs_6_4` DP4A GGUF v2/v3 transformer inference engine (`src/Core/rax_engine/`: buffered AppContainer GGUF loader, tokenizer, GQA + RoPE + SwiGLU + persistent KV cache, official `Q4_0`/`Q5_0`/`Q8_0`/`Q4_K`/`Q6_K` HLSL DP4A shaders with `f16tof32`, CPU fallback, streaming C-ABI DLL `rax_engine.dll`).
  - [x] Passed end-to-end GGUF v3 synthetic hybrid 5-kernel CPU vs D3D12 GPU logit-parity self-test (`15/15` matrices offloaded, `kernel_max_exact_err = 0.000002`, zero desktop PE imports via `dumpbin`).
  - [x] Added Qwen2 attention biases + NeoX split-half RoPE, tied `token_embd` GPU offload, byte-level GPT-2 BPE merges tokenizer, special tokens, `add_bos_token`, ChatML auto-format (`chat_format`), and EOS stop handling.
  - [x] Desktop-validated on real `Qwen2.5-0.5B-Instruct-Q4_K_M.gguf` (`prefill 12.0 tok/s`, `decode 10.7 tok/s` on Intel UHD; coherent ChatML output; `docs/RA_X_BENCHMARKS.md`, Desktop only — NOT Xbox Series S).
  - [x] Wired live `LoadModel` / `UnloadModel` / `GenerateStream` + ChatML prompt formatting into `RaxEngineBridge.cs`, `RaxLocalProvider.cs`, `AIView` Observatory, and `.github/workflows/build-xbox-uwp.yml`.
  - [x] Added startup-triggered `RaxValidationService` + `scripts/xbox_validate.py` (`./xbox validate`) to upload a real GGUF to `LocalState/models/`, run GPU generation on Xbox, enforce `device_is_xbox` / DP4A / GPU-offload / non-empty-output checks, and download `rax_validation_result.json`; stream telemetry now includes `prefill_ms`, `decode_ms`, `prefill_tok_s`, and `gpu_used`.
  - [ ] Benchmark real pretrained 1B–3B GGUF models on physical Xbox Series S against `llama.cpp` / `xllama` baseline, and add fused GPU attention/RMSNorm passes.
- **Stage P4.4 (`RA-X-3` Local AI in RA)**: Model Library (`LocalFolder/models/`), resumable downloader with SHA-256 verification, memory admission gate (Game Mode ~5 GB / 3.8 GB GPU vs App Mode ~1 GB warning), load/unload lifecycle, streaming `RaxAiProvider`, offline chat & agent execution, live tok/s & memory monitor.
- *Manifest note*: Adding `<rescap:Capability Name="expandedResources" />` for Xbox Game Mode memory unlocking will be tested carefully in CI and on Xbox Series S before making it default.

### Phase P5 — Real Autonomous Agent Execution & Tool Loop *(Compiled — Milestone 4 complete, CI & Xbox validation pending)*
- [x] Built `Services/AgentExecutionService.cs` driving Rust `OrchestrationEngine` DAG tasks through real P2 `AiRouterService` multi-step turns (Cloud Gemini or Local RA-X) with 8 sandboxed tools (`list_files`, `read_file`, `search_project`, `extract_symbols`, `write_file`, `delete_file`, `terminal_exec`, `run_diagnostics`).
- [x] Enforced P1 `PermissionGuardService` with `WaitingApproval` pause/resume transitions and inter-agent comms audit logs for every mutating/destructive tool call.
- [x] Wired **`Exécuter IA`** (`RunAgentTaskBtn`) and **`Exécuter DAG prêt`** (`RunReadyDagBtn`) into the Agents & DAG workspace with clean cancellation (`_agentCts`) on unload/suspend.

### Phase P6 — Code Studio & Workspace Console Upgrades *(Partially implemented / Compiled — Milestone 3)*
- [x] Added 280 ms debounced syntax highlighting + auto-refreshing Symbols Outline (`_highlightDebounceTimer` cleanly torn down on unload/suspend), cached line-number generation, zero-churn dirty-tab tracking, and `_suppressEditorChanged` guard in `ApplySyntaxHighlighting`.
- [ ] Viewport-windowed highlighting for very large files (>40 KB) & expanded workspace console commands.

### Phase P7 — GitHub & Device Portal Completions *(Partially implemented / Compiled — Milestone 5)*
- [x] Added GitHub branch selector (`GitHubBranchCombo`), AppContainer-native REST Commit & Push (`GitHubService.CommitFileAsync`, strictly gated by P1 `PermissionGuardService`), and GitHub Actions artifact listing & secure redirect-safe ZIP download (`LocalState/downloads/`).
- [ ] Multi-console Device Portal profiles & Game-Mode status check.

### Phase P8 — "Smoked Glass Observatory" Bold Premium Glassmorphism Redesign *(In Progress — Materials & Local AI Observatory Compiled)*
- [x] Upgraded `Themes/RaDesignSystem.xaml` to **Smoked Glass Observatory** layered acrylic materials (`RaPanelAcrylicBrush`, `RaSmokedComposerAcrylicBrush`, `RaSmokedIndigoAcrylicBrush`, `RaRailAcrylicBrush`, `RaOverlayAcrylicBrush`), optical top-lit specular rims (`RaSpecularRimBrush`, `RaGlassVoltRimBrush`), deeper multi-stop atmospheric Horizon Synchrone washes, and `AcrylicEnabled` dynamic fallback toggles while strictly preserving **70% Ink Navy (`#171C2C`) / 20% Muted Indigo (`#45465F`) / ≤10% Toxic Chartreuse (`#B5FF00`)**.
- [x] Upgraded `AIView` into a unified **Cloud Gemini & Local RA-X Observatory** workspace with live RA-X-1 D3D12 probe telemetry, GGUF library scanner (`gguf.inspect_header` Series S admission status), and one-click Cloud/Local provider toggle.
- [ ] Full visual & controller layout review on physical Xbox Series S.

### Phase P9 — Performance, Controller UX & Physical Xbox Series S Validation *(Planned)*
- Full offline verification, Xbox Series S memory & frame-pacing profiling, gamepad `XYFocus` trap audit, RA-X Xbox hardware benchmark receipts, and signed V1 MSIX release pipeline.

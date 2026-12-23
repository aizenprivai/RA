# RA — Roadmap

Every milestone tracks honest, verifiable status labels: `Implemented`, `Compiled`, `Tested on Xbox Series S`, `Prototype`, `Planned`.

---

## Phase 1 — Foundation, Signing & Xbox Series S Runtime *(Verified live on Xbox Series S)*
- [x] Official repository structure, architecture docs, design tokens, and Git hygiene (`scripts/verify_repo.py`).
- [x] UWP-safe Rust core engine (`xenon_core` `v0.4.0`) with `catch_unwind` FFI contract and unit/integration tests.
- [x] Conditional MSIX code signing (`CN=XENON-Studio-Dev`, external dev PFX outside Git) and automated Xbox Device Portal CLI (`scripts/xbox_deploy.py`, `scripts/xbox_validate.py`).
- [x] Clean boot & runtime verified on physical **Xbox Series S** (`[BOOT 1..10]` in ~2.9s, 0 errors in `diagnostics.log`).

## Phase 2 — RA-X Native Xbox D3D12 GPU Inference Engine *(Verified live on Xbox Series S)*
- [x] Diagnosed and resolved Xbox Series S UWP D3D12 adapter creation (`SraKmd_arden` requires `D3D_FEATURE_LEVEL_11_0` with `nullptr` adapter fallback while exposing **SM 6.4 DP4A**, Wave64, Dedicated Compute Queue, UMA, **3,801 MB** GPU budget).
- [x] Implemented `rax_probe.dll` and `rax_engine.dll` with HLSL `cs_6_4` DP4A quantized GEMV kernels (`Q4_0`, `Q5_0`, `Q8_0`, `Q4_K`, `Q6_K`), byte-level BPE + ChatML tokenizer, KV-cache, streaming tokens, and automatic CPU fallback.
- [x] Real pretrained LLM validation on physical **Xbox Series S** (`ctx=2048`, 100% GPU offload):
  - **`Qwen2.5-0.5B-Instruct (Q4_K_M)`**: **41.21** prefill / **34.29** decode tok/s, `390 MB` GPU, `1,077 MB` peak RAM — **PASS (11/11)**.
  - **`Qwen2.5-Coder-1.5B-Instruct (Q4_K_M)`**: **18.03** prefill / **16.36** decode tok/s, `954 MB` GPU, `2,303 MB` peak RAM — **PASS (11/11)**.
- [x] Real-time GPU/RAM telemetry (`gpu_offload_pct`, `gpu_uploaded_mb`, `gpu_current_usage_mb`, `first_token_ms`, UWP `MemoryManager`) recorded in [docs/RA_X_BENCHMARKS.md](docs/RA_X_BENCHMARKS.md).

## Phase 3 — 3-Pillar Product Refocus & Smoked Glass Observatory UX *(Verified live on Xbox Series S)*
- [x] Refocused entire application around **3 integrated pillars** (**Chat · Terminal · Local AI**) + quiet secondary **Settings** (removed redundant 8-domain Pro split, Zen mode, and decorative dashboards).
- [x] Modern **RA** Smoked Glass squircle icon (all 7 UWP PNG assets regenerated) and **RA Launch Intro** animation (`CompositionEffects.AnimateLaunchReveal`).
- [x] **Chat Pillar**: minimal `Construisez le futur` entry, centered empty-state composer, downward `+` tools flyout (project context, split terminal, read-only code viewer, new session, quick system prompt), unified Local-first / Cloud model selector, collapsible top-left **Projects → Conversations** tree sidebar, 3-choice autonomy permissions (`Demander` / `Toujours autoriser` / `Refuser`), quiet bottom-left shortcut capsules, and tiny pulsing bottom-right agent indicators.
- [x] **Terminal Pillar**: workspace-connected execution, live Split Terminal dock, and 4 selectable **RA ASCII Art** banners (`Observatory`, `Monolith`, `Aperture`, `Cybergrid`).
- [x] **Local AI Pillar**: widened unclipped model cards, HuggingFace GGUF search & streaming downloader (`RaxModelDownloadService`), optional HuggingFace token in `PasswordVault`, and Xbox Series S / Series X curated compatibility catalog.
- [x] **UX/UI Design Laws & Principles Audit**: mathematically centered `* | Auto | *` top nav, Gestalt Proximity empty-state & CTA grouping, Von Restorff 70/20/10 chartreuse discipline, WCAG 10-foot TV typography & hit targets, and floating color-independent `StatusToastBanner`.

## Phase 4 — Next-Gen RA-X Optimizations & Larger Models *(Planned)*
- [ ] Benchmark **3B–4B quantized models** (`Qwen2.5-3B-Instruct Q4_K_M` / `Phi-3.5-mini Q4_K_M`) on Xbox Series S (within the 3.8 GB GPU / 5.1 GB app RAM envelope) and validate **7B–8B** presets on physical **Xbox Series X**.
- [ ] Batched prefill GEMM kernels and KV-cache quantization (`Q8_0` / `FP16`) in `rax_engine` to push prefill throughput and longer context windows (`4096+`).
- [ ] In-app background model download pause/resume and SHA-256 verification.

## Phase 5 — Autonomous Agent & Release Hardening *(Planned)*
- [ ] Deepen local RA-X tool-calling integration (structured file edits + terminal execution loop driven directly by `Qwen2.5-Coder-1.5B` / `3B` offline on Xbox).
- [ ] Automated Release `x64` `.NET Native` build & physical Xbox Series S memory/frame-pacing validation.
- [ ] V1.0 public release packaging and contributor handover docs.

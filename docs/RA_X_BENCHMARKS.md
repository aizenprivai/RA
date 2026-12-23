# RA-X — Reproducible Hardware & Kernel Benchmarks

> **Rule**: Desktop measurements and Xbox Series S measurements are strictly separated. Never extrapolate desktop timings as Xbox Series S results.

---

## 1. RA-X-1 Probe & Kernel Suite (`src/Core/rax_probe/`, `probe_version: RA-X-1.0`)

### Artifacts Verified
- **HLSL Compute Shaders** (compiled via Windows SDK `dxc.exe` into embedded DXIL headers):
  - `rax_probe_stream.hlsl` (`cs_6_0`): 32 MB `uint4` coalesced read bandwidth probe (`DEFAULT` vs `UPLOAD` heap).
  - `rax_probe_q4_gemv_sm60.hlsl` (`cs_6_0`): Universal Q4_0 × FP32 quantized GEMV fallback.
  - `rax_probe_q4_gemv_sm64.hlsl` (`cs_6_4`): Hardware DP4A (`dot4add_i8packed`) Q4_0 × Q8_0 quantized GEMV targeting Xbox Series S RDNA 2.
  - `rax_probe_q4k_gemv_sm64.hlsl` (`cs_6_4`): Hardware DP4A asymmetric Q4_K-style 256-weight super-block GEMV.
  - `rax_probe_rmsnorm_mul.hlsl` (`cs_6_0`): Fused single-pass RMSNorm + broadcast Mul.
  - `rax_probe_swiglu.hlsl` (`cs_6_0`): Fused single-pass SwiGLU FFN activation.
- **UWP AppContainer PE Hygiene (`rax_probe.dll`)**:
  - Compiled with `/DWINAPI_FAMILY=WINAPI_FAMILY_APP /MD /link /APPCONTAINER /NODEFAULTLIB:kernel32.lib /NODEFAULTLIB:ole32.lib WindowsApp.lib d3d12.lib dxgi.lib`.
  - Verified via `dumpbin /dependents`: imports strictly `MSVCP140_APP.dll`, `VCRUNTIME140_APP.dll`, `VCRUNTIME140_1_APP.dll`, `d3d12.dll`, `dxgi.dll`, and UWP `api-ms-win-core-*` / `api-ms-win-crt-*` API sets (zero desktop `KERNEL32.dll` / `VCRUNTIME140.dll`).

---

## 2. Recorded Measurements

### Run 1 — Desktop Development Host (`2026-12-23`, `rax_probe_cli.exe`, `RA-X-1.0`)
- **Environment**: Windows 11 x64 · Intel Pentium Gold 7505 (2C/4T) · **Intel(R) UHD Graphics** (`vendor 0x8086`, `device 0x9A78`)
- **Status**: **Desktop Baseline ONLY** (NOT Xbox Series S)

| Metric | Measured Value |
| :--- | :--- |
| Shader Model | `6.7` (`supports_dp4a = true`, `wave_ops = true`, 16 lanes, `native_16bit_ops = true`) |
| Memory Architecture | `UMA = true`, `CacheCoherentUMA = true`, `gpu_budget_mb = 11367` |
| Dedicated Compute Queue | `true` |
| Compute Round-Trip Latency | `3.300 µs` median (`3.700 µs` p90) |
| `DEFAULT` / `UPLOAD` Heap Read Bandwidth (32 MB) | `21.222 GB/s` / `21.511 GB/s` |
| Q4_0 × Q8_0 DP4A GEMV (`4096×4096`, `cs_6_4_dp4a_q4_q8`) | **`14.967 GB/s`** / **`47.894 GFLOP/s`** (`q4_parity_ok = true`, `max_abs_err = 0.000011`) |
| CPU Scalar Reference (`4096×4096` Q4_0) | `1.086 GB/s` (**13.8× GPU speedup**) |
| Q4_K Asymmetric Super-Block DP4A GEMV (`4096×4096`) | **`16.682 GB/s`** / **`44.484 GFLOP/s`** (`q4k_parity_ok = true`, `max_abs_err = 0.000013`) |
| Fused RMSNorm + Mul (`512×4096`) | **`14.575 GB/s`** (`rmsnorm_mul_parity_ok = true`) |
| Fused SwiGLU (`2M elements`) | **`17.640 GB/s`** (`swiglu_parity_ok = true`) |

### Run 2 — RA-X-2.2 End-to-End GGUF Transformer Self-Test (`2026-12-23`, `rax_engine_cli.exe --self-test`)
- **Environment**: Windows 11 x64 · Intel Pentium Gold 7505 (2C/4T) · **Intel(R) UHD Graphics** (Desktop ONLY, NOT Xbox Series S)
- **Workload**: Spec-compliant synthetic GGUF v3 2-layer Qwen2-style transformer (`dim=256`, `hidden=512`, `4 Q heads / 2 KV heads`) mixing **all 5 quantized kernels** across 15 offloaded weight matrices: `Q4_0` (18 B/32), `Q5_0` (22 B/32), `Q8_0` (34 B/32), `Q4_K` (144 B/256), `Q6_K` (210 B/256), plus `F32` norms/biases, tied `token_embd` + LM head, Qwen2 attention biases, and NeoX split-half RoPE.
- **Results** (`docs/RA_X_BENCHMARKS.md` source: `build_rax_engine.ps1 -RunSelfTest`):
  - **D3D12 GPU offload**: **`15/15`** matrices placed in `DEFAULT` heaps; `kernels_parity_checked = 15`, `kernel_max_exact_err = 0.000002`.
  - **Per-kernel exact DP4A parity** (Q8-quantized activation reference): `q4_0_exact_err = 0.000000`, `q5_0_exact_err = 0.000001`, `q8_0_exact_err = 0.000000`, `q4_k_exact_err = 0.000002`, `q6_k_exact_err = 0.000002`.
  - **CPU (Q8 activation ref) vs D3D12 GPU**: **`q8_top1_match = true`** (`50 == 50`), `max_q8_logit_diff = 0.000001`.
  - **End-to-end generation**: `tokens_generated = 16`, `text_identical = true`; CPU `418.77 tok/s` vs D3D12 GPU `399.73 tok/s` (synthetic tiny 2-layer model, dominated by per-token dispatch/sync latency).
  - **UWP AppContainer PE Hygiene (`rax_engine.dll`, ~195 KB)**: verified via `dumpbin /dependents` — strictly UWP Store CRT (`MSVCP140_APP.dll`, `VCRUNTIME140_APP.dll`, `d3d12.dll`, `dxgi.dll`, `api-ms-win-*`), zero desktop `KERNEL32.dll`.

### Run 3 — Real Pretrained GGUF Validation on Desktop (`2026-12-23`, `rax_engine_cli.exe`, `RA-X-2.2`)
- **Environment**: Windows 11 x64 · Intel Pentium Gold 7505 (2C/4T) · **Intel(R) UHD Graphics** (Desktop ONLY, NOT Xbox Series S)
- **Model**: `Qwen2.5-0.5B-Instruct-Q4_K_M.gguf` (`397,808,192` bytes / `379.4 MiB`, downloaded from Hugging Face `bartowski/Qwen2.5-0.5B-Instruct-GGUF` for local validation; not committed to the repo).
- **Real tensor inventory**: 24 layers · `dim=896` · `hidden=4864` · 14 Q heads / 2 KV heads · vocab `151,936` · `Q8_0` ×13 (`token_embd` + 12 `attn_v`), `Q5_0` ×132, `Q6_K` ×12, `Q4_K` ×12, `F32` ×121; GPT-2 byte-level BPE merges (`151,387`) + ChatML template + EOS `151645` (`<|im_end|>`) + `add_bos_token = 0`.
- **Prompt** (auto-wrapped in ChatML by RA-X-2.2): `"What is RA-X in one sentence?"`, `max_tokens=64`, `temperature=0.2`.
- **Observed output**:
  > `RA-X is a specific type of artificial intelligence model, which stands for "Reinforcement Learning with X components."`
- **Observed throughput (single desktop run)**: `prefill 12.0 tok/s` · `decode 10.7 tok/s` · `chatml` · `D3D12 DP4A`.
- **Honest note**: The answer is a fluent generic model response (not a claim of factual accuracy about RA-X). This is a **desktop Intel UHD** measurement only; no Xbox Series S runtime measurement exists yet.

### Run 4 — Xbox Series S Developer Mode (`Pending`)
- **Validation harness ready (`2026-12-23`)**: Local Release x64 `.NET Native` MSIX compiled (`TargetPlatformVersion=10.0.26100.0`) and verified to package `xenon_core.dll` (`777,728` B), `rax_probe.dll` (`93,696` B), and `rax_engine.dll` (`200,192` B). `RaxValidationService` + `scripts/xbox_validate.py` automate model upload, real GPU generation, and JSON evidence capture; prefill/decode ms and prefill tok/s are now streamed through `rax_engine.dll` and parsed by the C# bridge.
- **Status**: **Awaiting Xbox validation** — deploy CI MSIX containing `rax_probe.dll` and `rax_engine.dll` and inspect `Console & Build → Diagnostics` on physical Xbox Series S hardware (verify both App Mode and Game Mode budgets, `DEFAULT` vs `UPLOAD` UMA ratio, SM 6.4+ DP4A parity for Q4_0/Q5_0/Q8_0/Q4_K/Q6_K, real GGUF throughput, and Q4_0 GEMV bandwidth against the `xllama` 143 GB/s reference ceiling).

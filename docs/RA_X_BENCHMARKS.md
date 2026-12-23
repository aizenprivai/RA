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

### Run 4 — Physical Xbox Series S Developer Mode (`2026-12-23`, **TESTED ON PHYSICAL XBOX SERIES S**)
- **Environment**: Physical **Xbox Series S (500 GB)** · Developer Mode · **Game Designation** (`Windows.Xbox`, `Microsoft Windows NT 10.0.26100.0`, `app_limit_mb = 5120`, `gpu_budget_mb = 3801`).
- **Adapter**: **`SraKmd_arden`** (AMD RDNA 2, `VendorId=5140`, `DeviceId=53248`, `UMA=true`, `CacheCoherentUMA=true`, `dedicated_compute_queue=true`, Wave 64, Root Sig 1.1, Binding Tier 3, Heap Tier 2).
- **Critical Xbox UWP Discovery**: `SraKmd_arden` rejects `D3D_FEATURE_LEVEL_12_0` and `11_1` with `0x887A0004` (`DXGI_ERROR_UNSUPPORTED`) under Xbox UWP, and requires `D3D_FEATURE_LEVEL_11_0` for `D3D12CreateDevice` (`max_feature_level = 11.0`), while exposing **Shader Model 6.4 (`dot4add_i8packed` DP4A)**.

#### A. Live Xbox Series S Hardware & Kernel Probe (`rax_probe.dll`, `RA-X-1.1`)
| Metric (Physical Xbox Series S) | Measured Value |
| :--- | :--- |
| Shader Model / DP4A | **`6.4`** (`supports_dp4a = true`, `wave_ops = true`, 64 lanes) |
| GPU Memory Budget | **`3,801 MB`** (Game Mode) |
| Compute Round-Trip Latency | **`55.05–56.38 µs`** median |
| `DEFAULT` vs `UPLOAD` Heap Bandwidth (32 MB) | **`143.62–145.24 GB/s`** vs **`52.20–52.48 GB/s`** (**2.78× faster in `DEFAULT`**) |
| Q4_0 × Q8_0 DP4A GEMV (`4096×4096`) | **`81.71–81.86 GB/s`** / **`261.95 GFLOP/s`** (`q4_parity_ok = true`, `max_abs_err = 0.000011`, **68.6× vs 1T CPU `1.19 GB/s`**) |
| Q4_K × Q8_0 DP4A GEMV (`4096×4096`) | **`87.05–89.36 GB/s`** / **`238.30 GFLOP/s`** (`q4k_parity_ok = true`, `max_abs_err = 0.000013`) |
| Fused RMSNorm + Mul (`512×4096`) | **`77.44–80.71 GB/s`** (`rmsnorm_mul_parity_ok = true`) |
| Fused SwiGLU (`2M elements`) | **`120.93–131.24 GB/s`** (`swiglu_parity_ok = true`) |

#### B. Real Pretrained LLM GPU Inference on Physical Xbox Series S (`rax_engine.dll`, `RA-X-2.2`, `ctx=2048`)
| Model (Official HuggingFace GGUF) | Size | GPU Offload (`SraKmd_arden`) | Prefill | Decode | TTFT | GPU Usage | Peak Private RAM | Status |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **`Qwen2.5-0.5B-Instruct` (`Q4_K_M`)** | 468.6 MB | **100%** (169/169 mat) | **39.94–41.21 tok/s** | **33.74–34.29 tok/s** | 1,301 ms | 390 MB / 3,801 MB | 1,077 MB / 5,120 MB | **PASS (11/11)** |
| **`Qwen2.5-Coder-1.5B-Instruct` (`Q4_K_M`)** | 1.04 GB | **100%** (197/197 mat) | **18.03 tok/s** | **16.36 tok/s** | 2,828 ms | 954 MB / 3,801 MB | 2,303 MB / 5,120 MB | **PASS (11/11)** |

- **Xbox Series S Verdict**: `Qwen2.5-Coder-1.5B-Instruct (Q4_K_M)` is the recommended sweet-spot model for coding & general use on Xbox Series S (**16.36 tok/s**, 100% GPU, <45% of Game-Mode RAM); `Qwen2.5-0.5B-Instruct (Q4_K_M)` is the recommended ultra-fast chat model (**34.29 tok/s**).
- **Xbox Series X Note**: Series X compatibility profiles (~10 GB RAM / ~8+ GB GPU) are marked **estimated** until physically tested on a Series X console.

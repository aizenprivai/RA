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

### Run 2 — RA-X-2.0 End-to-End GGUF Transformer PoC Self-Test (`2026-12-23`, `rax_engine_cli.exe --self-test`)
- **Environment**: Windows 11 x64 · Intel Pentium Gold 7505 (2C/4T) · **Intel(R) UHD Graphics** (Desktop ONLY, NOT Xbox Series S)
- **Workload**: Spec-compliant synthetic GGUF v3 2-layer Llama/Qwen2 transformer (`dim=128`, `hidden=256`, `4 Q heads / 2 KV heads`, official 18-byte `Q4_0` weights + `F32` norms, 15 quantized weight matrices).
- **Results**:
  - **D3D12 GPU offload**: **`15/15`** `Q4_0` matrices placed in `DEFAULT` heaps, executed via `rax_gguf_q4_0_gemv_sm64.hlsl` (`cs_6_4` `dot4add_i8packed` + `f16tof32`).
  - **CPU vs D3D12 GPU parity**: **`top1_match = true`** (`32 == 32`), `max_logit_diff = 0.1218` (expected Q8_0 activation quantization delta vs FP32 CPU reference).
  - **UWP AppContainer PE Hygiene (`rax_engine.dll`, 128 KB)**: Verified via `dumpbin /dependents` — strictly UWP Store CRT (`MSVCP140_APP.dll`, `VCRUNTIME140_APP.dll`, `d3d12.dll`, `dxgi.dll`, `api-ms-win-*`), zero desktop `KERNEL32.dll`.
  - **Honest Note**: Real pretrained 1B–3B GGUF models (e.g. Qwen2.5-Coder-1.5B, LFM2.5-1.2B Q4_0) have not yet been benchmarked on physical Xbox Series S hardware (`Awaiting Xbox validation`).

### Run 3 — Xbox Series S Developer Mode (`Pending`)
- **Status**: **Awaiting Xbox validation** — deploy CI MSIX containing `rax_probe.dll` and inspect `Console & Build → Diagnostics` (`--- rax_probe.dll (RA-X-0) ---`) on physical Xbox Series S hardware (verify both App Mode and Game Mode budgets, `DEFAULT` vs `UPLOAD` UMA ratio, SM 6.4+ DP4A parity, and Q4_0 GEMV bandwidth against the `xllama` 143 GB/s reference ceiling).

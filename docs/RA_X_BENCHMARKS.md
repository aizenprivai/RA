# RA-X Hardware Benchmarks — Physical Xbox Series S (`SraKmd_arden`)

All inference numbers below were measured directly on a **physical Xbox Series S (500 GB, Developer Mode, Game designation)** via `scripts/xbox_validate.py` (`ctx = 2048`, `D3D_FEATURE_LEVEL_11_0`, Shader Model `6.4`, Dedicated Compute Queue, UMA). No desktop benchmarks are substituted for Xbox hardware results.

---

## 1. Reference Hardware & Build Configuration

| Property | Measured Value (`rax_probe.dll` `RA-X-1.1`) |
| :--- | :--- |
| **Device** | Xbox Series S (500 GB), OS `Windows.Xbox` (`Microsoft Windows NT 10.0.26100.0`) |
| **GPU Adapter** | `SraKmd_arden` (Vendor `5140`, Device `53248`, 20 CU RDNA 2) |
| **D3D12 Feature Level** | `FL 11_0` (`FL 12_0` / `11_1` return `0x887A0004` under Xbox UWP) |
| **Shader Model / Wave Ops** | SM `6.4`, DP4A (`dot4add_i8packed`) = `true`, **Fixed Wave64** (`wave_lane_count_min = 64`, `max = 64`) |
| **Memory Architecture** | Cache-coherent UMA, GPU budget `3,801 MB`, App private RAM limit `5,120 MB` |
| **Measured Peak `DEFAULT` Heap BW** | `136.4–145.2 GB/s` (vs `51.0–52.2 GB/s` `UPLOAD` heap) |
| **Standalone GEMV Probe BW** | `Q4_0`: `83.9 GB/s` · `Q4_K`: `87.5–89.4 GB/s` · `SwiGLU`: `131.8 GB/s` |
| **Shader Compiler** | `dxc.exe` (Windows SDK `10.0.26100.0`), `-T cs_6_4 -E main -O3` |
| **Native Engine DLL** | `rax_engine.dll` (MSVC `/std:c++17 /O2 /MD /APPCONTAINER`, UWP Store CRT) |
| **App Package** | `XENONStudio.Xbox_0.4.4.0_x64__hh09vcgrnr1je` (signed `CN=XENON-Studio-Dev`) |

---

## 2. Official Models & Exact SHA-256 Hashes

| Model | File Size | Active Decode Weights | SHA-256 |
| :--- | :---: | :---: | :--- |
| **`Qwen2.5-0.5B-Instruct` (`Q4_K_M`)** | `491,400,032 B` (`468.6 MB`) | `391.58 MB` (169/169 mat GPU) | `74A4DA8C9FDBCD15BD1F6D01D621410D31C6FC00986F5EB687824E7B93D7A9DB` |
| **`Qwen2.5-Coder-1.5B-Instruct` (`Q4_K_M`)** | `1,117,320,512 B` (`1.04 GB`) | `~973 MB` (197/197 mat GPU) | `CC324AF070C2ECBFD324A30884D2F951A7FF756ABA85CB811A6EC436933BB046` |

---

## 3. Evolution Across Engine Revisions (`Qwen2.5-0.5B-Instruct Q4_K_M`, 37 prompt / 40 gen tok, `temp=0.2`)

| Engine Version | Key Change | Prefill Median (Min–Max) | Decode Median (Min–Max) | Decode ms/tok | Sustained BW (% of 136.4 GB/s) | TTFT | GPU / Peak RAM |
| :--- | :--- | :---: | :---: | :---: | :---: | :---: | :---: |
| **`RA-X 2.2`** | Per-matmul GPU fence | `41.21 tok/s` | `34.29 tok/s` | `29.16 ms` | `13.43 GB/s` (`9.8%`) | — | `390 / 1,077 MB` |
| **`RA-X 3.0`** | Full-GPU Single-Command-List + skip prefill LM head | `101.15 tok/s` *(100.68–103.58)* | `57.27 tok/s` *(56.92–57.28)* | `17.46 ms` | `22.43 GB/s` (`16.4%`) | `366 ms` | `447 / 1,097 MB` |
| **`RA-X 3.1`** (`f09d77a`) | Vectorized `Q5_0`/`Q8_0`, 64-w `Q4_K`/`Q6_K`, parallel `RMSNorm+Q8` | `225.62 tok/s` *(225.55–226.22)* | `97.84 tok/s` *(97.76–97.98)* | `10.22 ms` | `38.31 GB/s` (`28.1%`) | `164 ms` | `447 / 1,097 MB` |
| **`RA-X 3.2`** (`v0.4.4.0`) | **Race-free register `RMSNorm+Q8`, zero-barrier Wave64 `GQA Attn`, `Load4` `Q6_K`, 2-row Wave64 `Q8_0`** | **`257.79 tok/s`** *(248.05–258.00)* | **`109.04 tok/s`** *(107.95–109.82)* | **`9.17 ms`** | **`42.70 GB/s`** (`31.3%`) | **`143 ms`** | **`447 / 1,098 MB`** |

### Individual Runs (`RA-X 3.2`, `RA v0.4.4.0`, `Qwen2.5-0.5B-Instruct Q4_K_M`)
- Run 1: `prefill = 248.05 tok/s`, `decode = 109.82 tok/s`, `TTFT = 149 ms`, `GPU = 447 MB`, `Peak RAM = 1,095.5 MB` — **PASS (11/11)**
- Run 2: `prefill = 258.00 tok/s`, `decode = 109.04 tok/s`, `TTFT = 143 ms`, `GPU = 447 MB`, `Peak RAM = 1,098.0 MB` — **PASS (11/11)**
- Run 3: `prefill = 257.79 tok/s`, `decode = 107.95 tok/s`, `TTFT = 143 ms`, `GPU = 447 MB`, `Peak RAM = 1,098.0 MB` — **PASS (11/11)**

---

## 4. `Qwen2.5-Coder-1.5B-Instruct (Q4_K_M)` Physical Xbox Series S Results

| Engine Version | Prefill Median (Min–Max) | Decode Median (Min–Max) | Decode ms/tok | Sustained BW (% of 136.4 GB/s) | TTFT | GPU / Peak RAM | Speedup vs `RA-X 2.2` |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| **`RA-X 2.2`** | `18.03 tok/s` | `16.36 tok/s` | `61.12 ms` | `15.9 GB/s` (`11.7%`) | — | `954 / 2,303 MB` | `1.00×` |
| **`RA-X 3.2`** (`v0.4.4.0`) | **`119.81 tok/s`** *(113.01–119.84)* | **`62.74 tok/s`** *(62.57–62.90)* | **`15.94 ms`** | **`61.0 GB/s`** (`44.7%`) | **`333 ms`** | **`1,076 / 2,343 MB`** | **`6.65×` prefill / `3.83×` decode** |

### Individual Runs (`RA-X 3.2`, `RA v0.4.4.0`, `prompt = 40 tok`, `gen = 64 tok`)
- Run 1: `prefill = 113.01 tok/s`, `decode = 62.90 tok/s`, `TTFT = 353 ms`, `GPU = 1,076 MB`, `Peak RAM = 2,342.3 MB` — **PASS (11/11)**
- Run 2: `prefill = 119.81 tok/s`, `decode = 62.57 tok/s`, `TTFT = 333 ms`, `GPU = 1,076 MB`, `Peak RAM = 2,342.8 MB` — **PASS (11/11)**
- Run 3: `prefill = 119.84 tok/s`, `decode = 62.74 tok/s`, `TTFT = 333 ms`, `GPU = 1,076 MB`, `Peak RAM = 2,342.8 MB` — **PASS (11/11)**

---

## 5. Multi-Context & Long-Generation Scaling (`RA-X 3.2`, `Qwen2.5-0.5B-Instruct Q4_K_M`)

| Workload | Prompt tok | Gen tok | Prefill (`RA-X 3.2`) | Decode (`RA-X 3.2`) | Decode Gain vs pre-audit `GQA Attn` | TTFT | GPU / Peak RAM |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Long gen (`128`) | `45` | `128` | `253.49 tok/s` | **`93.47 tok/s`** | `+4.3%` (`89.58`) | `177 ms` | `447 / 1,097.5 MB` |
| Long gen (`256`) | `49` | `256` | `251.00 tok/s` | **`87.88 tok/s`** | **`+15.3%`** (`76.22`) | `195 ms` | `447 / 1,097.7 MB` |
| Context `~200` | `207` | `41` | `180.51 tok/s` | **`79.14 tok/s`** | **`+18.8%`** (`66.63`) | `1,146 ms` | `447 / 1,097.1 MB` |
| Context `~750` | `767` | `28` | `90.84 tok/s` | **`42.51 tok/s`** | **`+33.8%`** (`31.77`) | `8,443 ms` | `447 / 1,097.2 MB` |
| Context `~1,550` | `1,551` | `28` | `53.65 tok/s` | **`25.72 tok/s`** | **`+41.2%`** (`18.22`) | `28,909 ms` | `447 / 1,097.8 MB` |

---

## 6. Numerical Parity & Audit Findings

- **Hybrid CPU vs D3D12 DP4A Self-Test (`rax_engine_cli.exe --self-test`)**: `15/15` matrices verified, `kernel_max_exact_err = 0.000002` (`Q4_0 = 0.000000`, `Q5_0 = 0.000001`, `Q8_0 = 0.000000`, `Q4_K = 0.000002`, `Q6_K = 0.000002`), `q8_top1_match = true`, `text_identical = true`.
- **Confirmed Bug Fixed (`rax_rmsnorm_q8_sm64.hlsl`)**: `GroupMemoryBarrierWithGroupSync()` did not guarantee UAV device-memory visibility for `InOutX` across threads when `AddDelta != 0`. Replaced with a register-resident 1-thread-per-block path for `Dim <= 2048` (zero inter-thread UAV reads) + `AllMemoryBarrierWithGroupSync()` for `Dim > 2048`.
- **Known Limitations**:
  1. `rax_gqa_attn_sm64.hlsl` still launches `NHeads` workgroups (14 on 0.5B / 12 on 1.5B), under-subscribing the 20 CUs at long contexts (`pos >= 768`). Split-K FlashAttention (`RA-X 3.3`) is recommended next.
  2. Prefill still runs token-by-token GEMV rather than batched GEMM.
  3. GPU argmax activates only for greedy decoding (`temperature <= 1e-4f`); temperature sampling (`temp > 0`) reads back logits to CPU.

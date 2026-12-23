//! Pure, zero-dependency GGUF v2/v3 header & tensor-table inspector with
//! Xbox Series S memory admission analysis (App Mode vs Game Mode budgets).
//!
//! Operates strictly on raw header bytes (no filesystem I/O inside Rust core) so
//! the UWP shell can read the leading header slice of any `.gguf` file in
//! `LocalFolder/models/` and obtain exact model metadata, quantization breakdown,
//! KV-cache estimates, and honest fit/refusal verdicts.

use std::collections::BTreeMap;

use serde::Serialize;

pub const GGUF_MAGIC: &[u8; 4] = b"GGUF";
pub const XBOX_APP_MODE_SAFE_MB: u64 = 750;
pub const XBOX_GAME_MODE_SAFE_MB: u64 = 3500;
pub const XBOX_GAME_MODE_GPU_BUDGET_MB: u64 = 3801;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum GgmlType {
    F32,
    F16,
    Q4_0,
    Q4_1,
    Q5_0,
    Q5_1,
    Q8_0,
    Q8_1,
    Q2K,
    Q3K,
    Q4K,
    Q5K,
    Q6K,
    Q8K,
    Iq2Xxs,
    Iq2Xs,
    Iq3Xxs,
    Iq1S,
    Iq4Nl,
    Iq3S,
    Iq2S,
    Iq4Xs,
    Bf16,
    Unknown(u32),
}

impl GgmlType {
    pub fn from_u32(v: u32) -> Self {
        match v {
            0 => Self::F32,
            1 => Self::F16,
            2 => Self::Q4_0,
            3 => Self::Q4_1,
            6 => Self::Q5_0,
            7 => Self::Q5_1,
            8 => Self::Q8_0,
            9 => Self::Q8_1,
            10 => Self::Q2K,
            11 => Self::Q3K,
            12 => Self::Q4K,
            13 => Self::Q5K,
            14 => Self::Q6K,
            15 => Self::Q8K,
            16 => Self::Iq2Xxs,
            17 => Self::Iq2Xs,
            18 => Self::Iq3Xxs,
            19 => Self::Iq1S,
            20 => Self::Iq4Nl,
            21 => Self::Iq3S,
            22 => Self::Iq2S,
            23 => Self::Iq4Xs,
            30 => Self::Bf16,
            other => Self::Unknown(other),
        }
    }

    pub fn label(self) -> &'static str {
        match self {
            Self::F32 => "F32",
            Self::F16 => "F16",
            Self::Q4_0 => "Q4_0",
            Self::Q4_1 => "Q4_1",
            Self::Q5_0 => "Q5_0",
            Self::Q5_1 => "Q5_1",
            Self::Q8_0 => "Q8_0",
            Self::Q8_1 => "Q8_1",
            Self::Q2K => "Q2_K",
            Self::Q3K => "Q3_K",
            Self::Q4K => "Q4_K",
            Self::Q5K => "Q5_K",
            Self::Q6K => "Q6_K",
            Self::Q8K => "Q8_K",
            Self::Iq2Xxs => "IQ2_XXS",
            Self::Iq2Xs => "IQ2_XS",
            Self::Iq3Xxs => "IQ3_XXS",
            Self::Iq1S => "IQ1_S",
            Self::Iq4Nl => "IQ4_NL",
            Self::Iq3S => "IQ3_S",
            Self::Iq2S => "IQ2_S",
            Self::Iq4Xs => "IQ4_XS",
            Self::Bf16 => "BF16",
            Self::Unknown(_) => "UNKNOWN",
        }
    }

    pub fn supports_rax_d3d12_dp4a(self) -> bool {
        matches!(self, Self::Q4_0 | Self::Q4K | Self::Q6K)
    }
}

#[derive(Debug, Clone, Serialize)]
pub struct GgufInspectionReport {
    pub version: u32,
    pub tensor_count: u64,
    pub kv_count: u64,
    pub architecture: String,
    pub model_name: String,
    pub context_length: u64,
    pub embedding_length: u64,
    pub block_count: u64,
    pub head_count: u64,
    pub head_count_kv: u64,
    pub file_size_bytes: u64,
    pub estimated_kv_cache_mb: u64,
    pub estimated_runtime_mb: u64,
    pub fits_xbox_app_mode: bool,
    pub fits_xbox_game_mode: bool,
    pub recommended_backend: String,
    pub tensor_type_counts: BTreeMap<String, u64>,
    pub truncated_header: bool,
}

struct Cursor<'a> {
    buf: &'a [u8],
    pos: usize,
}

impl<'a> Cursor<'a> {
    fn new(buf: &'a [u8]) -> Self {
        Self { buf, pos: 0 }
    }

    fn read_bytes(&mut self, n: usize) -> Option<&'a [u8]> {
        let end = self.pos.checked_add(n)?;
        if end > self.buf.len() {
            return None;
        }
        let slice = &self.buf[self.pos..end];
        self.pos = end;
        Some(slice)
    }

    fn read_u8(&mut self) -> Option<u8> {
        Some(self.read_bytes(1)?[0])
    }

    fn read_u16(&mut self) -> Option<u16> {
        let b = self.read_bytes(2)?;
        Some(u16::from_le_bytes([b[0], b[1]]))
    }

    fn read_u32(&mut self) -> Option<u32> {
        let b = self.read_bytes(4)?;
        Some(u32::from_le_bytes([b[0], b[1], b[2], b[3]]))
    }

    fn read_u64(&mut self) -> Option<u64> {
        let b = self.read_bytes(8)?;
        Some(u64::from_le_bytes([
            b[0], b[1], b[2], b[3], b[4], b[5], b[6], b[7],
        ]))
    }

    fn read_string(&mut self) -> Option<String> {
        let len = self.read_u64()? as usize;
        if len > 4 * 1024 * 1024 {
            return None;
        }
        let b = self.read_bytes(len)?;
        Some(String::from_utf8_lossy(b).into_owned())
    }

    fn skip_scalar(&mut self, value_type: u32) -> Option<()> {
        match value_type {
            0 | 1 | 7 => {
                self.read_u8()?;
            }
            2 | 3 => {
                self.read_u16()?;
            }
            4..=6 => {
                self.read_u32()?;
            }
            8 => {
                let len = self.read_u64()? as usize;
                self.read_bytes(len)?;
            }
            9 => {
                let elem_type = self.read_u32()?;
                let count = self.read_u64()?;
                for _ in 0..count.min(1_000_000) {
                    self.skip_scalar(elem_type)?;
                }
                if count > 1_000_000 {
                    return None;
                }
            }
            10..=12 => {
                self.read_u64()?;
            }
            _ => return None,
        }
        Some(())
    }

    fn read_u64_like(&mut self, value_type: u32) -> Option<u64> {
        match value_type {
            0 => Some(u64::from(self.read_u8()?)),
            1 => Some(self.read_u8()? as i8 as i64 as u64),
            2 => Some(u64::from(self.read_u16()?)),
            3 => Some(self.read_u16()? as i16 as i64 as u64),
            4 => Some(u64::from(self.read_u32()?)),
            5 => Some(self.read_u32()? as i32 as i64 as u64),
            10 => self.read_u64(),
            11 => self.read_u64(),
            other => {
                self.skip_scalar(other)?;
                None
            }
        }
    }
}

/// Decodes standard base64 (ignoring ASCII whitespace) without external dependencies.
pub fn decode_base64(input: &str) -> Result<Vec<u8>, String> {
    let mut out = Vec::with_capacity((input.len() * 3) / 4);
    let mut quad = [0u8; 4];
    let mut qlen = 0usize;
    let mut pad = 0usize;

    for b in input.bytes() {
        if b.is_ascii_whitespace() {
            continue;
        }
        if b == b'=' {
            quad[qlen] = 0;
            qlen += 1;
            pad += 1;
        } else {
            if pad > 0 {
                return Err("Invalid base64 padding".to_string());
            }
            let val = match b {
                b'A'..=b'Z' => b - b'A',
                b'a'..=b'z' => b - b'a' + 26,
                b'0'..=b'9' => b - b'0' + 52,
                b'+' => 62,
                b'/' => 63,
                _ => return Err(format!("Invalid base64 byte: {}", b)),
            };
            quad[qlen] = val;
            qlen += 1;
        }

        if qlen == 4 {
            let n = (u32::from(quad[0]) << 18)
                | (u32::from(quad[1]) << 12)
                | (u32::from(quad[2]) << 6)
                | u32::from(quad[3]);
            out.push(((n >> 16) & 0xFF) as u8);
            if pad < 2 {
                out.push(((n >> 8) & 0xFF) as u8);
            }
            if pad == 0 {
                out.push((n & 0xFF) as u8);
            }
            qlen = 0;
            pad = 0;
        }
    }

    if qlen != 0 {
        return Err("Truncated base64 input".to_string());
    }
    Ok(out)
}

/// Inspects a GGUF v2/v3 header slice and computes Xbox Series S memory admission.
pub fn inspect_gguf_header(
    header_bytes: &[u8],
    file_size_bytes: u64,
    target_ctx: u64,
) -> Result<GgufInspectionReport, String> {
    let mut cur = Cursor::new(header_bytes);
    let magic = cur
        .read_bytes(4)
        .ok_or_else(|| "Buffer too short for GGUF magic".to_string())?;
    if magic != GGUF_MAGIC {
        return Err("Invalid GGUF magic (expected 'GGUF')".to_string());
    }

    let version = cur
        .read_u32()
        .ok_or_else(|| "Truncated GGUF version".to_string())?;
    if !(2..=3).contains(&version) {
        return Err(format!("Unsupported GGUF version {}", version));
    }

    let tensor_count = cur
        .read_u64()
        .ok_or_else(|| "Truncated GGUF tensor count".to_string())?;
    let kv_count = cur
        .read_u64()
        .ok_or_else(|| "Truncated GGUF KV count".to_string())?;

    let mut architecture = String::new();
    let mut model_name = String::new();
    let mut context_length = 0u64;
    let mut embedding_length = 0u64;
    let mut block_count = 0u64;
    let mut head_count = 0u64;
    let mut head_count_kv = 0u64;
    let mut truncated_header = false;

    for _ in 0..kv_count.min(4096) {
        let Some(key) = cur.read_string() else {
            truncated_header = true;
            break;
        };
        let Some(vtype) = cur.read_u32() else {
            truncated_header = true;
            break;
        };

        if key == "general.architecture" && vtype == 8 {
            match cur.read_string() {
                Some(v) => architecture = v,
                None => {
                    truncated_header = true;
                    break;
                }
            }
        } else if key == "general.name" && vtype == 8 {
            match cur.read_string() {
                Some(v) => model_name = v,
                None => {
                    truncated_header = true;
                    break;
                }
            }
        } else if key.ends_with(".context_length") {
            match cur.read_u64_like(vtype) {
                Some(v) => context_length = v,
                None => {
                    truncated_header = true;
                    break;
                }
            }
        } else if key.ends_with(".embedding_length") {
            match cur.read_u64_like(vtype) {
                Some(v) => embedding_length = v,
                None => {
                    truncated_header = true;
                    break;
                }
            }
        } else if key.ends_with(".block_count") {
            match cur.read_u64_like(vtype) {
                Some(v) => block_count = v,
                None => {
                    truncated_header = true;
                    break;
                }
            }
        } else if key.ends_with(".attention.head_count") {
            match cur.read_u64_like(vtype) {
                Some(v) => head_count = v,
                None => {
                    truncated_header = true;
                    break;
                }
            }
        } else if key.ends_with(".attention.head_count_kv") {
            match cur.read_u64_like(vtype) {
                Some(v) => head_count_kv = v,
                None => {
                    truncated_header = true;
                    break;
                }
            }
        } else if cur.skip_scalar(vtype).is_none() {
            truncated_header = true;
            break;
        }
    }

    let mut tensor_type_counts: BTreeMap<String, u64> = BTreeMap::new();
    let mut dp4a_tensors = 0u64;
    let mut parsed_tensors = 0u64;

    if !truncated_header {
        for _ in 0..tensor_count.min(4096) {
            let Some(_name) = cur.read_string() else {
                truncated_header = true;
                break;
            };
            let Some(n_dims) = cur.read_u32() else {
                truncated_header = true;
                break;
            };
            let mut dims_ok = true;
            for _ in 0..n_dims.min(8) {
                if cur.read_u64().is_none() {
                    dims_ok = false;
                    break;
                }
            }
            if !dims_ok {
                truncated_header = true;
                break;
            }
            let Some(dtype_raw) = cur.read_u32() else {
                truncated_header = true;
                break;
            };
            if cur.read_u64().is_none() {
                truncated_header = true;
                break;
            }
            let dtype = GgmlType::from_u32(dtype_raw);
            *tensor_type_counts
                .entry(dtype.label().to_string())
                .or_insert(0) += 1;
            if dtype.supports_rax_d3d12_dp4a() {
                dp4a_tensors += 1;
            }
            parsed_tensors += 1;
        }
    }

    let effective_ctx = if target_ctx > 0 {
        if context_length > 0 {
            target_ctx.min(context_length)
        } else {
            target_ctx
        }
    } else if context_length > 0 {
        context_length.min(4096)
    } else {
        2048
    };

    // Estimate F16 KV cache bytes: 2 (K+V) * blocks * kv_heads * head_dim * ctx * 2 bytes
    let kv_heads = if head_count_kv > 0 {
        head_count_kv
    } else {
        head_count
    };
    let head_dim = if head_count > 0 && embedding_length > 0 {
        embedding_length / head_count
    } else {
        128
    };
    let kv_bytes = 2u64
        .saturating_mul(block_count)
        .saturating_mul(kv_heads)
        .saturating_mul(head_dim)
        .saturating_mul(effective_ctx)
        .saturating_mul(2);
    let estimated_kv_cache_mb = kv_bytes.div_ceil(1024 * 1024);

    // Total runtime estimate = weights on disk + KV cache + ~160 MB runtime/activations/UI overhead
    let weights_mb = file_size_bytes.div_ceil(1024 * 1024);
    let estimated_runtime_mb = weights_mb
        .saturating_add(estimated_kv_cache_mb)
        .saturating_add(160);

    let fits_xbox_app_mode = estimated_runtime_mb <= XBOX_APP_MODE_SAFE_MB;
    let fits_xbox_game_mode = estimated_runtime_mb <= XBOX_GAME_MODE_SAFE_MB;

    let recommended_backend = if !fits_xbox_game_mode {
        "exceeds_series_s_budget".to_string()
    } else if parsed_tensors > 0 && dp4a_tensors * 2 >= parsed_tensors {
        "d3d12_gpu_dp4a".to_string()
    } else {
        "cpu_hybrid".to_string()
    };

    Ok(GgufInspectionReport {
        version,
        tensor_count,
        kv_count,
        architecture: if architecture.is_empty() {
            "unknown".to_string()
        } else {
            architecture
        },
        model_name,
        context_length,
        embedding_length,
        block_count,
        head_count,
        head_count_kv,
        file_size_bytes,
        estimated_kv_cache_mb,
        estimated_runtime_mb,
        fits_xbox_app_mode,
        fits_xbox_game_mode,
        recommended_backend,
        tensor_type_counts,
        truncated_header,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn push_str(buf: &mut Vec<u8>, s: &str) {
        buf.extend_from_slice(&(s.len() as u64).to_le_bytes());
        buf.extend_from_slice(s.as_bytes());
    }

    fn build_synthetic_gguf() -> Vec<u8> {
        let mut buf = Vec::new();
        buf.extend_from_slice(b"GGUF");
        buf.extend_from_slice(&3u32.to_le_bytes()); // v3
        buf.extend_from_slice(&2u64.to_le_bytes()); // 2 tensors
        buf.extend_from_slice(&6u64.to_le_bytes()); // 6 KVs

        // 1. general.architecture = "qwen2"
        push_str(&mut buf, "general.architecture");
        buf.extend_from_slice(&8u32.to_le_bytes());
        push_str(&mut buf, "qwen2");

        // 2. general.name = "Qwen2.5-Coder-1.5B"
        push_str(&mut buf, "general.name");
        buf.extend_from_slice(&8u32.to_le_bytes());
        push_str(&mut buf, "Qwen2.5-Coder-1.5B");

        // 3. qwen2.context_length = 32768
        push_str(&mut buf, "qwen2.context_length");
        buf.extend_from_slice(&4u32.to_le_bytes());
        buf.extend_from_slice(&32768u32.to_le_bytes());

        // 4. qwen2.embedding_length = 1536
        push_str(&mut buf, "qwen2.embedding_length");
        buf.extend_from_slice(&4u32.to_le_bytes());
        buf.extend_from_slice(&1536u32.to_le_bytes());

        // 5. qwen2.block_count = 28
        push_str(&mut buf, "qwen2.block_count");
        buf.extend_from_slice(&4u32.to_le_bytes());
        buf.extend_from_slice(&28u32.to_le_bytes());

        // 6. qwen2.attention.head_count = 12
        push_str(&mut buf, "qwen2.attention.head_count");
        buf.extend_from_slice(&4u32.to_le_bytes());
        buf.extend_from_slice(&12u32.to_le_bytes());

        // Tensor 1: blk.0.attn_q.weight (Q4_K = 12)
        push_str(&mut buf, "blk.0.attn_q.weight");
        buf.extend_from_slice(&2u32.to_le_bytes());
        buf.extend_from_slice(&1536u64.to_le_bytes());
        buf.extend_from_slice(&1536u64.to_le_bytes());
        buf.extend_from_slice(&12u32.to_le_bytes());
        buf.extend_from_slice(&0u64.to_le_bytes());

        // Tensor 2: blk.0.attn_k.weight (Q4_K = 12)
        push_str(&mut buf, "blk.0.attn_k.weight");
        buf.extend_from_slice(&2u32.to_le_bytes());
        buf.extend_from_slice(&1536u64.to_le_bytes());
        buf.extend_from_slice(&256u64.to_le_bytes());
        buf.extend_from_slice(&12u32.to_le_bytes());
        buf.extend_from_slice(&4096u64.to_le_bytes());

        buf
    }

    #[test]
    fn parses_synthetic_gguf_and_computes_xbox_admission() {
        let raw = build_synthetic_gguf();
        let report = inspect_gguf_header(&raw, 986 * 1024 * 1024, 4096).expect("valid gguf");
        assert_eq!(report.version, 3);
        assert_eq!(report.architecture, "qwen2");
        assert_eq!(report.model_name, "Qwen2.5-Coder-1.5B");
        assert_eq!(report.block_count, 28);
        assert_eq!(report.tensor_type_counts.get("Q4_K"), Some(&2));
        assert!(!report.fits_xbox_app_mode);
        assert!(report.fits_xbox_game_mode);
        assert_eq!(report.recommended_backend, "d3d12_gpu_dp4a");
        assert!(!report.truncated_header);
    }

    #[test]
    fn rejects_invalid_magic_and_decodes_base64() {
        assert!(inspect_gguf_header(b"NOTG", 1024, 2048).is_err());
        let decoded = decode_base64("R0dVRg==").expect("valid b64");
        assert_eq!(decoded, b"GGUF");
    }
}

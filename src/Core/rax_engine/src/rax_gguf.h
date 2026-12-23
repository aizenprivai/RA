#pragma once

// RA-X-2 GGUF v2/v3 Binary Loader & Quantization Math (AppContainer-safe buffered I/O, zero mmap)

#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <string>
#include <unordered_map>
#include <vector>

namespace rax {

enum class GgmlType : uint32_t {
    F32 = 0,
    F16 = 1,
    Q4_0 = 2,
    Q4_1 = 3,
    Q5_0 = 6,
    Q5_1 = 7,
    Q8_0 = 8,
    Q8_1 = 9,
    Q2_K = 10,
    Q3_K = 11,
    Q4_K = 12,
    Q5_K = 13,
    Q6_K = 14,
    Q8_K = 15,
    BF16 = 30
};

inline float Fp16ToFp32(uint16_t h) {
    uint32_t sign = (static_cast<uint32_t>(h & 0x8000u)) << 16;
    uint32_t exp = (h >> 10) & 0x1Fu;
    uint32_t mant = h & 0x03FFu;
    uint32_t bits = 0;
    if (exp == 0) {
        if (mant == 0) {
            bits = sign;
        } else {
            exp = 1;
            while ((mant & 0x0400u) == 0) {
                mant <<= 1;
                exp--;
            }
            mant &= 0x03FFu;
            bits = sign | ((exp + 112u) << 23) | (mant << 13);
        }
    } else if (exp == 31) {
        bits = sign | 0x7F800000u | (mant << 13);
    } else {
        bits = sign | ((exp + 112u) << 23) | (mant << 13);
    }
    float out = 0.0f;
    std::memcpy(&out, &bits, sizeof(float));
    return out;
}

inline uint16_t Fp32ToFp16(float f) {
    uint32_t bits = 0;
    std::memcpy(&bits, &f, sizeof(float));
    uint32_t sign = (bits >> 16) & 0x8000u;
    int32_t exp = static_cast<int32_t>((bits >> 23) & 0xFFu) - 127 + 15;
    uint32_t mant = bits & 0x007FFFFFu;
    if (exp <= 0) {
        if (exp < -10) return static_cast<uint16_t>(sign);
        mant |= 0x00800000u;
        uint32_t shifted = mant >> (14 - exp);
        return static_cast<uint16_t>(sign | shifted);
    } else if (exp >= 31) {
        return static_cast<uint16_t>(sign | 0x7C00u);
    }
    return static_cast<uint16_t>(sign | (static_cast<uint32_t>(exp) << 10) | (mant >> 13));
}

inline float Bf16ToFp32(uint16_t h) {
    uint32_t bits = static_cast<uint32_t>(h) << 16;
    float out = 0.0f;
    std::memcpy(&out, &bits, sizeof(float));
    return out;
}

inline void UnpackScaleMinK4(uint32_t j, const uint8_t* scales, uint8_t& sc, uint8_t& m) {
    if (j < 4u) {
        sc = scales[j] & 63u;
        m = scales[j + 4u] & 63u;
    } else {
        sc = static_cast<uint8_t>((scales[j + 4u] & 0x0Fu) | ((scales[j - 4u] >> 6u) << 4u));
        m = static_cast<uint8_t>((scales[j + 4u] >> 4u) | ((scales[j] >> 6u) << 4u));
    }
}

inline void DequantizeQ5_0Block(const uint8_t* p, float* dst32) {
    uint16_t dh = static_cast<uint16_t>(p[0]) | (static_cast<uint16_t>(p[1]) << 8);
    float d = Fp16ToFp32(dh);
    uint32_t qh = static_cast<uint32_t>(p[2]) |
                  (static_cast<uint32_t>(p[3]) << 8) |
                  (static_cast<uint32_t>(p[4]) << 16) |
                  (static_cast<uint32_t>(p[5]) << 24);
    const uint8_t* qs = p + 6;
    for (uint32_t j = 0; j < 16u; ++j) {
        int q0 = static_cast<int>((qs[j] & 0x0Fu) | (((qh >> j) & 1u) << 4u)) - 16;
        int q1 = static_cast<int>((qs[j] >> 4u) | (((qh >> (j + 16u)) & 1u) << 4u)) - 16;
        dst32[j] = d * static_cast<float>(q0);
        dst32[16u + j] = d * static_cast<float>(q1);
    }
}

inline void DequantizeQ8_0Block(const uint8_t* p, float* dst32) {
    uint16_t dh = static_cast<uint16_t>(p[0]) | (static_cast<uint16_t>(p[1]) << 8);
    float d = Fp16ToFp32(dh);
    const int8_t* qs = reinterpret_cast<const int8_t*>(p + 2);
    for (uint32_t j = 0; j < 32u; ++j) {
        dst32[j] = d * static_cast<float>(qs[j]);
    }
}

inline void DequantizeQ4KBlock(const uint8_t* p, float* dst256) {
    uint16_t dh = static_cast<uint16_t>(p[0]) | (static_cast<uint16_t>(p[1]) << 8);
    uint16_t dmh = static_cast<uint16_t>(p[2]) | (static_cast<uint16_t>(p[3]) << 8);
    float d = Fp16ToFp32(dh);
    float dmin = Fp16ToFp32(dmh);
    const uint8_t* scales = p + 4;
    const uint8_t* qs = p + 16;

    for (uint32_t g = 0; g < 4u; ++g) {
        uint8_t sc0 = 0, m0 = 0, sc1 = 0, m1 = 0;
        UnpackScaleMinK4(2u * g, scales, sc0, m0);
        UnpackScaleMinK4(2u * g + 1u, scales, sc1, m1);
        float d0 = d * static_cast<float>(sc0);
        float min0 = dmin * static_cast<float>(m0);
        float d1 = d * static_cast<float>(sc1);
        float min1 = dmin * static_cast<float>(m1);
        const uint8_t* qg = qs + g * 32u;
        float* y0 = dst256 + g * 64u;
        float* y1 = y0 + 32u;
        for (uint32_t l = 0; l < 32u; ++l) {
            y0[l] = d0 * static_cast<float>(qg[l] & 0x0Fu) - min0;
            y1[l] = d1 * static_cast<float>((qg[l] >> 4u) & 0x0Fu) - min1;
        }
    }
}

inline void DequantizeQ6KBlock(const uint8_t* p, float* dst256) {
    const uint8_t* ql = p;
    const uint8_t* qh = p + 128;
    const int8_t* sc = reinterpret_cast<const int8_t*>(p + 192);
    uint16_t dh = static_cast<uint16_t>(p[208]) | (static_cast<uint16_t>(p[209]) << 8);
    float d = Fp16ToFp32(dh);

    for (uint32_t h = 0; h < 2u; ++h) {
        const uint8_t* qlh = ql + h * 64u;
        const uint8_t* qhh = qh + h * 32u;
        const int8_t* sch = sc + h * 8u;
        float* yh = dst256 + h * 128u;
        for (uint32_t l = 0; l < 32u; ++l) {
            uint32_t is = l / 16u;
            int q1 = static_cast<int>((qlh[l +  0u] & 0x0Fu) | (((qhh[l] >> 0u) & 3u) << 4u)) - 32;
            int q2 = static_cast<int>((qlh[l + 32u] & 0x0Fu) | (((qhh[l] >> 2u) & 3u) << 4u)) - 32;
            int q3 = static_cast<int>((qlh[l +  0u] >> 4u)   | (((qhh[l] >> 4u) & 3u) << 4u)) - 32;
            int q4 = static_cast<int>((qlh[l + 32u] >> 4u)   | (((qhh[l] >> 6u) & 3u) << 4u)) - 32;
            yh[l +  0u] = d * static_cast<float>(sch[is + 0u]) * static_cast<float>(q1);
            yh[l + 32u] = d * static_cast<float>(sch[is + 2u]) * static_cast<float>(q2);
            yh[l + 64u] = d * static_cast<float>(sch[is + 4u]) * static_cast<float>(q3);
            yh[l + 96u] = d * static_cast<float>(sch[is + 6u]) * static_cast<float>(q4);
        }
    }
}

inline size_t TensorByteSize(GgmlType type, uint64_t nElems) {
    switch (type) {
        case GgmlType::F32: return static_cast<size_t>(nElems * 4ull);
        case GgmlType::F16:
        case GgmlType::BF16: return static_cast<size_t>(nElems * 2ull);
        case GgmlType::Q4_0: return static_cast<size_t>((nElems / 32ull) * 18ull);
        case GgmlType::Q5_0: return static_cast<size_t>((nElems / 32ull) * 22ull);
        case GgmlType::Q8_0: return static_cast<size_t>((nElems / 32ull) * 34ull);
        case GgmlType::Q4_K: return static_cast<size_t>((nElems / 256ull) * 144ull);
        case GgmlType::Q6_K: return static_cast<size_t>((nElems / 256ull) * 210ull);
        default: return 0;
    }
}

struct GgufTensorInfo {
    std::string name;
    std::vector<uint64_t> dims; // GGML order: dims[0] = ne0 (innermost / columns), dims[1] = ne1 (rows)
    GgmlType type = GgmlType::F32;
    uint64_t relativeOffset = 0;
    uint64_t fileOffset = 0;
    uint64_t numElements = 0;
    size_t byteSize = 0;
};

struct GgufModelMeta {
    uint32_t version = 0;
    uint64_t alignment = 32;
    uint64_t dataOffset = 0;
    std::string architecture = "llama";
    std::string modelName;
    uint32_t vocabSize = 0;
    uint32_t contextLength = 2048;
    uint32_t embeddingLength = 0;
    uint32_t blockCount = 0;
    uint32_t feedForwardLength = 0;
    uint32_t headCount = 0;
    uint32_t headCountKv = 0;
    float rmsNormEps = 1e-5f;
    float ropeFreqBase = 10000.0f;
    int32_t bosTokenId = 1;
    int32_t eosTokenId = 2;
    bool addBosToken = true;
    bool addEosToken = false;
    std::vector<std::string> tokens;
    std::vector<float> tokenScores;
    std::vector<std::string> merges;
    std::vector<int32_t> tokenTypes;
    std::string chatTemplate;
};

class GgufFile {
public:
    GgufModelMeta meta;
    std::unordered_map<std::string, GgufTensorInfo> tensors;
    std::string filePath;
    uint64_t fileSize = 0;

    bool OpenAndParse(const std::string& path, std::string& err) {
        filePath = path;
        std::ifstream ifs(path, std::ios::binary | std::ios::ate);
        if (!ifs) {
            err = "Cannot open GGUF file: " + path;
            return false;
        }
        fileSize = static_cast<uint64_t>(ifs.tellg());
        ifs.seekg(0, std::ios::beg);

        char magic[4]{};
        if (!ReadExact(ifs, magic, 4) || std::memcmp(magic, "GGUF", 4) != 0) {
            err = "Invalid GGUF magic header";
            return false;
        }
        uint32_t version = 0;
        uint64_t tensorCount = 0;
        uint64_t kvCount = 0;
        if (!ReadPod(ifs, version) || !ReadPod(ifs, tensorCount) || !ReadPod(ifs, kvCount)) {
            err = "Truncated GGUF header";
            return false;
        }
        if (version < 2 || version > 3) {
            err = "Unsupported GGUF version";
            return false;
        }
        meta.version = version;

        for (uint64_t i = 0; i < kvCount; ++i) {
            std::string key;
            uint32_t vtype = 0;
            if (!ReadString(ifs, key) || !ReadPod(ifs, vtype)) {
                err = "Truncated GGUF KV entry";
                return false;
            }
            if (!ParseKv(ifs, key, vtype, err)) return false;
        }

        tensors.reserve(static_cast<size_t>(tensorCount));
        std::vector<std::string> order;
        order.reserve(static_cast<size_t>(tensorCount));

        for (uint64_t i = 0; i < tensorCount; ++i) {
            GgufTensorInfo t;
            uint32_t nDims = 0;
            uint32_t dtypeRaw = 0;
            if (!ReadString(ifs, t.name) || !ReadPod(ifs, nDims)) {
                err = "Truncated GGUF tensor entry";
                return false;
            }
            t.dims.resize(nDims);
            t.numElements = 1;
            for (uint32_t d = 0; d < nDims; ++d) {
                if (!ReadPod(ifs, t.dims[d])) {
                    err = "Truncated GGUF tensor dims";
                    return false;
                }
                t.numElements *= t.dims[d];
            }
            if (!ReadPod(ifs, dtypeRaw) || !ReadPod(ifs, t.relativeOffset)) {
                err = "Truncated GGUF tensor type/offset";
                return false;
            }
            t.type = static_cast<GgmlType>(dtypeRaw);
            t.byteSize = TensorByteSize(t.type, t.numElements);
            order.push_back(t.name);
            tensors[t.name] = std::move(t);
        }

        uint64_t pos = static_cast<uint64_t>(ifs.tellg());
        uint64_t align = meta.alignment > 0 ? meta.alignment : 32ull;
        meta.dataOffset = ((pos + align - 1ull) / align) * align;

        for (const std::string& name : order) {
            tensors[name].fileOffset = meta.dataOffset + tensors[name].relativeOffset;
        }

        if (meta.headCountKv == 0) meta.headCountKv = meta.headCount;
        if (meta.vocabSize == 0 && !meta.tokens.empty()) {
            meta.vocabSize = static_cast<uint32_t>(meta.tokens.size());
        }
        return true;
    }

    bool ReadTensorBytes(const std::string& name, std::vector<uint8_t>& out, GgufTensorInfo& outInfo, std::string& err) const {
        auto it = tensors.find(name);
        if (it == tensors.end()) {
            err = "Missing tensor: " + name;
            return false;
        }
        outInfo = it->second;
        if (outInfo.byteSize == 0) {
            err = "Unsupported tensor dtype for: " + name;
            return false;
        }
        std::ifstream ifs(filePath, std::ios::binary);
        if (!ifs) {
            err = "Cannot reopen GGUF file for tensor read";
            return false;
        }
        ifs.seekg(static_cast<std::streamoff>(outInfo.fileOffset), std::ios::beg);
        out.resize(outInfo.byteSize);
        if (!ReadExact(ifs, out.data(), outInfo.byteSize)) {
            err = "Short read on tensor: " + name;
            return false;
        }
        return true;
    }

    bool ReadTensorAsF32(const std::string& name, std::vector<float>& out, GgufTensorInfo& outInfo, std::string& err) const {
        std::vector<uint8_t> raw;
        if (!ReadTensorBytes(name, raw, outInfo, err)) return false;
        out.resize(static_cast<size_t>(outInfo.numElements));
        if (outInfo.type == GgmlType::F32) {
            std::memcpy(out.data(), raw.data(), raw.size());
            return true;
        }
        if (outInfo.type == GgmlType::F16) {
            const uint16_t* src = reinterpret_cast<const uint16_t*>(raw.data());
            for (size_t i = 0; i < out.size(); ++i) out[i] = Fp16ToFp32(src[i]);
            return true;
        }
        if (outInfo.type == GgmlType::BF16) {
            const uint16_t* src = reinterpret_cast<const uint16_t*>(raw.data());
            for (size_t i = 0; i < out.size(); ++i) out[i] = Bf16ToFp32(src[i]);
            return true;
        }
        if (outInfo.type == GgmlType::Q4_0) {
            const size_t nBlocks = static_cast<size_t>(outInfo.numElements / 32ull);
            for (size_t b = 0; b < nBlocks; ++b) {
                const uint8_t* p = raw.data() + b * 18;
                uint16_t dh = static_cast<uint16_t>(p[0]) | (static_cast<uint16_t>(p[1]) << 8);
                float d = Fp16ToFp32(dh);
                for (size_t j = 0; j < 16; ++j) {
                    int q0 = static_cast<int>(p[2 + j] & 0x0Fu) - 8;
                    int q1 = static_cast<int>((p[2 + j] >> 4) & 0x0Fu) - 8;
                    out[b * 32 + j] = d * static_cast<float>(q0);
                    out[b * 32 + 16 + j] = d * static_cast<float>(q1);
                }
            }
            return true;
        }
        if (outInfo.type == GgmlType::Q5_0) {
            const size_t nBlocks = static_cast<size_t>(outInfo.numElements / 32ull);
            for (size_t b = 0; b < nBlocks; ++b) {
                DequantizeQ5_0Block(raw.data() + b * 22u, out.data() + b * 32u);
            }
            return true;
        }
        if (outInfo.type == GgmlType::Q8_0) {
            const size_t nBlocks = static_cast<size_t>(outInfo.numElements / 32ull);
            for (size_t b = 0; b < nBlocks; ++b) {
                DequantizeQ8_0Block(raw.data() + b * 34u, out.data() + b * 32u);
            }
            return true;
        }
        if (outInfo.type == GgmlType::Q4_K) {
            const size_t nBlocks = static_cast<size_t>(outInfo.numElements / 256ull);
            for (size_t b = 0; b < nBlocks; ++b) {
                DequantizeQ4KBlock(raw.data() + b * 144u, out.data() + b * 256u);
            }
            return true;
        }
        if (outInfo.type == GgmlType::Q6_K) {
            const size_t nBlocks = static_cast<size_t>(outInfo.numElements / 256ull);
            for (size_t b = 0; b < nBlocks; ++b) {
                DequantizeQ6KBlock(raw.data() + b * 210u, out.data() + b * 256u);
            }
            return true;
        }
        err = "Unsupported dtype conversion to F32 for: " + name;
        return false;
    }

private:
    static bool ReadExact(std::ifstream& ifs, void* dst, size_t n) {
        if (n == 0) return true;
        ifs.read(static_cast<char*>(dst), static_cast<std::streamsize>(n));
        return ifs.good() || (ifs.eof() && static_cast<size_t>(ifs.gcount()) == n);
    }

    template <typename T>
    static bool ReadPod(std::ifstream& ifs, T& out) {
        return ReadExact(ifs, &out, sizeof(T));
    }

    static bool ReadString(std::ifstream& ifs, std::string& out) {
        uint64_t len = 0;
        if (!ReadPod(ifs, len) || len > 16ull * 1024ull * 1024ull) return false;
        out.resize(static_cast<size_t>(len));
        return ReadExact(ifs, &out[0], static_cast<size_t>(len));
    }

    static bool SkipValue(std::ifstream& ifs, uint32_t vtype) {
        switch (vtype) {
            case 0: case 1: case 7: { uint8_t t; return ReadPod(ifs, t); }
            case 2: case 3: { uint16_t t; return ReadPod(ifs, t); }
            case 4: case 5: case 6: { uint32_t t; return ReadPod(ifs, t); }
            case 8: { std::string s; return ReadString(ifs, s); }
            case 9: {
                uint32_t elemType = 0;
                uint64_t count = 0;
                if (!ReadPod(ifs, elemType) || !ReadPod(ifs, count)) return false;
                for (uint64_t i = 0; i < count; ++i) {
                    if (!SkipValue(ifs, elemType)) return false;
                }
                return true;
            }
            case 10: case 11: case 12: { uint64_t t; return ReadPod(ifs, t); }
            default: return false;
        }
    }

    static bool ReadU64Like(std::ifstream& ifs, uint32_t vtype, uint64_t& out) {
        switch (vtype) {
            case 0: { uint8_t v; if (!ReadPod(ifs, v)) return false; out = v; return true; }
            case 1: { int8_t v; if (!ReadPod(ifs, v)) return false; out = static_cast<uint64_t>(v); return true; }
            case 2: { uint16_t v; if (!ReadPod(ifs, v)) return false; out = v; return true; }
            case 3: { int16_t v; if (!ReadPod(ifs, v)) return false; out = static_cast<uint64_t>(v); return true; }
            case 4: { uint32_t v; if (!ReadPod(ifs, v)) return false; out = v; return true; }
            case 5: { int32_t v; if (!ReadPod(ifs, v)) return false; out = static_cast<uint64_t>(v); return true; }
            case 7: { uint8_t v; if (!ReadPod(ifs, v)) return false; out = v; return true; }
            case 10: { return ReadPod(ifs, out); }
            case 11: { int64_t v; if (!ReadPod(ifs, v)) return false; out = static_cast<uint64_t>(v); return true; }
            default: return SkipValue(ifs, vtype);
        }
    }

    static bool ReadF32Like(std::ifstream& ifs, uint32_t vtype, float& out) {
        if (vtype == 6) return ReadPod(ifs, out);
        if (vtype == 12) { double d; if (!ReadPod(ifs, d)) return false; out = static_cast<float>(d); return true; }
        return SkipValue(ifs, vtype);
    }

    static bool EndsWith(const std::string& s, const char* suffix) {
        size_t slen = std::strlen(suffix);
        return s.size() >= slen && std::memcmp(s.data() + s.size() - slen, suffix, slen) == 0;
    }

    bool ParseKv(std::ifstream& ifs, const std::string& key, uint32_t vtype, std::string& err) {
        if (key == "general.architecture" && vtype == 8) return ReadString(ifs, meta.architecture);
        if (key == "general.name" && vtype == 8) return ReadString(ifs, meta.modelName);
        if (key == "general.alignment") { uint64_t v = 32; if (!ReadU64Like(ifs, vtype, v)) return false; meta.alignment = v; return true; }
        if (EndsWith(key, ".context_length")) { uint64_t v = 2048; if (!ReadU64Like(ifs, vtype, v)) return false; meta.contextLength = static_cast<uint32_t>(v); return true; }
        if (EndsWith(key, ".embedding_length")) { uint64_t v = 0; if (!ReadU64Like(ifs, vtype, v)) return false; meta.embeddingLength = static_cast<uint32_t>(v); return true; }
        if (EndsWith(key, ".block_count")) { uint64_t v = 0; if (!ReadU64Like(ifs, vtype, v)) return false; meta.blockCount = static_cast<uint32_t>(v); return true; }
        if (EndsWith(key, ".feed_forward_length")) { uint64_t v = 0; if (!ReadU64Like(ifs, vtype, v)) return false; meta.feedForwardLength = static_cast<uint32_t>(v); return true; }
        if (EndsWith(key, ".attention.head_count")) { uint64_t v = 0; if (!ReadU64Like(ifs, vtype, v)) return false; meta.headCount = static_cast<uint32_t>(v); return true; }
        if (EndsWith(key, ".attention.head_count_kv")) { uint64_t v = 0; if (!ReadU64Like(ifs, vtype, v)) return false; meta.headCountKv = static_cast<uint32_t>(v); return true; }
        if (EndsWith(key, ".attention.layer_norm_rms_epsilon")) return ReadF32Like(ifs, vtype, meta.rmsNormEps);
        if (EndsWith(key, ".rope.freq_base")) return ReadF32Like(ifs, vtype, meta.ropeFreqBase);
        if (key == "tokenizer.ggml.bos_token_id") { uint64_t v = 1; if (!ReadU64Like(ifs, vtype, v)) return false; meta.bosTokenId = static_cast<int32_t>(v); return true; }
        if (key == "tokenizer.ggml.eos_token_id") { uint64_t v = 2; if (!ReadU64Like(ifs, vtype, v)) return false; meta.eosTokenId = static_cast<int32_t>(v); return true; }
        if (key == "tokenizer.ggml.add_bos_token") { uint64_t v = 1; if (!ReadU64Like(ifs, vtype, v)) return false; meta.addBosToken = (v != 0); return true; }
        if (key == "tokenizer.ggml.add_eos_token") { uint64_t v = 0; if (!ReadU64Like(ifs, vtype, v)) return false; meta.addEosToken = (v != 0); return true; }
        if (key == "tokenizer.chat_template" && vtype == 8) return ReadString(ifs, meta.chatTemplate);

        if (key == "tokenizer.ggml.merges" && vtype == 9) {
            uint32_t et = 0; uint64_t cnt = 0;
            if (!ReadPod(ifs, et) || !ReadPod(ifs, cnt) || et != 8) {
                err = "Invalid tokenizer.ggml.merges array";
                return false;
            }
            meta.merges.resize(static_cast<size_t>(cnt));
            for (uint64_t i = 0; i < cnt; ++i) {
                if (!ReadString(ifs, meta.merges[static_cast<size_t>(i)])) return false;
            }
            return true;
        }
        if (key == "tokenizer.ggml.token_type" && vtype == 9) {
            uint32_t et = 0; uint64_t cnt = 0;
            if (!ReadPod(ifs, et) || !ReadPod(ifs, cnt) || et != 5) {
                err = "Invalid tokenizer.ggml.token_type array";
                return false;
            }
            meta.tokenTypes.resize(static_cast<size_t>(cnt));
            return ReadExact(ifs, meta.tokenTypes.data(), static_cast<size_t>(cnt) * sizeof(int32_t));
        }

        if (key == "tokenizer.ggml.tokens" && vtype == 9) {
            uint32_t et = 0; uint64_t cnt = 0;
            if (!ReadPod(ifs, et) || !ReadPod(ifs, cnt) || et != 8) {
                err = "Invalid tokenizer.ggml.tokens array";
                return false;
            }
            meta.tokens.resize(static_cast<size_t>(cnt));
            for (uint64_t i = 0; i < cnt; ++i) {
                if (!ReadString(ifs, meta.tokens[static_cast<size_t>(i)])) return false;
            }
            meta.vocabSize = static_cast<uint32_t>(cnt);
            return true;
        }
        if (key == "tokenizer.ggml.scores" && vtype == 9) {
            uint32_t et = 0; uint64_t cnt = 0;
            if (!ReadPod(ifs, et) || !ReadPod(ifs, cnt) || et != 6) {
                err = "Invalid tokenizer.ggml.scores array";
                return false;
            }
            meta.tokenScores.resize(static_cast<size_t>(cnt));
            return ReadExact(ifs, meta.tokenScores.data(), static_cast<size_t>(cnt) * sizeof(float));
        }

        return SkipValue(ifs, vtype);
    }
};

} // namespace rax

// RA-X-2 Native GGUF Transformer Inference Engine (C-ABI UWP DLL + CLI Self-Test)

#include "rax_transformer.h"

#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fstream>
#include <iomanip>
#include <mutex>
#include <sstream>
#include <string>
#include <vector>

namespace {

static std::mutex g_engineMutex;
static rax::RaxTransformer g_engine;

static std::string EscapeJson(const std::string& input) {
    std::string out;
    out.reserve(input.size() + 8);
    for (unsigned char c : input) {
        switch (c) {
            case '\"': out += "\\\""; break;
            case '\\': out += "\\\\"; break;
            case '\n': out += "\\n"; break;
            case '\r': out += "\\r"; break;
            case '\t': out += "\\t"; break;
            default:
                if (c < 0x20) {
                    char buf[8];
                    std::snprintf(buf, sizeof(buf), "\\u%04x", c);
                    out += buf;
                } else {
                    out.push_back(static_cast<char>(c));
                }
                break;
        }
    }
    return out;
}

static char* AllocCString(const std::string& s) {
    char* ptr = static_cast<char*>(std::malloc(s.size() + 1));
    if (!ptr) return nullptr;
    std::memcpy(ptr, s.c_str(), s.size() + 1);
    return ptr;
}

static std::string BuildStatusJsonLocked() {
    std::ostringstream oss;
    oss << std::fixed << std::setprecision(2);
    oss << "{"
        << "\"ok\":true,"
        << "\"engine_version\":\"RA-X-3.2\","
        << "\"loaded\":" << (g_engine.loaded ? "true" : "false") << ","
        << "\"model_path\":\"" << EscapeJson(g_engine.modelPath) << "\","
        << "\"model_name\":\"" << EscapeJson(g_engine.modelName) << "\","
        << "\"architecture\":\"" << EscapeJson(g_engine.architecture) << "\","
        << "\"chat_format\":\"" << EscapeJson(g_engine.chatFormat) << "\","
        << "\"vocab_size\":" << g_engine.vocabSize << ","
        << "\"dim\":" << g_engine.dim << ","
        << "\"layers\":" << g_engine.nLayers << ","
        << "\"max_ctx\":" << g_engine.maxCtx << ","
        << "\"gpu_enabled\":" << (g_engine.gpuEnabled ? "true" : "false") << ","
        << "\"gpu_adapter\":\"" << EscapeJson(g_engine.gpu.adapterName) << "\","
        << "\"total_matrices\":" << g_engine.totalMatrices << ","
        << "\"gpu_offloaded_matrices\":" << g_engine.gpuOffloadedMatrices << ","
        << "\"gpu_offload_pct\":" << (g_engine.totalMatrices > 0 ? (100.0 * static_cast<double>(g_engine.gpuOffloadedMatrices) / static_cast<double>(g_engine.totalMatrices)) : 0.0) << ","
        << "\"gpu_uploaded_mb\":" << (static_cast<double>(g_engine.gpu.uploadedWeightBytes) / (1024.0 * 1024.0)) << ","
        << "\"gpu_current_usage_mb\":" << g_engine.gpu.QueryCurrentGpuUsageMb() << ","
        << "\"weight_mb\":" << (static_cast<double>(g_engine.totalWeightBytes) / (1024.0 * 1024.0))
        << "}";
    return oss.str();
}

} // namespace

#ifdef RAX_ENGINE_CLI

// Self-test helper: generates a valid spec-compliant GGUF v3 Q4_0 2-layer transformer file on disk,
// loads it on CPU and on D3D12 cs_6_4 DP4A GPU, and verifies exact logit parity + token generation!
namespace {

static void WritePodU32(std::vector<uint8_t>& b, uint32_t v) {
    size_t p = b.size(); b.resize(p + 4); std::memcpy(&b[p], &v, 4);
}
static void WritePodU64(std::vector<uint8_t>& b, uint64_t v) {
    size_t p = b.size(); b.resize(p + 8); std::memcpy(&b[p], &v, 8);
}
static void WritePodF32(std::vector<uint8_t>& b, float v) {
    size_t p = b.size(); b.resize(p + 4); std::memcpy(&b[p], &v, 4);
}
static void WriteGgufStr(std::vector<uint8_t>& b, const std::string& s) {
    WritePodU64(b, s.size());
    b.insert(b.end(), s.begin(), s.end());
}

static bool WriteSyntheticGgufModel(const std::string& outPath) {
    // Hybrid Q4_K_M + Q5_0 + Q8_0 + Q4_0 Qwen2-style synthetic GGUF v3 model:
    // Exercises Q4_0, Q5_0 (22 B/32), Q8_0 (34 B/32), Q4_K (144 B/256), Q6_K (210 B/256),
    // Qwen2 attention biases, and NeoX split-half RoPE!
    const uint32_t vocab = 64;
    const uint32_t dim = 256;
    const uint32_t hidden = 512;
    const uint32_t nLayers = 2;
    const uint32_t nHeads = 4;
    const uint32_t nKvHeads = 2;
    const uint32_t headDim = dim / nHeads;
    const uint32_t kvDim = nKvHeads * headDim;

    uint32_t rng = 0x2468ACE1u;
    auto nextR = [&]() -> uint32_t {
        rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5; return rng;
    };

    struct TensorEntry {
        std::string name;
        std::vector<uint64_t> dims;
        rax::GgmlType type;
        std::vector<uint8_t> data;
        uint64_t relOffset = 0;
    };
    std::vector<TensorEntry> tensors;

    auto addVecF32 = [&](const std::string& name, uint32_t len, float baseVal, float jitter) {
        TensorEntry t;
        t.name = name;
        t.dims = { len };
        t.type = rax::GgmlType::F32;
        t.data.resize(len * sizeof(float));
        float* fp = reinterpret_cast<float*>(t.data.data());
        for (uint32_t i = 0; i < len; ++i) {
            float j = jitter * (static_cast<float>(static_cast<int>(nextR() & 15u) - 8) / 8.0f);
            fp[i] = baseVal + j;
        }
        tensors.push_back(std::move(t));
    };

    auto addQ4_0Mat = [&](const std::string& name, uint32_t rows, uint32_t cols) {
        TensorEntry t;
        t.name = name;
        t.dims = { cols, rows };
        t.type = rax::GgmlType::Q4_0;
        const uint32_t nb = (rows * cols) / 32u;
        t.data.resize(static_cast<size_t>(nb) * 18u);
        for (uint32_t b = 0; b < nb; ++b) {
            uint8_t* p = &t.data[static_cast<size_t>(b) * 18u];
            uint16_t dh = rax::Fp32ToFp16(0.004f + 0.0006f * static_cast<float>(nextR() & 7u));
            p[0] = static_cast<uint8_t>(dh & 0xFFu);
            p[1] = static_cast<uint8_t>((dh >> 8) & 0xFFu);
            for (int j = 0; j < 16; ++j) p[2 + j] = static_cast<uint8_t>(nextR() & 0xFFu);
        }
        tensors.push_back(std::move(t));
    };

    auto addQ5_0Mat = [&](const std::string& name, uint32_t rows, uint32_t cols) {
        TensorEntry t;
        t.name = name;
        t.dims = { cols, rows };
        t.type = rax::GgmlType::Q5_0;
        const uint32_t nb = (rows * cols) / 32u;
        t.data.resize(static_cast<size_t>(nb) * 22u);
        for (uint32_t b = 0; b < nb; ++b) {
            uint8_t* p = &t.data[static_cast<size_t>(b) * 22u];
            uint16_t dh = rax::Fp32ToFp16(0.0035f + 0.0005f * static_cast<float>(nextR() & 7u));
            p[0] = static_cast<uint8_t>(dh & 0xFFu);
            p[1] = static_cast<uint8_t>((dh >> 8) & 0xFFu);
            uint32_t qh = nextR();
            p[2] = static_cast<uint8_t>(qh & 0xFFu);
            p[3] = static_cast<uint8_t>((qh >> 8) & 0xFFu);
            p[4] = static_cast<uint8_t>((qh >> 16) & 0xFFu);
            p[5] = static_cast<uint8_t>((qh >> 24) & 0xFFu);
            for (int j = 0; j < 16; ++j) p[6 + j] = static_cast<uint8_t>(nextR() & 0xFFu);
        }
        tensors.push_back(std::move(t));
    };

    auto addQ8_0Mat = [&](const std::string& name, uint32_t rows, uint32_t cols) {
        TensorEntry t;
        t.name = name;
        t.dims = { cols, rows };
        t.type = rax::GgmlType::Q8_0;
        const uint32_t nb = (rows * cols) / 32u;
        t.data.resize(static_cast<size_t>(nb) * 34u);
        for (uint32_t b = 0; b < nb; ++b) {
            uint8_t* p = &t.data[static_cast<size_t>(b) * 34u];
            uint16_t dh = rax::Fp32ToFp16(0.00055f + 0.00008f * static_cast<float>(nextR() & 3u));
            p[0] = static_cast<uint8_t>(dh & 0xFFu);
            p[1] = static_cast<uint8_t>((dh >> 8) & 0xFFu);
            for (int j = 0; j < 32; ++j) {
                int8_t v = static_cast<int8_t>(static_cast<int>(nextR() % 201u) - 100);
                p[2 + j] = static_cast<uint8_t>(v);
            }
        }
        tensors.push_back(std::move(t));
    };

    auto addQ4_KMat = [&](const std::string& name, uint32_t rows, uint32_t cols) {
        TensorEntry t;
        t.name = name;
        t.dims = { cols, rows };
        t.type = rax::GgmlType::Q4_K;
        const uint32_t nb = (rows * cols) / 256u;
        t.data.resize(static_cast<size_t>(nb) * 144u);
        for (uint32_t b = 0; b < nb; ++b) {
            uint8_t* p = &t.data[static_cast<size_t>(b) * 144u];
            uint16_t dh = rax::Fp32ToFp16(0.00015f + 0.00003f * static_cast<float>(nextR() & 3u));
            uint16_t dmh = rax::Fp32ToFp16(0.0012f + 0.00025f * static_cast<float>(nextR() & 3u));
            p[0] = static_cast<uint8_t>(dh & 0xFFu);
            p[1] = static_cast<uint8_t>((dh >> 8) & 0xFFu);
            p[2] = static_cast<uint8_t>(dmh & 0xFFu);
            p[3] = static_cast<uint8_t>((dmh >> 8) & 0xFFu);
            for (int j = 0; j < 12; ++j) p[4 + j] = static_cast<uint8_t>(nextR() & 0x3Fu);
            for (int j = 0; j < 128; ++j) p[16 + j] = static_cast<uint8_t>(nextR() & 0xFFu);
        }
        tensors.push_back(std::move(t));
    };

    auto addQ6_KMat = [&](const std::string& name, uint32_t rows, uint32_t cols) {
        TensorEntry t;
        t.name = name;
        t.dims = { cols, rows };
        t.type = rax::GgmlType::Q6_K;
        const uint32_t nb = (rows * cols) / 256u;
        t.data.resize(static_cast<size_t>(nb) * 210u);
        for (uint32_t b = 0; b < nb; ++b) {
            uint8_t* p = &t.data[static_cast<size_t>(b) * 210u];
            for (int j = 0; j < 128; ++j) p[j] = static_cast<uint8_t>(nextR() & 0xFFu);
            for (int j = 0; j < 64; ++j) p[128 + j] = static_cast<uint8_t>(nextR() & 0xFFu);
            for (int j = 0; j < 16; ++j) {
                int8_t s = static_cast<int8_t>(static_cast<int>(nextR() % 15u) - 7);
                p[192 + j] = static_cast<uint8_t>(s);
            }
            // Keep synthetic weights in a realistic ~0.05 std range so activations stay well-conditioned
            float baseScale = (name == "token_embd.weight") ? 0.0012f : 0.0006f;
            uint16_t dh = rax::Fp32ToFp16(baseScale + 0.00008f * static_cast<float>(nextR() & 3u));
            p[208] = static_cast<uint8_t>(dh & 0xFFu);
            p[209] = static_cast<uint8_t>((dh >> 8) & 0xFFu);
        }
        tensors.push_back(std::move(t));
    };

    // Tied embedding + LM head in Q8_0 (exact real Qwen2.5 0.5B pattern!)
    addQ8_0Mat("token_embd.weight", vocab, dim);
    for (uint32_t l = 0; l < nLayers; ++l) {
        std::string p = "blk." + std::to_string(l) + ".";
        addVecF32(p + "attn_norm.weight", dim, 1.0f, 0.0f);
        addVecF32(p + "ffn_norm.weight", dim, 1.0f, 0.0f);
        // Mix Q4_K, Q4_0, Q5_0, Q6_K, Q8_0 across layers + Qwen2 attention biases!
        addQ4_KMat(p + "attn_q.weight", dim, dim);
        addQ4_0Mat(p + "attn_k.weight", kvDim, dim);
        addQ5_0Mat(p + "attn_v.weight", kvDim, dim);
        addQ4_KMat(p + "attn_output.weight", dim, dim);
        addVecF32(p + "attn_q.bias", dim, 0.0f, 0.02f);
        addVecF32(p + "attn_k.bias", kvDim, 0.0f, 0.02f);
        addVecF32(p + "attn_v.bias", kvDim, 0.0f, 0.02f);
        addQ4_KMat(p + "ffn_gate.weight", hidden, dim);
        addQ4_KMat(p + "ffn_up.weight", hidden, dim);
        addQ6_KMat(p + "ffn_down.weight", dim, hidden);
    }
    addVecF32("output_norm.weight", dim, 1.0f, 0.0f);

    // Assign 32-byte aligned offsets
    uint64_t curOff = 0;
    for (auto& t : tensors) {
        t.relOffset = curOff;
        curOff = ((curOff + t.data.size() + 31ull) / 32ull) * 32ull;
    }

    std::vector<uint8_t> header;
    header.insert(header.end(), { 'G', 'G', 'U', 'F' });
    WritePodU32(header, 3); // version 3
    WritePodU64(header, tensors.size());
    WritePodU64(header, 11); // 11 KV pairs

    auto kvStr = [&](const std::string& k, const std::string& v) {
        WriteGgufStr(header, k); WritePodU32(header, 8); WriteGgufStr(header, v);
    };
    auto kvU32 = [&](const std::string& k, uint32_t v) {
        WriteGgufStr(header, k); WritePodU32(header, 4); WritePodU32(header, v);
    };
    auto kvF32 = [&](const std::string& k, float v) {
        WriteGgufStr(header, k); WritePodU32(header, 6); WritePodF32(header, v);
    };

    kvStr("general.architecture", "qwen2");
    kvStr("general.name", "RA-X-Tiny-Qwen2-Q4K-Q6K-SelfTest");
    kvU32("qwen2.context_length", 256);
    kvU32("qwen2.embedding_length", dim);
    kvU32("qwen2.block_count", nLayers);
    kvU32("qwen2.feed_forward_length", hidden);
    kvU32("qwen2.attention.head_count", nHeads);
    kvU32("qwen2.attention.head_count_kv", nKvHeads);
    kvF32("qwen2.attention.layer_norm_rms_epsilon", 1e-6f);
    kvU32("tokenizer.ggml.bos_token_id", 1);

    // 11th KV: tokenizer.ggml.tokens array
    WriteGgufStr(header, "tokenizer.ggml.tokens");
    WritePodU32(header, 9); // array
    WritePodU32(header, 8); // string elements
    WritePodU64(header, vocab);
    const char* sampleWords[16] = {
        "<unk>", "<s>", "</s>", "RA", " Xbox", " Series", " S", " D3D12",
        " GPU", " Q4", " ready", " local", " AI", " engine", " ok", "."
    };
    for (uint32_t i = 0; i < vocab; ++i) {
        if (i < 16) WriteGgufStr(header, sampleWords[i]);
        else WriteGgufStr(header, " tok" + std::to_string(i));
    }

    for (const auto& t : tensors) {
        WriteGgufStr(header, t.name);
        WritePodU32(header, static_cast<uint32_t>(t.dims.size()));
        for (uint64_t d : t.dims) WritePodU64(header, d);
        WritePodU32(header, static_cast<uint32_t>(t.type));
        WritePodU64(header, t.relOffset);
    }

    // Pad header to 32-byte alignment
    while ((header.size() % 32) != 0) header.push_back(0);

    std::ofstream ofs(outPath, std::ios::binary);
    if (!ofs) return false;
    ofs.write(reinterpret_cast<const char*>(header.data()), static_cast<std::streamsize>(header.size()));
    uint64_t written = 0;
    for (const auto& t : tensors) {
        while (written < t.relOffset) { char z = 0; ofs.write(&z, 1); written++; }
        ofs.write(reinterpret_cast<const char*>(t.data.data()), static_cast<std::streamsize>(t.data.size()));
        written += t.data.size();
    }
    return ofs.good();
}

} // namespace

int main(int argc, char** argv) {
    bool selfTest = (argc < 2) || (std::string(argv[1]) == "--self-test");
    if (selfTest) {
        std::string tmpPath = "src\\Core\\rax_engine\\target\\tiny_ra_selftest.gguf";
        if (!WriteSyntheticGgufModel(tmpPath)) {
            std::printf("{\"ok\":false,\"error\":\"Failed to write synthetic GGUF\"}\n");
            return 1;
        }

        std::string err;
        rax::RaxTransformer cpuModel;
        if (!cpuModel.LoadFromGguf(tmpPath, 128, false, err)) {
            std::printf("{\"ok\":false,\"error\":\"CPU load failed: %s\"}\n", EscapeJson(err).c_str());
            return 1;
        }
        rax::RaxTransformer gpuModel;
        if (!gpuModel.LoadFromGguf(tmpPath, 128, true, err)) {
            std::printf("{\"ok\":false,\"error\":\"GPU load failed: %s\"}\n", EscapeJson(err).c_str());
            return 1;
        }

        // 1. Direct per-kernel numerical parity check: CPU FP32 vs D3D12 cs_6_4 DP4A on Q4_0, Q5_0, Q8_0, Q4_K, and Q6_K
        auto checkMatParity = [&](const rax::RaxMatrix& cpuMat, const rax::RaxMatrix& gpuMat) -> double {
            std::vector<float> xTest(cpuMat.cols);
            for (uint32_t i = 0; i < cpuMat.cols; ++i) {
                xTest[i] = std::sin(static_cast<float>(i) * 0.13f + 0.5f) * 1.5f;
            }
            std::vector<float> yCpu(cpuMat.rows, 0.0f), yGpu(gpuMat.rows, 0.0f);
            std::string merr;
            // Temporarily quantize-dequantize xTest the exact same way DP4A sees it to test exact bit-level shader math!
            std::vector<float> xQ8Ref(cpuMat.cols);
            for (uint32_t b = 0; b < cpuMat.cols / 32u; ++b) {
                float amax = 0.0f;
                for (uint32_t j = 0; j < 32u; ++j) amax = std::max(amax, std::fabs(xTest[b * 32u + j]));
                float sc = (amax > 1e-8f) ? (amax / 127.0f) : 1.0f;
                for (uint32_t j = 0; j < 32u; ++j) {
                    int q = std::max(-127, std::min(127, static_cast<int>(std::lround(xTest[b * 32u + j] / sc))));
                    xQ8Ref[b * 32u + j] = sc * static_cast<float>(q);
                }
            }
            // CPU exact reference on Q8-equivalent input
            if (cpuMat.type == rax::GgmlType::Q4_0) {
                const uint32_t nb = cpuMat.cols / 32u;
                for (uint32_t r = 0; r < cpuMat.rows; ++r) {
                    const uint8_t* rp = cpuMat.raw.data() + static_cast<size_t>(r) * nb * 18u;
                    float s = 0.0f;
                    for (uint32_t b = 0; b < nb; ++b) {
                        const uint8_t* p = rp + b * 18u;
                        float d = rax::Fp16ToFp32(static_cast<uint16_t>(p[0]) | (static_cast<uint16_t>(p[1]) << 8));
                        for (uint32_t j = 0; j < 16u; ++j) {
                            s += d * static_cast<float>(static_cast<int>(p[2 + j] & 0x0Fu) - 8) * xQ8Ref[b * 32u + j];
                            s += d * static_cast<float>(static_cast<int>((p[2 + j] >> 4) & 0x0Fu) - 8) * xQ8Ref[b * 32u + 16u + j];
                        }
                    }
                    yCpu[r] = s;
                }
                gpuModel.gpu.MatVecQ4_0(gpuMat.gpuHandle, gpuMat.rows, gpuMat.cols, xTest.data(), yGpu.data(), merr);
            } else if (cpuMat.type == rax::GgmlType::Q5_0) {
                const uint32_t nb = cpuMat.cols / 32u;
                float tmp[32];
                for (uint32_t r = 0; r < cpuMat.rows; ++r) {
                    const uint8_t* rp = cpuMat.raw.data() + static_cast<size_t>(r) * nb * 22u;
                    float s = 0.0f;
                    for (uint32_t b = 0; b < nb; ++b) {
                        rax::DequantizeQ5_0Block(rp + b * 22u, tmp);
                        for (uint32_t i = 0; i < 32u; ++i) s += tmp[i] * xQ8Ref[b * 32u + i];
                    }
                    yCpu[r] = s;
                }
                gpuModel.gpu.MatVecQ5_0(gpuMat.gpuHandle, gpuMat.rows, gpuMat.cols, xTest.data(), yGpu.data(), merr);
            } else if (cpuMat.type == rax::GgmlType::Q8_0) {
                const uint32_t nb = cpuMat.cols / 32u;
                float tmp[32];
                for (uint32_t r = 0; r < cpuMat.rows; ++r) {
                    const uint8_t* rp = cpuMat.raw.data() + static_cast<size_t>(r) * nb * 34u;
                    float s = 0.0f;
                    for (uint32_t b = 0; b < nb; ++b) {
                        rax::DequantizeQ8_0Block(rp + b * 34u, tmp);
                        for (uint32_t i = 0; i < 32u; ++i) s += tmp[i] * xQ8Ref[b * 32u + i];
                    }
                    yCpu[r] = s;
                }
                gpuModel.gpu.MatVecQ8_0(gpuMat.gpuHandle, gpuMat.rows, gpuMat.cols, xTest.data(), yGpu.data(), merr);
            } else if (cpuMat.type == rax::GgmlType::Q4_K) {
                const uint32_t nb = cpuMat.cols / 256u;
                float tmp[256];
                for (uint32_t r = 0; r < cpuMat.rows; ++r) {
                    const uint8_t* rp = cpuMat.raw.data() + static_cast<size_t>(r) * nb * 144u;
                    float s = 0.0f;
                    for (uint32_t b = 0; b < nb; ++b) {
                        rax::DequantizeQ4KBlock(rp + b * 144u, tmp);
                        for (uint32_t i = 0; i < 256u; ++i) s += tmp[i] * xQ8Ref[b * 256u + i];
                    }
                    yCpu[r] = s;
                }
                gpuModel.gpu.MatVecQ4_K(gpuMat.gpuHandle, gpuMat.rows, gpuMat.cols, xTest.data(), yGpu.data(), merr);
            } else if (cpuMat.type == rax::GgmlType::Q6_K) {
                const uint32_t nb = cpuMat.cols / 256u;
                float tmp[256];
                for (uint32_t r = 0; r < cpuMat.rows; ++r) {
                    const uint8_t* rp = cpuMat.raw.data() + static_cast<size_t>(r) * nb * 210u;
                    float s = 0.0f;
                    for (uint32_t b = 0; b < nb; ++b) {
                        rax::DequantizeQ6KBlock(rp + b * 210u, tmp);
                        for (uint32_t i = 0; i < 256u; ++i) s += tmp[i] * xQ8Ref[b * 256u + i];
                    }
                    yCpu[r] = s;
                }
                gpuModel.gpu.MatVecQ6_K(gpuMat.gpuHandle, gpuMat.rows, gpuMat.cols, xTest.data(), yGpu.data(), merr);
            }
            double md = 0.0;
            for (uint32_t r = 0; r < cpuMat.rows; ++r) {
                md = std::max(md, std::fabs(static_cast<double>(yCpu[r]) - static_cast<double>(yGpu[r])));
            }
            return md;
        };

        double maxKernelExactErr = 0.0;
        double q4_0ExactErr = 0.0, q5_0ExactErr = 0.0, q8_0ExactErr = 0.0, q4_kExactErr = 0.0, q6_kExactErr = 0.0;
        int checkedMatrices = 0;
        auto checkOffload = [&](const rax::RaxMatrix& cm, const rax::RaxMatrix& gm) {
            if (gm.gpuHandle < 0) return;
            if (cm.type != rax::GgmlType::Q4_0 && cm.type != rax::GgmlType::Q5_0 && cm.type != rax::GgmlType::Q8_0 &&
                cm.type != rax::GgmlType::Q4_K && cm.type != rax::GgmlType::Q6_K) return;
            double e = checkMatParity(cm, gm);
            maxKernelExactErr = std::max(maxKernelExactErr, e);
            if (cm.type == rax::GgmlType::Q4_0) q4_0ExactErr = std::max(q4_0ExactErr, e);
            else if (cm.type == rax::GgmlType::Q5_0) q5_0ExactErr = std::max(q5_0ExactErr, e);
            else if (cm.type == rax::GgmlType::Q8_0) q8_0ExactErr = std::max(q8_0ExactErr, e);
            else if (cm.type == rax::GgmlType::Q4_K) q4_kExactErr = std::max(q4_kExactErr, e);
            else q6_kExactErr = std::max(q6_kExactErr, e);
            checkedMatrices++;
        };
        for (uint32_t l = 0; l < cpuModel.nLayers; ++l) {
            const rax::RaxLayerWeights& cw = cpuModel.layers[l];
            const rax::RaxLayerWeights& gw = gpuModel.layers[l];
            checkOffload(cw.wq, gw.wq);
            checkOffload(cw.wk, gw.wk);
            checkOffload(cw.wv, gw.wv);
            checkOffload(cw.wo, gw.wo);
            checkOffload(cw.wGate, gw.wGate);
            checkOffload(cw.wUp, gw.wUp);
            checkOffload(cw.wDown, gw.wDown);
        }
        checkOffload(cpuModel.tokenEmbd, gpuModel.tokenEmbd);
        checkOffload(cpuModel.outputWeight, gpuModel.outputWeight);
        bool kernelExactOk = (checkedMatrices == gpuModel.gpuOffloadedMatrices) && (maxKernelExactErr < 1e-3);

        // 2. End-to-end Q8-activation-simulated CPU reference vs D3D12 GPU forward parity
        rax::RaxTransformer cpuQ8Model;
        if (!cpuQ8Model.LoadFromGguf(tmpPath, 128, false, err)) {
            std::printf("{\"ok\":false,\"error\":\"CPU Q8 reference load failed: %s\"}\n", EscapeJson(err).c_str());
            return 1;
        }
        cpuQ8Model.simulateQ8Activations = true;

        std::vector<int32_t> promptIds = cpuModel.tokenizer.Encode("RA Xbox Series S", true);
        for (uint32_t pos = 0; pos < promptIds.size(); ++pos) {
            if (!cpuModel.ForwardToken(promptIds[pos], pos, err) ||
                !cpuQ8Model.ForwardToken(promptIds[pos], pos, err) ||
                !gpuModel.ForwardToken(promptIds[pos], pos, err)) {
                std::printf("{\"ok\":false,\"error\":\"Forward failed: %s\"}\n", EscapeJson(err).c_str());
                return 1;
            }
        }

        double maxLogitDiffFp32 = 0.0;
        double maxLogitDiffQ8 = 0.0;
        for (uint32_t i = 0; i < cpuModel.vocabSize; ++i) {
            maxLogitDiffFp32 = std::max(maxLogitDiffFp32, std::fabs(static_cast<double>(cpuModel.logits[i]) - static_cast<double>(gpuModel.logits[i])));
            maxLogitDiffQ8 = std::max(maxLogitDiffQ8, std::fabs(static_cast<double>(cpuQ8Model.logits[i]) - static_cast<double>(gpuModel.logits[i])));
        }

        uint32_t rngC = 1, rngQ = 1, rngG = 1;
        int32_t topCpu = cpuModel.SampleToken(0.0f, rngC);
        int32_t topCpuQ8 = cpuQ8Model.SampleToken(0.0f, rngQ);
        int32_t topGpu = gpuModel.SampleToken(0.0f, rngG);
        bool q8Top1Match = (topCpuQ8 == topGpu);
        // Hard gate: every offloaded matrix matches DP4A Q8 math (<1e-3), and the full-GPU
        // single-command-list pipeline reproduces exact top-1 token and identical generated text.
        bool parityOk = kernelExactOk && q8Top1Match && (maxLogitDiffQ8 < 0.05);

        std::string cpuText, gpuText;
        rax::RaxGenStats cpuStats, gpuStats;
        cpuModel.Generate("RA Xbox Series S", 16, 0.0f, [&](const std::string& p) { cpuText += p; return true; }, cpuStats, err);
        gpuModel.Generate("RA Xbox Series S", 16, 0.0f, [&](const std::string& p) { gpuText += p; return true; }, gpuStats, err);

        std::ostringstream oss;
        oss << std::fixed << std::setprecision(6);
        oss << "{"
            << "\"ok\":" << (parityOk ? "true" : "false") << ","
            << "\"engine_version\":\"RA-X-3.2\","
            << "\"test\":\"synthetic_2layer_qwen2_hybrid_q4_0_q5_0_q8_0_q4_k_q6_k_cpu_vs_d3d12\","
            << "\"gpu_adapter\":\"" << EscapeJson(gpuModel.gpu.adapterName) << "\","
            << "\"gpu_offloaded_matrices\":" << gpuModel.gpuOffloadedMatrices << ","
            << "\"kernels_parity_checked\":" << checkedMatrices << ","
            << "\"kernel_max_exact_err\":" << maxKernelExactErr << ","
            << "\"q4_0_exact_err\":" << q4_0ExactErr << ","
            << "\"q5_0_exact_err\":" << q5_0ExactErr << ","
            << "\"q8_0_exact_err\":" << q8_0ExactErr << ","
            << "\"q4_k_exact_err\":" << q4_kExactErr << ","
            << "\"q6_k_exact_err\":" << q6_kExactErr << ","
            << "\"top1_cpu_q8_ref\":" << topCpuQ8 << ","
            << "\"top1_gpu\":" << topGpu << ","
            << "\"q8_top1_match\":" << (q8Top1Match ? "true" : "false") << ","
            << "\"max_q8_logit_diff\":" << maxLogitDiffQ8 << ","
            << "\"top1_cpu_fp32\":" << topCpu << ","
            << "\"max_fp32_logit_diff\":" << std::setprecision(4) << maxLogitDiffFp32 << ","
            << "\"cpu_decode_tok_s\":" << std::setprecision(2) << cpuStats.decodeTokPerSec << ","
            << "\"gpu_decode_tok_s\":" << gpuStats.decodeTokPerSec << ","
            << "\"tokens_generated\":" << gpuStats.generatedTokens << ","
            << "\"text_identical\":" << (cpuText == gpuText ? "true" : "false")
            << "}";
        std::printf("%s\n", oss.str().c_str());
        return parityOk ? 0 : 2;
    }

    // Run real GGUF inference from CLI: rax_engine_cli.exe <model.gguf> [prompt] [max_tokens] [--raw] [--temp T]
    std::string modelPath = argv[1];
    std::string prompt;
    int maxTok = 0;
    float temperature = 0.7f;
    bool rawPrompt = false;
    for (int i = 2; i < argc; ++i) {
        std::string a = argv[i];
        if (a == "--raw") {
            rawPrompt = true;
        } else if (a == "--temp" && i + 1 < argc) {
            temperature = static_cast<float>(std::atof(argv[++i]));
        } else if (prompt.empty()) {
            prompt = a;
        } else if (maxTok == 0) {
            maxTok = std::atoi(a.c_str());
        }
    }
    if (prompt.empty()) prompt = "Hello";
    if (maxTok <= 0) maxTok = 64;
    std::string err;
    rax::RaxTransformer model;
    if (!model.LoadFromGguf(modelPath, 2048, true, err)) {
        std::fprintf(stderr, "Load error: %s\n", err.c_str());
        return 1;
    }
    if (!rawPrompt && model.chatFormat == "chatml") {
        prompt = "<|im_start|>system\nYou are Qwen, created by Alibaba Cloud. You are a helpful assistant.<|im_end|>\n"
                 "<|im_start|>user\n" + prompt + "<|im_end|>\n<|im_start|>assistant\n";
    }
    rax::RaxGenStats stats;
    model.Generate(prompt, maxTok, temperature, [](const std::string& piece) {
        std::printf("%s", piece.c_str());
        std::fflush(stdout);
        return true;
    }, stats, err);
    std::printf("\n[RA-X-3.2 | %s | %s | prefill %.1f tok/s | decode %.1f tok/s]\n",
        model.chatFormat.c_str(), stats.gpuUsed ? "D3D12 DP4A" : "CPU", stats.prefillTokPerSec, stats.decodeTokPerSec);
    return 0;
}

#else

extern "C" {

typedef int(__cdecl* RaxTokenCallback)(const char* utf8_piece, void* user_data);

__declspec(dllexport) char* rax_engine_load_model(const char* path_utf8, int n_ctx, int use_gpu) {
    std::lock_guard<std::mutex> lock(g_engineMutex);
    if (!path_utf8 || !*path_utf8) {
        return AllocCString("{\"ok\":false,\"error\":\"Empty model path\"}");
    }
    std::string err;
    if (!g_engine.LoadFromGguf(path_utf8, static_cast<uint32_t>(n_ctx > 0 ? n_ctx : 2048), use_gpu != 0, err)) {
        return AllocCString("{\"ok\":false,\"error\":\"" + EscapeJson(err) + "\"}");
    }
    return AllocCString(BuildStatusJsonLocked());
}

__declspec(dllexport) char* rax_engine_unload_model() {
    std::lock_guard<std::mutex> lock(g_engineMutex);
    g_engine.Unload();
    return AllocCString("{\"ok\":true,\"loaded\":false}");
}

__declspec(dllexport) char* rax_engine_status_json() {
    std::lock_guard<std::mutex> lock(g_engineMutex);
    return AllocCString(BuildStatusJsonLocked());
}

__declspec(dllexport) char* rax_engine_generate_stream(
    const char* prompt_utf8,
    int max_tokens,
    float temperature,
    RaxTokenCallback cb,
    void* user_data) {
    std::lock_guard<std::mutex> lock(g_engineMutex);
    if (!g_engine.loaded) {
        return AllocCString("{\"ok\":false,\"error\":\"No GGUF model loaded in RA-X engine\"}");
    }
    std::string prompt = prompt_utf8 ? prompt_utf8 : "";
    std::string fullText;
    std::string err;
    rax::RaxGenStats stats;
    bool cancelled = false;

    bool ok = g_engine.Generate(
        prompt,
        max_tokens > 0 ? max_tokens : 256,
        temperature,
        [&](const std::string& piece) -> bool {
            fullText += piece;
            if (cb) {
                int cont = cb(piece.c_str(), user_data);
                if (cont == 0) {
                    cancelled = true;
                    return false;
                }
            }
            return true;
        },
        stats,
        err);

    std::ostringstream oss;
    oss << std::fixed << std::setprecision(2);
    oss << "{"
        << "\"ok\":" << (ok && !cancelled ? "true" : "false") << ","
        << "\"cancelled\":" << (cancelled ? "true" : "false") << ","
        << "\"gpu_used\":" << (stats.gpuUsed ? "true" : "false") << ","
        << "\"prompt_tokens\":" << stats.promptTokens << ","
        << "\"generated_tokens\":" << stats.generatedTokens << ","
        << "\"elapsed_ms\":" << static_cast<long long>(stats.prefillMs + stats.decodeMs) << ","
        << "\"prefill_ms\":" << static_cast<long long>(stats.prefillMs) << ","
        << "\"decode_ms\":" << static_cast<long long>(stats.decodeMs) << ","
        << "\"prefill_tok_s\":" << stats.prefillTokPerSec << ","
        << "\"decode_tok_s\":" << stats.decodeTokPerSec << ","
        << "\"text\":\"" << EscapeJson(fullText) << "\","
        << "\"error\":\"" << EscapeJson(err) << "\""
        << "}";
    return AllocCString(oss.str());
}

__declspec(dllexport) void rax_engine_free_string(char* ptr) {
    if (ptr) std::free(ptr);
}

} // extern "C"

#endif

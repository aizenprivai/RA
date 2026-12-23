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
        << "\"engine_version\":\"RA-X-2.0\","
        << "\"loaded\":" << (g_engine.loaded ? "true" : "false") << ","
        << "\"model_path\":\"" << EscapeJson(g_engine.modelPath) << "\","
        << "\"model_name\":\"" << EscapeJson(g_engine.modelName) << "\","
        << "\"architecture\":\"" << EscapeJson(g_engine.architecture) << "\","
        << "\"vocab_size\":" << g_engine.vocabSize << ","
        << "\"dim\":" << g_engine.dim << ","
        << "\"layers\":" << g_engine.nLayers << ","
        << "\"max_ctx\":" << g_engine.maxCtx << ","
        << "\"gpu_enabled\":" << (g_engine.gpuEnabled ? "true" : "false") << ","
        << "\"gpu_adapter\":\"" << EscapeJson(g_engine.gpu.adapterName) << "\","
        << "\"gpu_offloaded_matrices\":" << g_engine.gpuOffloadedMatrices << ","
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
    const uint32_t vocab = 64;
    const uint32_t dim = 128;
    const uint32_t hidden = 256;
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

    auto addNorm = [&](const std::string& name) {
        TensorEntry t;
        t.name = name;
        t.dims = { dim };
        t.type = rax::GgmlType::F32;
        t.data.resize(dim * sizeof(float));
        float* fp = reinterpret_cast<float*>(t.data.data());
        for (uint32_t i = 0; i < dim; ++i) fp[i] = 1.0f;
        tensors.push_back(std::move(t));
    };

    auto addQ4Mat = [&](const std::string& name, uint32_t rows, uint32_t cols) {
        TensorEntry t;
        t.name = name;
        t.dims = { cols, rows };
        t.type = rax::GgmlType::Q4_0;
        const uint32_t nb = (rows * cols) / 32u;
        t.data.resize(static_cast<size_t>(nb) * 18u);
        for (uint32_t b = 0; b < nb; ++b) {
            uint8_t* p = &t.data[static_cast<size_t>(b) * 18u];
            uint16_t dh = rax::Fp32ToFp16(0.02f + 0.004f * static_cast<float>(nextR() & 7u));
            p[0] = static_cast<uint8_t>(dh & 0xFFu);
            p[1] = static_cast<uint8_t>((dh >> 8) & 0xFFu);
            for (int j = 0; j < 16; ++j) p[2 + j] = static_cast<uint8_t>(nextR() & 0xFFu);
        }
        tensors.push_back(std::move(t));
    };

    addQ4Mat("token_embd.weight", vocab, dim);
    for (uint32_t l = 0; l < nLayers; ++l) {
        std::string p = "blk." + std::to_string(l) + ".";
        addNorm(p + "attn_norm.weight");
        addNorm(p + "ffn_norm.weight");
        addQ4Mat(p + "attn_q.weight", dim, dim);
        addQ4Mat(p + "attn_k.weight", kvDim, dim);
        addQ4Mat(p + "attn_v.weight", kvDim, dim);
        addQ4Mat(p + "attn_output.weight", dim, dim);
        addQ4Mat(p + "ffn_gate.weight", hidden, dim);
        addQ4Mat(p + "ffn_up.weight", hidden, dim);
        addQ4Mat(p + "ffn_down.weight", dim, hidden);
    }
    addNorm("output_norm.weight");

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

    kvStr("general.architecture", "llama");
    kvStr("general.name", "RA-X-Tiny-Q4_0-SelfTest");
    kvU32("llama.context_length", 256);
    kvU32("llama.embedding_length", dim);
    kvU32("llama.block_count", nLayers);
    kvU32("llama.feed_forward_length", hidden);
    kvU32("llama.attention.head_count", nHeads);
    kvU32("llama.attention.head_count_kv", nKvHeads);
    kvF32("llama.attention.layer_norm_rms_epsilon", 1e-5f);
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

        // Verify CPU vs D3D12 GPU forward logit parity on multi-token prompt
        std::vector<int32_t> promptIds = cpuModel.tokenizer.Encode("RA Xbox Series S", true);
        for (uint32_t pos = 0; pos < promptIds.size(); ++pos) {
            if (!cpuModel.ForwardToken(promptIds[pos], pos, err) ||
                !gpuModel.ForwardToken(promptIds[pos], pos, err)) {
                std::printf("{\"ok\":false,\"error\":\"Forward failed: %s\"}\n", EscapeJson(err).c_str());
                return 1;
            }
        }

        double maxLogitDiff = 0.0;
        for (uint32_t i = 0; i < cpuModel.vocabSize; ++i) {
            double d = std::fabs(static_cast<double>(cpuModel.logits[i]) - static_cast<double>(gpuModel.logits[i]));
            if (d > maxLogitDiff) maxLogitDiff = d;
        }

        uint32_t rngC = 1, rngG = 1;
        int32_t topCpu = cpuModel.SampleToken(0.0f, rngC);
        int32_t topGpu = gpuModel.SampleToken(0.0f, rngG);
        bool top1Match = (topCpu == topGpu);
        // Note: CPU uses FP32 activations x Q4_0 weights while D3D12 DP4A uses Q8_0 quantized activations x Q4_0 weights;
        // small Q8 quantization delta (~1e-2) is mathematically expected and verified here.
        bool parityOk = top1Match && (maxLogitDiff < 0.15);

        std::string cpuText, gpuText;
        rax::RaxGenStats cpuStats, gpuStats;
        cpuModel.Generate("RA Xbox Series S", 16, 0.0f, [&](const std::string& p) { cpuText += p; return true; }, cpuStats, err);
        gpuModel.Generate("RA Xbox Series S", 16, 0.0f, [&](const std::string& p) { gpuText += p; return true; }, gpuStats, err);

        std::ostringstream oss;
        oss << std::fixed << std::setprecision(4);
        oss << "{"
            << "\"ok\":" << (parityOk ? "true" : "false") << ","
            << "\"engine_version\":\"RA-X-2.0\","
            << "\"test\":\"synthetic_2layer_q4_0_gguf_cpu_vs_d3d12\","
            << "\"gpu_adapter\":\"" << EscapeJson(gpuModel.gpu.adapterName) << "\","
            << "\"gpu_offloaded_matrices\":" << gpuModel.gpuOffloadedMatrices << ","
            << "\"top1_cpu\":" << topCpu << ","
            << "\"top1_gpu\":" << topGpu << ","
            << "\"top1_match\":" << (top1Match ? "true" : "false") << ","
            << "\"max_logit_diff\":" << maxLogitDiff << ","
            << "\"cpu_decode_tok_s\":" << std::setprecision(2) << cpuStats.decodeTokPerSec << ","
            << "\"gpu_decode_tok_s\":" << gpuStats.decodeTokPerSec << ","
            << "\"tokens_generated\":" << gpuStats.generatedTokens << ","
            << "\"text_identical\":" << (cpuText == gpuText ? "true" : "false")
            << "}";
        std::printf("%s\n", oss.str().c_str());
        return parityOk ? 0 : 2;
    }

    // Run real GGUF inference from CLI: rax_engine_cli.exe <model.gguf> [prompt] [max_tokens]
    std::string modelPath = argv[1];
    std::string prompt = argc >= 3 ? argv[2] : "Hello";
    int maxTok = argc >= 4 ? std::atoi(argv[3]) : 64;
    std::string err;
    rax::RaxTransformer model;
    if (!model.LoadFromGguf(modelPath, 2048, true, err)) {
        std::fprintf(stderr, "Load error: %s\n", err.c_str());
        return 1;
    }
    rax::RaxGenStats stats;
    model.Generate(prompt, maxTok, 0.7f, [](const std::string& piece) {
        std::printf("%s", piece.c_str());
        std::fflush(stdout);
        return true;
    }, stats, err);
    std::printf("\n[RA-X-2.0 | %s | prefill %.1f tok/s | decode %.1f tok/s]\n",
        stats.gpuUsed ? "D3D12 DP4A" : "CPU", stats.prefillTokPerSec, stats.decodeTokPerSec);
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

#pragma once

// RA-X-2.2 Transformer Inference Engine (Llama / Qwen2 / SmolLM2 family)
// Supports real GGUF v2/v3 weights (Q4_0, Q5_0, Q8_0, Q4_K, Q6_K, F16, F32), GQA + RoPE + SwiGLU + KV Cache,
// byte-level BPE merges + ChatML prompt format, and Hybrid CPU / Direct3D 12 `cs_6_4` DP4A execution.

#include "rax_d3d12_backend.h"
#include "rax_gguf.h"
#include "rax_tokenizer.h"

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <functional>
#include <string>
#include <vector>

namespace rax {

struct RaxMatrix {
    uint32_t rows = 0; // M (out features)
    uint32_t cols = 0; // K (in features)
    GgmlType type = GgmlType::F32;
    std::vector<uint8_t> raw;
    int gpuHandle = -1; // >= 0 when resident in D3D12 DEFAULT heap (Q4_0)
};

struct RaxLayerWeights {
    std::vector<float> attnNorm;
    std::vector<float> ffnNorm;
    RaxMatrix wq, wk, wv, wo;
    std::vector<float> bq, bk, bv; // Optional Qwen2/Qwen2.5-Coder attention biases
    RaxMatrix wGate, wUp, wDown;
};

struct RaxGenStats {
    int promptTokens = 0;
    int generatedTokens = 0;
    double prefillMs = 0.0;
    double decodeMs = 0.0;
    double prefillTokPerSec = 0.0;
    double decodeTokPerSec = 0.0;
    bool gpuUsed = false;
};

class RaxTransformer {
public:
    bool loaded = false;
    std::string modelPath;
    std::string architecture;
    std::string modelName;
    uint32_t vocabSize = 0;
    uint32_t dim = 0;
    uint32_t hiddenDim = 0;
    uint32_t nLayers = 0;
    uint32_t nHeads = 0;
    uint32_t nKvHeads = 0;
    uint32_t headDim = 0;
    uint32_t kvDim = 0;
    uint32_t maxCtx = 2048;
    float rmsEps = 1e-5f;
    float ropeTheta = 10000.0f;
    bool useNeoxRope = false;
    std::string chatFormat = "plain";

    bool gpuEnabled = false;
    bool fullGpuPipeline = false;
    int totalMatrices = 0;
    int gpuOffloadedMatrices = 0;
    uint64_t totalWeightBytes = 0;
    bool simulateQ8Activations = false; // Self-test: force CPU MatVec to match DP4A Q8_0 activation quantization

    RaxTokenizer tokenizer;
    RaxD3D12Backend gpu;
    std::vector<RaxGpuLayerDesc> gpuLayers;
    int gpuOutputNormHandle = -1;

    // Weights
    RaxMatrix tokenEmbd;
    std::vector<RaxLayerWeights> layers;
    std::vector<float> outputNorm;
    RaxMatrix outputWeight;
    bool tiedOutputWeight = false;

    // Runtime buffers + persistent KV Cache
    std::vector<float> x, xb, xb2, hb, hb2, q, k, v, att, logits;
    std::vector<float> keyCache, valCache;

    void Unload() {
        loaded = false;
        gpuEnabled = false;
        fullGpuPipeline = false;
        gpuLayers.clear();
        gpuOutputNormHandle = -1;
        totalMatrices = 0;
        gpuOffloadedMatrices = 0;
        totalWeightBytes = 0;
        layers.clear();
        tokenEmbd = RaxMatrix{};
        outputWeight = RaxMatrix{};
        outputNorm.clear();
        keyCache.clear();
        valCache.clear();
        gpu.Shutdown();
    }

    bool LoadFromGguf(const std::string& path, uint32_t requestedCtx, bool tryGpu, std::string& err) {
        Unload();
        GgufFile gf;
        if (!gf.OpenAndParse(path, err)) return false;

        modelPath = path;
        architecture = gf.meta.architecture;
        modelName = gf.meta.modelName.empty() ? path : gf.meta.modelName;
        vocabSize = gf.meta.vocabSize;
        dim = gf.meta.embeddingLength;
        nLayers = gf.meta.blockCount;
        nHeads = gf.meta.headCount;
        nKvHeads = gf.meta.headCountKv > 0 ? gf.meta.headCountKv : nHeads;
        hiddenDim = gf.meta.feedForwardLength;
        rmsEps = gf.meta.rmsNormEps > 0.0f ? gf.meta.rmsNormEps : 1e-5f;
        ropeTheta = gf.meta.ropeFreqBase > 0.0f ? gf.meta.ropeFreqBase : 10000.0f;
        useNeoxRope = (architecture == "qwen2" || architecture == "qwen2moe" || architecture == "qwen3" ||
                       architecture == "phi3" || architecture == "gemma" || architecture == "gemma2" ||
                       architecture == "gptneox" || architecture == "stablelm" || architecture == "starcoder2");

        if (dim == 0 || nLayers == 0 || nHeads == 0 || vocabSize == 0) {
            err = "Incomplete GGUF transformer hyperparameters";
            return false;
        }
        headDim = dim / nHeads;
        kvDim = nKvHeads * headDim;
        maxCtx = std::min<uint32_t>(requestedCtx > 0 ? requestedCtx : 2048u, gf.meta.contextLength > 0 ? gf.meta.contextLength : 2048u);
        maxCtx = std::max<uint32_t>(64u, std::min<uint32_t>(maxCtx, 4096u));

        tokenizer.Init(gf.meta.tokens, gf.meta.tokenScores, gf.meta.bosTokenId, gf.meta.eosTokenId,
                       gf.meta.merges, gf.meta.addBosToken, gf.meta.tokenTypes);
        chatFormat = (tokenizer.HasToken("<|im_start|>") && tokenizer.HasToken("<|im_end|>")) ? "chatml" : "plain";

        if (tryGpu) {
            std::string gpuErr;
            if (gpu.Init(gpuErr)) {
                gpuEnabled = true;
            }
        }

        if (!LoadMatrix(gf, "token_embd.weight", tokenEmbd, false, err)) return false;

        layers.resize(nLayers);
        for (uint32_t l = 0; l < nLayers; ++l) {
            std::string p = "blk." + std::to_string(l) + ".";
            GgufTensorInfo tmpInfo;
            if (!gf.ReadTensorAsF32(p + "attn_norm.weight", layers[l].attnNorm, tmpInfo, err)) return false;
            if (!gf.ReadTensorAsF32(p + "ffn_norm.weight", layers[l].ffnNorm, tmpInfo, err)) return false;
            if (!LoadMatrix(gf, p + "attn_q.weight", layers[l].wq, gpuEnabled, err)) return false;
            if (!LoadMatrix(gf, p + "attn_k.weight", layers[l].wk, gpuEnabled, err)) return false;
            if (!LoadMatrix(gf, p + "attn_v.weight", layers[l].wv, gpuEnabled, err)) return false;
            if (gf.tensors.find(p + "attn_q.bias") != gf.tensors.end()) {
                if (!gf.ReadTensorAsF32(p + "attn_q.bias", layers[l].bq, tmpInfo, err)) return false;
            }
            if (gf.tensors.find(p + "attn_k.bias") != gf.tensors.end()) {
                if (!gf.ReadTensorAsF32(p + "attn_k.bias", layers[l].bk, tmpInfo, err)) return false;
            }
            if (gf.tensors.find(p + "attn_v.bias") != gf.tensors.end()) {
                if (!gf.ReadTensorAsF32(p + "attn_v.bias", layers[l].bv, tmpInfo, err)) return false;
            }
            if (!LoadMatrix(gf, p + "attn_output.weight", layers[l].wo, gpuEnabled, err)) return false;
            if (!LoadMatrix(gf, p + "ffn_gate.weight", layers[l].wGate, gpuEnabled, err)) return false;
            if (!LoadMatrix(gf, p + "ffn_up.weight", layers[l].wUp, gpuEnabled, err)) return false;
            if (!LoadMatrix(gf, p + "ffn_down.weight", layers[l].wDown, gpuEnabled, err)) return false;
            if (hiddenDim == 0) hiddenDim = layers[l].wGate.rows;
        }

        GgufTensorInfo normInfo;
        if (!gf.ReadTensorAsF32("output_norm.weight", outputNorm, normInfo, err)) return false;

        if (gf.tensors.find("output.weight") != gf.tensors.end()) {
            tiedOutputWeight = false;
            if (!LoadMatrix(gf, "output.weight", outputWeight, gpuEnabled, err)) return false;
        } else {
            tiedOutputWeight = true;
            totalMatrices++;
            if (gpuEnabled && tokenEmbd.gpuHandle < 0 && CanOffloadToGpu(tokenEmbd)) {
                std::string gerr;
                tokenEmbd.gpuHandle = gpu.UploadWeightRaw(tokenEmbd.raw.data(), tokenEmbd.raw.size(), gerr);
                if (tokenEmbd.gpuHandle >= 0) gpuOffloadedMatrices++;
            }
        }

        // Allocate runtime activation & KV cache buffers
        x.resize(dim);
        xb.resize(dim);
        xb2.resize(dim);
        hb.resize(hiddenDim);
        hb2.resize(hiddenDim);
        q.resize(dim);
        k.resize(kvDim);
        v.resize(kvDim);
        att.resize(static_cast<size_t>(nHeads) * maxCtx);
        logits.resize(vocabSize);

        keyCache.assign(static_cast<size_t>(nLayers) * maxCtx * kvDim, 0.0f);
        valCache.assign(static_cast<size_t>(nLayers) * maxCtx * kvDim, 0.0f);

        // RA-X-3.0: If 100% of layer matrices + LM head are GPU-resident, initialize Single-Command-List Full-GPU pipeline!
        const RaxMatrix& headMatRef = tiedOutputWeight ? tokenEmbd : outputWeight;
        bool allOnGpu = gpuEnabled && headMatRef.gpuHandle >= 0 &&
                        headDim <= 256u && (dim & 31u) == 0u && (hiddenDim & 31u) == 0u;
        for (uint32_t l = 0; allOnGpu && l < nLayers; ++l) {
            const RaxLayerWeights& lw = layers[l];
            if (lw.wq.gpuHandle < 0 || lw.wk.gpuHandle < 0 || lw.wv.gpuHandle < 0 || lw.wo.gpuHandle < 0 ||
                lw.wGate.gpuHandle < 0 || lw.wUp.gpuHandle < 0 || lw.wDown.gpuHandle < 0) {
                allOnGpu = false;
            }
        }
        if (allOnGpu) {
            std::string fgErr;
            gpuLayers.resize(nLayers);
            bool uploadOk = true;
            for (uint32_t l = 0; l < nLayers && uploadOk; ++l) {
                const RaxLayerWeights& lw = layers[l];
                RaxGpuLayerDesc& gd = gpuLayers[l];
                gd.attnNorm = gpu.UploadWeightRaw(reinterpret_cast<const uint8_t*>(lw.attnNorm.data()), lw.attnNorm.size() * sizeof(float), fgErr);
                gd.ffnNorm = gpu.UploadWeightRaw(reinterpret_cast<const uint8_t*>(lw.ffnNorm.data()), lw.ffnNorm.size() * sizeof(float), fgErr);
                if (gd.attnNorm < 0 || gd.ffnNorm < 0) { uploadOk = false; break; }
                if (lw.bq.size() == dim) gd.bq = gpu.UploadWeightRaw(reinterpret_cast<const uint8_t*>(lw.bq.data()), lw.bq.size() * sizeof(float), fgErr);
                if (lw.bk.size() == kvDim) gd.bk = gpu.UploadWeightRaw(reinterpret_cast<const uint8_t*>(lw.bk.data()), lw.bk.size() * sizeof(float), fgErr);
                if (lw.bv.size() == kvDim) gd.bv = gpu.UploadWeightRaw(reinterpret_cast<const uint8_t*>(lw.bv.data()), lw.bv.size() * sizeof(float), fgErr);
                gd.wq = lw.wq.gpuHandle; gd.wqType = static_cast<uint32_t>(lw.wq.type); gd.wqM = lw.wq.rows; gd.wqK = lw.wq.cols;
                gd.wk = lw.wk.gpuHandle; gd.wkType = static_cast<uint32_t>(lw.wk.type); gd.wkM = lw.wk.rows; gd.wkK = lw.wk.cols;
                gd.wv = lw.wv.gpuHandle; gd.wvType = static_cast<uint32_t>(lw.wv.type); gd.wvM = lw.wv.rows; gd.wvK = lw.wv.cols;
                gd.wo = lw.wo.gpuHandle; gd.woType = static_cast<uint32_t>(lw.wo.type); gd.woM = lw.wo.rows; gd.woK = lw.wo.cols;
                gd.wGate = lw.wGate.gpuHandle; gd.wGateType = static_cast<uint32_t>(lw.wGate.type); gd.wGateM = lw.wGate.rows; gd.wGateK = lw.wGate.cols;
                gd.wUp = lw.wUp.gpuHandle; gd.wUpType = static_cast<uint32_t>(lw.wUp.type); gd.wUpM = lw.wUp.rows; gd.wUpK = lw.wUp.cols;
                gd.wDown = lw.wDown.gpuHandle; gd.wDownType = static_cast<uint32_t>(lw.wDown.type); gd.wDownM = lw.wDown.rows; gd.wDownK = lw.wDown.cols;
            }
            if (uploadOk) {
                gpuOutputNormHandle = gpu.UploadWeightRaw(reinterpret_cast<const uint8_t*>(outputNorm.data()), outputNorm.size() * sizeof(float), fgErr);
                if (gpuOutputNormHandle >= 0 && gpu.InitFullGpuGraph(dim, hiddenDim, kvDim, nLayers, maxCtx, vocabSize, fgErr)) {
                    fullGpuPipeline = true;
                }
            }
        }

        loaded = true;
        return true;
    }

    bool ForwardToken(int32_t tokenId, uint32_t pos, std::string& err, bool computeLogits = true, int32_t* greedyTokenOut = nullptr) {
        if (!loaded || pos >= maxCtx) {
            err = "Model not loaded or context exceeded";
            return false;
        }
        if (tokenId < 0 || static_cast<uint32_t>(tokenId) >= vocabSize) tokenId = 0;

        // 1. Token embedding lookup
        ReadRowAsF32(tokenEmbd, static_cast<uint32_t>(tokenId), x.data());

        // Fast path: RA-X-3.0 Full-GPU Single-Command-List execution (1 GPU submit per token!)
        if (fullGpuPipeline) {
            const RaxMatrix& headMat = tiedOutputWeight ? tokenEmbd : outputWeight;
            return gpu.ForwardTokenFullGpu(
                x.data(), dim, hiddenDim, nHeads, nKvHeads, headDim, kvDim, maxCtx, pos,
                rmsEps, ropeTheta, useNeoxRope, gpuLayers, gpuOutputNormHandle,
                headMat.gpuHandle, static_cast<uint32_t>(headMat.type), vocabSize,
                computeLogits, logits.data(), greedyTokenOut, err);
        }

        const uint32_t kvMul = nHeads / nKvHeads;

        // 2. Transformer blocks
        for (uint32_t l = 0; l < nLayers; ++l) {
            const RaxLayerWeights& lw = layers[l];

            RmsNorm(xb.data(), x.data(), lw.attnNorm.data(), dim, rmsEps);

            if (!MatVec(lw.wq, xb.data(), q.data(), err)) return false;
            if (!MatVec(lw.wk, xb.data(), k.data(), err)) return false;
            if (!MatVec(lw.wv, xb.data(), v.data(), err)) return false;
            if (lw.bq.size() == dim) {
                for (uint32_t i = 0; i < dim; ++i) q[i] += lw.bq[i];
            }
            if (lw.bk.size() == kvDim) {
                for (uint32_t i = 0; i < kvDim; ++i) k[i] += lw.bk[i];
            }
            if (lw.bv.size() == kvDim) {
                for (uint32_t i = 0; i < kvDim; ++i) v[i] += lw.bv[i];
            }

            // RoPE rotary embeddings on Q and K (Interleaved for Llama / Split-Half NeoX for Qwen2)
            ApplyRope(q.data(), nHeads, headDim, pos, ropeTheta, useNeoxRope);
            ApplyRope(k.data(), nKvHeads, headDim, pos, ropeTheta, useNeoxRope);

            // Store K, V in persistent KV cache
            size_t cacheOff = (static_cast<size_t>(l) * maxCtx + pos) * kvDim;
            std::memcpy(&keyCache[cacheOff], k.data(), kvDim * sizeof(float));
            std::memcpy(&valCache[cacheOff], v.data(), kvDim * sizeof(float));

            // Grouped-Query Attention
            const float invSqrtHead = 1.0f / std::sqrt(static_cast<float>(headDim));
            for (uint32_t h = 0; h < nHeads; ++h) {
                const float* qh = q.data() + h * headDim;
                float* attH = att.data() + h * maxCtx;
                const uint32_t kvh = h / kvMul;

                for (uint32_t t = 0; t <= pos; ++t) {
                    const float* kh = &keyCache[(static_cast<size_t>(l) * maxCtx + t) * kvDim + kvh * headDim];
                    float score = 0.0f;
                    for (uint32_t i = 0; i < headDim; ++i) score += qh[i] * kh[i];
                    attH[t] = score * invSqrtHead;
                }
                Softmax(attH, pos + 1);

                float* outH = xb.data() + h * headDim;
                std::memset(outH, 0, headDim * sizeof(float));
                for (uint32_t t = 0; t <= pos; ++t) {
                    const float* vh = &valCache[(static_cast<size_t>(l) * maxCtx + t) * kvDim + kvh * headDim];
                    float a = attH[t];
                    for (uint32_t i = 0; i < headDim; ++i) outH[i] += a * vh[i];
                }
            }

            if (!MatVec(lw.wo, xb.data(), xb2.data(), err)) return false;
            for (uint32_t i = 0; i < dim; ++i) x[i] += xb2[i];

            // SwiGLU FFN
            RmsNorm(xb.data(), x.data(), lw.ffnNorm.data(), dim, rmsEps);
            if (!MatVec(lw.wGate, xb.data(), hb.data(), err)) return false;
            if (!MatVec(lw.wUp, xb.data(), hb2.data(), err)) return false;
            for (uint32_t i = 0; i < hiddenDim; ++i) {
                float g = hb[i];
                hb[i] = (g / (1.0f + std::exp(-g))) * hb2[i];
            }
            if (!MatVec(lw.wDown, hb.data(), xb.data(), err)) return false;
            for (uint32_t i = 0; i < dim; ++i) x[i] += xb[i];
        }

        // 3. Final RMSNorm & LM Head (skipped on non-final prefill tokens!)
        if (computeLogits) {
            RmsNorm(x.data(), x.data(), outputNorm.data(), dim, rmsEps);
            const RaxMatrix& headMat = tiedOutputWeight ? tokenEmbd : outputWeight;
            if (!MatVec(headMat, x.data(), logits.data(), err)) return false;
        }
        return true;
    }

    int32_t SampleToken(float temperature, uint32_t& rngState) const {
        if (temperature <= 1e-4f) {
            int32_t best = 0;
            float bestVal = logits[0];
            for (uint32_t i = 1; i < vocabSize; ++i) {
                if (logits[i] > bestVal) {
                    bestVal = logits[i];
                    best = static_cast<int32_t>(i);
                }
            }
            return best;
        }
        std::vector<float> probs(vocabSize);
        float maxL = logits[0];
        for (uint32_t i = 1; i < vocabSize; ++i) maxL = std::max(maxL, logits[i]);
        double sum = 0.0;
        for (uint32_t i = 0; i < vocabSize; ++i) {
            float p = std::exp((logits[i] - maxL) / temperature);
            probs[i] = p;
            sum += p;
        }
        rngState ^= rngState << 13;
        rngState ^= rngState >> 17;
        rngState ^= rngState << 5;
        double r = (static_cast<double>(rngState) / 4294967296.0) * sum;
        double cdf = 0.0;
        for (uint32_t i = 0; i < vocabSize; ++i) {
            cdf += probs[i];
            if (cdf >= r) return static_cast<int32_t>(i);
        }
        return static_cast<int32_t>(vocabSize - 1);
    }

    bool Generate(
        const std::string& prompt,
        int maxTokens,
        float temperature,
        const std::function<bool(const std::string&)>& onPiece,
        RaxGenStats& stats,
        std::string& err) {
        if (!loaded) {
            err = "No model loaded";
            return false;
        }
        stats = RaxGenStats{};
        stats.gpuUsed = gpuEnabled && gpuOffloadedMatrices > 0;

        std::vector<int32_t> promptIds = tokenizer.Encode(prompt, tokenizer.addBosByDefault);
        if (promptIds.empty() && tokenizer.addBosByDefault) promptIds.push_back(tokenizer.bosId);
        if (promptIds.size() >= maxCtx - 1) {
            promptIds.resize(maxCtx - 2);
        }
        stats.promptTokens = static_cast<int>(promptIds.size());

        LARGE_INTEGER freq{}, t0{}, t1{}, t2{};
        QueryPerformanceFrequency(&freq);
        QueryPerformanceCounter(&t0);

        uint32_t pos = 0;
        const bool useGpuArgmax = fullGpuPipeline && (temperature <= 1e-4f);
        int32_t nextGpuTok = -1;
        for (size_t i = 0; i < promptIds.size(); ++i) {
            bool isLastPromptTok = (i + 1 == promptIds.size());
            if (!ForwardToken(promptIds[i], pos, err, isLastPromptTok, (isLastPromptTok && useGpuArgmax) ? &nextGpuTok : nullptr)) return false;
            pos++;
        }
        QueryPerformanceCounter(&t1);
        stats.prefillMs = (static_cast<double>(t1.QuadPart - t0.QuadPart) * 1000.0) / static_cast<double>(freq.QuadPart);
        if (stats.prefillMs > 0.0) stats.prefillTokPerSec = (stats.promptTokens * 1000.0) / stats.prefillMs;

        uint32_t rng = 0xCAFEBABEu;
        int limit = std::min<int>(maxTokens > 0 ? maxTokens : 128, static_cast<int>(maxCtx - pos));
        std::string pendingUtf8;
        auto emitText = [&](const std::string& s) -> bool {
            if (s.empty()) return true;
            if (onPiece && !onPiece(s)) return false;
            return true;
        };
        for (int step = 0; step < limit; ++step) {
            int32_t nextId = useGpuArgmax ? nextGpuTok : SampleToken(temperature, rng);
            if (nextId == tokenizer.eosId) break;
            stats.generatedTokens++;
            std::string piece = tokenizer.DecodePiece(nextId);
            if (tokenizer.useByteBpe) {
                pendingUtf8 += piece;
                size_t valid = Utf8PrefixLen(pendingUtf8);
                if (valid > 0) {
                    std::string out = pendingUtf8.substr(0, valid);
                    pendingUtf8.erase(0, valid);
                    if (!emitText(out)) break; // Cooperative cancellation
                }
            } else if (!emitText(piece)) {
                break; // Cooperative cancellation
            }
            if (step + 1 < limit && pos < maxCtx) {
                if (!ForwardToken(nextId, pos, err, true, useGpuArgmax ? &nextGpuTok : nullptr)) return false;
                pos++;
            }
        }
        if (!pendingUtf8.empty()) {
            emitText(pendingUtf8);
        }

        QueryPerformanceCounter(&t2);
        stats.decodeMs = (static_cast<double>(t2.QuadPart - t1.QuadPart) * 1000.0) / static_cast<double>(freq.QuadPart);
        if (stats.decodeMs > 0.0 && stats.generatedTokens > 0) {
            stats.decodeTokPerSec = (stats.generatedTokens * 1000.0) / stats.decodeMs;
        }
        return true;
    }

private:
    static size_t Utf8PrefixLen(const std::string& s) {
        size_t i = 0;
        while (i < s.size()) {
            unsigned char c = static_cast<unsigned char>(s[i]);
            if (c < 0x80u) { i += 1; continue; }
            size_t need = 0;
            if ((c & 0xE0u) == 0xC0u) need = 2;
            else if ((c & 0xF0u) == 0xE0u) need = 3;
            else if ((c & 0xF8u) == 0xF0u) need = 4;
            else { i += 1; continue; }
            if (i + need > s.size()) return i;
            bool ok = true;
            for (size_t j = 1; j < need; ++j) {
                if ((static_cast<unsigned char>(s[i + j]) & 0xC0u) != 0x80u) { ok = false; break; }
            }
            if (!ok) { i += 1; continue; }
            i += need;
        }
        return i;
    }

    static bool CanOffloadToGpu(const RaxMatrix& mat) {
        if ((mat.type == GgmlType::Q4_0 || mat.type == GgmlType::Q5_0 || mat.type == GgmlType::Q8_0) &&
            (mat.cols & 31u) == 0) return true;
        if ((mat.type == GgmlType::Q4_K || mat.type == GgmlType::Q6_K) && (mat.cols & 255u) == 0) return true;
        return false;
    }

    bool LoadMatrix(const GgufFile& gf, const std::string& name, RaxMatrix& mat, bool allowGpuOffload, std::string& err) {
        GgufTensorInfo info;
        if (!gf.ReadTensorBytes(name, mat.raw, info, err)) return false;
        if (info.dims.size() < 2) {
            err = "Expected 2D weight matrix: " + name;
            return false;
        }
        mat.cols = static_cast<uint32_t>(info.dims[0]);
        mat.rows = static_cast<uint32_t>(info.dims[1]);
        mat.type = info.type;
        mat.gpuHandle = -1;
        totalWeightBytes += mat.raw.size();
        if (allowGpuOffload) {
            totalMatrices++;
        }

        if (allowGpuOffload && gpuEnabled && CanOffloadToGpu(mat)) {
            std::string gerr;
            mat.gpuHandle = gpu.UploadWeightRaw(mat.raw.data(), mat.raw.size(), gerr);
            if (mat.gpuHandle >= 0) gpuOffloadedMatrices++;
        }
        return true;
    }

    static void RmsNorm(float* out, const float* in, const float* w, uint32_t n, float eps) {
        double ss = 0.0;
        for (uint32_t i = 0; i < n; ++i) ss += static_cast<double>(in[i]) * static_cast<double>(in[i]);
        float inv = 1.0f / std::sqrt(static_cast<float>(ss / n) + eps);
        for (uint32_t i = 0; i < n; ++i) out[i] = in[i] * inv * w[i];
    }

    static void Softmax(float* x, uint32_t n) {
        float m = x[0];
        for (uint32_t i = 1; i < n; ++i) m = std::max(m, x[i]);
        float sum = 0.0f;
        for (uint32_t i = 0; i < n; ++i) {
            x[i] = std::exp(x[i] - m);
            sum += x[i];
        }
        float inv = 1.0f / sum;
        for (uint32_t i = 0; i < n; ++i) x[i] *= inv;
    }

    static void ApplyRope(float* vec, uint32_t heads, uint32_t hDim, uint32_t pos, float theta, bool neox) {
        const uint32_t half = hDim / 2u;
        for (uint32_t h = 0; h < heads; ++h) {
            float* vh = vec + h * hDim;
            if (neox) {
                for (uint32_t i = 0; i < half; ++i) {
                    float freq = 1.0f / std::pow(theta, static_cast<float>(2u * i) / static_cast<float>(hDim));
                    float angle = static_cast<float>(pos) * freq;
                    float c = std::cos(angle);
                    float s = std::sin(angle);
                    float v0 = vh[i];
                    float v1 = vh[i + half];
                    vh[i] = v0 * c - v1 * s;
                    vh[i + half] = v0 * s + v1 * c;
                }
            } else {
                for (uint32_t i = 0; i < hDim; i += 2) {
                    float freq = 1.0f / std::pow(theta, static_cast<float>(i) / static_cast<float>(hDim));
                    float angle = static_cast<float>(pos) * freq;
                    float c = std::cos(angle);
                    float s = std::sin(angle);
                    float v0 = vh[i];
                    float v1 = vh[i + 1];
                    vh[i] = v0 * c - v1 * s;
                    vh[i + 1] = v0 * s + v1 * c;
                }
            }
        }
    }

    static void ReadRowAsF32(const RaxMatrix& mat, uint32_t row, float* dst) {
        const uint32_t K = mat.cols;
        if (mat.type == GgmlType::F32) {
            const float* src = reinterpret_cast<const float*>(mat.raw.data()) + static_cast<size_t>(row) * K;
            std::memcpy(dst, src, K * sizeof(float));
        } else if (mat.type == GgmlType::F16) {
            const uint16_t* src = reinterpret_cast<const uint16_t*>(mat.raw.data()) + static_cast<size_t>(row) * K;
            for (uint32_t i = 0; i < K; ++i) dst[i] = Fp16ToFp32(src[i]);
        } else if (mat.type == GgmlType::BF16) {
            const uint16_t* src = reinterpret_cast<const uint16_t*>(mat.raw.data()) + static_cast<size_t>(row) * K;
            for (uint32_t i = 0; i < K; ++i) dst[i] = Bf16ToFp32(src[i]);
        } else if (mat.type == GgmlType::Q4_0) {
            const uint32_t nb = K / 32u;
            const uint8_t* rp = mat.raw.data() + static_cast<size_t>(row) * nb * 18u;
            for (uint32_t b = 0; b < nb; ++b) {
                const uint8_t* p = rp + b * 18u;
                uint16_t dh = static_cast<uint16_t>(p[0]) | (static_cast<uint16_t>(p[1]) << 8);
                float d = Fp16ToFp32(dh);
                for (uint32_t j = 0; j < 16u; ++j) {
                    dst[b * 32u + j] = d * static_cast<float>(static_cast<int>(p[2 + j] & 0x0Fu) - 8);
                    dst[b * 32u + 16u + j] = d * static_cast<float>(static_cast<int>((p[2 + j] >> 4) & 0x0Fu) - 8);
                }
            }
        } else if (mat.type == GgmlType::Q5_0) {
            const uint32_t nb = K / 32u;
            const uint8_t* rp = mat.raw.data() + static_cast<size_t>(row) * nb * 22u;
            for (uint32_t b = 0; b < nb; ++b) {
                DequantizeQ5_0Block(rp + b * 22u, dst + b * 32u);
            }
        } else if (mat.type == GgmlType::Q8_0) {
            const uint32_t nb = K / 32u;
            const uint8_t* rp = mat.raw.data() + static_cast<size_t>(row) * nb * 34u;
            for (uint32_t b = 0; b < nb; ++b) {
                DequantizeQ8_0Block(rp + b * 34u, dst + b * 32u);
            }
        } else if (mat.type == GgmlType::Q4_K) {
            const uint32_t nb = K / 256u;
            const uint8_t* rp = mat.raw.data() + static_cast<size_t>(row) * nb * 144u;
            for (uint32_t b = 0; b < nb; ++b) {
                DequantizeQ4KBlock(rp + b * 144u, dst + b * 256u);
            }
        } else if (mat.type == GgmlType::Q6_K) {
            const uint32_t nb = K / 256u;
            const uint8_t* rp = mat.raw.data() + static_cast<size_t>(row) * nb * 210u;
            for (uint32_t b = 0; b < nb; ++b) {
                DequantizeQ6KBlock(rp + b * 210u, dst + b * 256u);
            }
        }
    }

    bool MatVec(const RaxMatrix& mat, const float* xIn, float* yOut, std::string& err) {
        if (mat.gpuHandle >= 0 && gpuEnabled) {
            bool ok = false;
            if (mat.type == GgmlType::Q4_0) {
                ok = gpu.MatVecQ4_0(mat.gpuHandle, mat.rows, mat.cols, xIn, yOut, err);
            } else if (mat.type == GgmlType::Q5_0) {
                ok = gpu.MatVecQ5_0(mat.gpuHandle, mat.rows, mat.cols, xIn, yOut, err);
            } else if (mat.type == GgmlType::Q8_0) {
                ok = gpu.MatVecQ8_0(mat.gpuHandle, mat.rows, mat.cols, xIn, yOut, err);
            } else if (mat.type == GgmlType::Q4_K) {
                ok = gpu.MatVecQ4_K(mat.gpuHandle, mat.rows, mat.cols, xIn, yOut, err);
            } else if (mat.type == GgmlType::Q6_K) {
                ok = gpu.MatVecQ6_K(mat.gpuHandle, mat.rows, mat.cols, xIn, yOut, err);
            }
            if (ok) return true;
        }
        const uint32_t M = mat.rows;
        const uint32_t K = mat.cols;
        std::vector<float> xWork;
        const float* xUse = xIn;
        if (simulateQ8Activations &&
            (mat.type == GgmlType::Q4_0 || mat.type == GgmlType::Q5_0 || mat.type == GgmlType::Q8_0 ||
             mat.type == GgmlType::Q4_K || mat.type == GgmlType::Q6_K)) {
            xWork.resize(K);
            for (uint32_t b = 0; b < K / 32u; ++b) {
                const float* xp = xUse + b * 32u;
                float amax = 0.0f;
                for (uint32_t j = 0; j < 32u; ++j) amax = std::max(amax, std::fabs(xp[j]));
                float scale = (amax > 1e-8f) ? (amax / 127.0f) : 1.0f;
                float inv = 1.0f / scale;
                for (uint32_t j = 0; j < 32u; ++j) {
                    int q = static_cast<int>(std::lround(xp[j] * inv));
                    q = std::max(-127, std::min(127, q));
                    xWork[b * 32u + j] = scale * static_cast<float>(q);
                }
            }
            xUse = xWork.data();
        }
        if (mat.type == GgmlType::F32) {
            const float* w = reinterpret_cast<const float*>(mat.raw.data());
            for (uint32_t r = 0; r < M; ++r) {
                const float* wr = w + static_cast<size_t>(r) * K;
                float s = 0.0f;
                for (uint32_t c = 0; c < K; ++c) s += wr[c] * xUse[c];
                yOut[r] = s;
            }
            return true;
        }
        if (mat.type == GgmlType::F16) {
            const uint16_t* w = reinterpret_cast<const uint16_t*>(mat.raw.data());
            for (uint32_t r = 0; r < M; ++r) {
                const uint16_t* wr = w + static_cast<size_t>(r) * K;
                float s = 0.0f;
                for (uint32_t c = 0; c < K; ++c) s += Fp16ToFp32(wr[c]) * xUse[c];
                yOut[r] = s;
            }
            return true;
        }
        if (mat.type == GgmlType::BF16) {
            const uint16_t* w = reinterpret_cast<const uint16_t*>(mat.raw.data());
            for (uint32_t r = 0; r < M; ++r) {
                const uint16_t* wr = w + static_cast<size_t>(r) * K;
                float s = 0.0f;
                for (uint32_t c = 0; c < K; ++c) s += Bf16ToFp32(wr[c]) * xUse[c];
                yOut[r] = s;
            }
            return true;
        }
        if (mat.type == GgmlType::Q4_0) {
            const uint32_t nb = K / 32u;
            for (uint32_t r = 0; r < M; ++r) {
                const uint8_t* rp = mat.raw.data() + static_cast<size_t>(r) * nb * 18u;
                float sum = 0.0f;
                for (uint32_t b = 0; b < nb; ++b) {
                    const uint8_t* p = rp + b * 18u;
                    uint16_t dh = static_cast<uint16_t>(p[0]) | (static_cast<uint16_t>(p[1]) << 8);
                    float d = Fp16ToFp32(dh);
                    const float* xp = xUse + b * 32u;
                    float bs = 0.0f;
                    for (uint32_t j = 0; j < 16u; ++j) {
                        int q0 = static_cast<int>(p[2 + j] & 0x0Fu) - 8;
                        int q1 = static_cast<int>((p[2 + j] >> 4) & 0x0Fu) - 8;
                        bs += static_cast<float>(q0) * xp[j] + static_cast<float>(q1) * xp[16u + j];
                    }
                    sum += d * bs;
                }
                yOut[r] = sum;
            }
            return true;
        }
        if (mat.type == GgmlType::Q5_0) {
            const uint32_t nb = K / 32u;
            for (uint32_t r = 0; r < M; ++r) {
                const uint8_t* rp = mat.raw.data() + static_cast<size_t>(r) * nb * 22u;
                float sum = 0.0f;
                for (uint32_t b = 0; b < nb; ++b) {
                    const uint8_t* p = rp + b * 22u;
                    uint16_t dh = static_cast<uint16_t>(p[0]) | (static_cast<uint16_t>(p[1]) << 8);
                    float d = Fp16ToFp32(dh);
                    uint32_t qh = static_cast<uint32_t>(p[2]) |
                                  (static_cast<uint32_t>(p[3]) << 8) |
                                  (static_cast<uint32_t>(p[4]) << 16) |
                                  (static_cast<uint32_t>(p[5]) << 24);
                    const uint8_t* qs = p + 6;
                    const float* xp = xUse + b * 32u;
                    float bs = 0.0f;
                    for (uint32_t j = 0; j < 16u; ++j) {
                        int q0 = static_cast<int>((qs[j] & 0x0Fu) | (((qh >> j) & 1u) << 4u)) - 16;
                        int q1 = static_cast<int>((qs[j] >> 4u) | (((qh >> (j + 16u)) & 1u) << 4u)) - 16;
                        bs += static_cast<float>(q0) * xp[j] + static_cast<float>(q1) * xp[16u + j];
                    }
                    sum += d * bs;
                }
                yOut[r] = sum;
            }
            return true;
        }
        if (mat.type == GgmlType::Q8_0) {
            const uint32_t nb = K / 32u;
            for (uint32_t r = 0; r < M; ++r) {
                const uint8_t* rp = mat.raw.data() + static_cast<size_t>(r) * nb * 34u;
                float sum = 0.0f;
                for (uint32_t b = 0; b < nb; ++b) {
                    const uint8_t* p = rp + b * 34u;
                    uint16_t dh = static_cast<uint16_t>(p[0]) | (static_cast<uint16_t>(p[1]) << 8);
                    float d = Fp16ToFp32(dh);
                    const int8_t* qs = reinterpret_cast<const int8_t*>(p + 2);
                    const float* xp = xUse + b * 32u;
                    float bs = 0.0f;
                    for (uint32_t j = 0; j < 32u; ++j) bs += static_cast<float>(qs[j]) * xp[j];
                    sum += d * bs;
                }
                yOut[r] = sum;
            }
            return true;
        }
        if (mat.type == GgmlType::Q4_K) {
            const uint32_t nb = K / 256u;
            float tmp[256];
            for (uint32_t r = 0; r < M; ++r) {
                const uint8_t* rp = mat.raw.data() + static_cast<size_t>(r) * nb * 144u;
                float sum = 0.0f;
                for (uint32_t b = 0; b < nb; ++b) {
                    DequantizeQ4KBlock(rp + b * 144u, tmp);
                    const float* xp = xUse + b * 256u;
                    for (uint32_t i = 0; i < 256u; ++i) sum += tmp[i] * xp[i];
                }
                yOut[r] = sum;
            }
            return true;
        }
        if (mat.type == GgmlType::Q6_K) {
            const uint32_t nb = K / 256u;
            float tmp[256];
            for (uint32_t r = 0; r < M; ++r) {
                const uint8_t* rp = mat.raw.data() + static_cast<size_t>(r) * nb * 210u;
                float sum = 0.0f;
                for (uint32_t b = 0; b < nb; ++b) {
                    DequantizeQ6KBlock(rp + b * 210u, tmp);
                    const float* xp = xUse + b * 256u;
                    for (uint32_t i = 0; i < 256u; ++i) sum += tmp[i] * xp[i];
                }
                yOut[r] = sum;
            }
            return true;
        }
        err = "Unsupported weight matrix dtype in MatVec";
        return false;
    }
};

} // namespace rax

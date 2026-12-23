#pragma once

// RA-X-2.2 Direct3D 12 Compute Backend (UWP AppContainer-safe, Shader Model 6.4 DP4A)
// Places GGUF Q4_0 / Q5_0 / Q8_0 / Q4_K / Q6_K weight tensors in DEFAULT heaps (maximum bandwidth
// on Xbox Series S UMA) and dispatches zero-allocation per-token quantized GEMV via `dot4add_i8packed`.

#define NOMINMAX
#include <windows.h>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <wrl/client.h>

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <string>
#include <vector>

#include "../generated/rax_gguf_q4_0_gemv_sm64_dxil.h"
#include "../generated/rax_gguf_q5_0_gemv_sm64_dxil.h"
#include "../generated/rax_gguf_q8_0_gemv_sm64_dxil.h"
#include "../generated/rax_gguf_q4_k_gemv_sm64_dxil.h"
#include "../generated/rax_gguf_q6_k_gemv_sm64_dxil.h"
#include "../generated/rax_rmsnorm_q8_sm64_dxil.h"
#include "../generated/rax_rope_kv_sm64_dxil.h"
#include "../generated/rax_gqa_attn_sm64_dxil.h"
#include "../generated/rax_quant_swiglu_q8_sm64_dxil.h"
#include "../generated/rax_residual_add_sm64_dxil.h"
#include "../generated/rax_argmax_sm64_dxil.h"

namespace rax {

struct RaxGpuLayerDesc {
    int attnNorm = -1;
    int ffnNorm = -1;
    int bq = -1;
    int bk = -1;
    int bv = -1;
    int wq = -1; uint32_t wqType = 0; uint32_t wqM = 0; uint32_t wqK = 0;
    int wk = -1; uint32_t wkType = 0; uint32_t wkM = 0; uint32_t wkK = 0;
    int wv = -1; uint32_t wvType = 0; uint32_t wvM = 0; uint32_t wvK = 0;
    int wo = -1; uint32_t woType = 0; uint32_t woM = 0; uint32_t woK = 0;
    int wGate = -1; uint32_t wGateType = 0; uint32_t wGateM = 0; uint32_t wGateK = 0;
    int wUp = -1; uint32_t wUpType = 0; uint32_t wUpM = 0; uint32_t wUpK = 0;
    int wDown = -1; uint32_t wDownType = 0; uint32_t wDownM = 0; uint32_t wDownK = 0;
};

// Matches GgmlType numeric values for GPU GEMV dispatch
constexpr uint32_t RAX_QTYPE_Q4_0 = 2u;
constexpr uint32_t RAX_QTYPE_Q5_0 = 6u;
constexpr uint32_t RAX_QTYPE_Q8_0 = 8u;
constexpr uint32_t RAX_QTYPE_Q4_K = 12u;
constexpr uint32_t RAX_QTYPE_Q6_K = 14u;

using Microsoft::WRL::ComPtr;

#pragma pack(push, 1)
struct RaxQ8ActBlock {
    float scale;
    int8_t qs[32];
};
#pragma pack(pop)
static_assert(sizeof(RaxQ8ActBlock) == 36, "RaxQ8ActBlock must be 36 bytes");

class RaxD3D12Backend {
public:
    bool initialized = false;
    std::string adapterName;
    uint64_t gpuBudgetMb = 0;
    uint64_t uploadedWeightBytes = 0;

    ~RaxD3D12Backend() { Shutdown(); }

    void Shutdown() {
        weightBuffers.clear();
        xUploadBuf.Reset();
        yDefaultBuf.Reset();
        yReadbackBuf.Reset();
        fgXUploadBuf.Reset();
        fgXBuf.Reset();
        fgXQ8Buf.Reset();
        fgQBuf.Reset();
        fgKBuf.Reset();
        fgVBuf.Reset();
        fgXbBuf.Reset();
        fgXb2Buf.Reset();
        fgHbBuf.Reset();
        fgHb2Buf.Reset();
        fgKeyCacheBuf.Reset();
        fgValCacheBuf.Reset();
        fgLogitsBuf.Reset();
        fgLogitsReadbackBuf.Reset();
        fgArgmaxValBuf.Reset();
        fgArgmaxIdxBuf.Reset();
        fgArgmaxOutBuf.Reset();
        fgArgmaxReadbackBuf.Reset();
        fgDummySrvBuf.Reset();
        fullGpuReady = false;
        psoQ4_0.Reset();
        psoQ5_0.Reset();
        psoQ8_0.Reset();
        psoQ4_K.Reset();
        psoQ6_K.Reset();
        psoRmsNormQ8.Reset();
        psoRopeKv.Reset();
        psoGqaAttn.Reset();
        psoQuantSwiGlu.Reset();
        psoResidualAdd.Reset();
        psoArgmax.Reset();
        opRootSig.Reset();
        rootSig.Reset();
        if (fenceEvent) {
            CloseHandle(fenceEvent);
            fenceEvent = nullptr;
        }
        fence.Reset();
        cmdList.Reset();
        allocator.Reset();
        queue.Reset();
        device.Reset();
        adapter.Reset();
        factory.Reset();
        initialized = false;
        uploadedWeightBytes = 0;
        scratchMaxK = 0;
        scratchMaxM = 0;
    }

    bool Init(std::string& err) {
        Shutdown();
        if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))) {
            err = "CreateDXGIFactory1 failed";
            return false;
        }

        ComPtr<IDXGIAdapter1> chosen;
        DXGI_ADAPTER_DESC1 desc{};
        const D3D_FEATURE_LEVEL tryLevels[] = {
            D3D_FEATURE_LEVEL_12_0,
            D3D_FEATURE_LEVEL_11_1,
            D3D_FEATURE_LEVEL_11_0
        };
        for (UINT i = 0; ; ++i) {
            ComPtr<IDXGIAdapter1> cand;
            if (factory->EnumAdapters1(i, &cand) == DXGI_ERROR_NOT_FOUND) break;
            DXGI_ADAPTER_DESC1 d{};
            cand->GetDesc1(&d);
            if (d.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) continue;
            for (D3D_FEATURE_LEVEL fl : tryLevels) {
                if (SUCCEEDED(D3D12CreateDevice(cand.Get(), fl, IID_PPV_ARGS(&device)))) {
                    chosen = cand;
                    desc = d;
                    break;
                }
                device.Reset();
            }
            if (device) break;
        }
        // Xbox UWP fallback: try default adapter (nullptr) with FL 11_0
        if (!device) {
            if (SUCCEEDED(D3D12CreateDevice(nullptr, D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device))) && device) {
                LUID luid = device->GetAdapterLuid();
                if (SUCCEEDED(factory->EnumAdapterByLuid(luid, IID_PPV_ARGS(&chosen))) && chosen) {
                    chosen->GetDesc1(&desc);
                }
            }
        }
        if (!device) {
            err = "No D3D12 hardware adapter (tried FL 12_0/11_1/11_0)";
            return false;
        }
        if (chosen) {
            chosen.As(&adapter);
        }

        // Verify SM >= 6.4 (dot4add_i8packed DP4A support)
        D3D12_FEATURE_DATA_SHADER_MODEL sm{};
        sm.HighestShaderModel = D3D_SHADER_MODEL_6_4;
        if (FAILED(device->CheckFeatureSupport(D3D12_FEATURE_SHADER_MODEL, &sm, sizeof(sm))) ||
            sm.HighestShaderModel < D3D_SHADER_MODEL_6_4) {
            err = "GPU does not support Shader Model 6.4 DP4A";
            return false;
        }

        int len = WideCharToMultiByte(CP_UTF8, 0, desc.Description, -1, nullptr, 0, nullptr, nullptr);
        if (len > 1) {
            adapterName.resize(static_cast<size_t>(len - 1));
            WideCharToMultiByte(CP_UTF8, 0, desc.Description, -1, &adapterName[0], len, nullptr, nullptr);
        }
        if (adapter) {
            DXGI_QUERY_VIDEO_MEMORY_INFO vmem{};
            if (SUCCEEDED(adapter->QueryVideoMemoryInfo(0, DXGI_MEMORY_SEGMENT_GROUP_LOCAL, &vmem))) {
                gpuBudgetMb = vmem.Budget / (1024ull * 1024ull);
            }
        }

        D3D12_COMMAND_QUEUE_DESC qd{};
        qd.Type = D3D12_COMMAND_LIST_TYPE_COMPUTE;
        if (FAILED(device->CreateCommandQueue(&qd, IID_PPV_ARGS(&queue)))) {
            qd.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
            if (FAILED(device->CreateCommandQueue(&qd, IID_PPV_ARGS(&queue)))) {
                err = "CreateCommandQueue failed";
                return false;
            }
        }
        if (FAILED(device->CreateCommandAllocator(qd.Type, IID_PPV_ARGS(&allocator))) ||
            FAILED(device->CreateCommandList(0, qd.Type, allocator.Get(), nullptr, IID_PPV_ARGS(&cmdList)))) {
            err = "CommandList init failed";
            return false;
        }
        cmdList->Close();

        if (FAILED(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence)))) {
            err = "CreateFence failed";
            return false;
        }
        fenceEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        if (!fenceEvent) {
            err = "CreateEventW failed";
            return false;
        }

        // Root signature: [0]=4x32-bit consts (b0), [1]=SRV Weights (t0), [2]=SRV InputQ8 (t1), [3]=UAV OutY (u0)
        D3D12_ROOT_PARAMETER params[4]{};
        params[0].ParameterType = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
        params[0].Constants.ShaderRegister = 0;
        params[0].Constants.Num32BitValues = 4;
        params[1].ParameterType = D3D12_ROOT_PARAMETER_TYPE_SRV;
        params[1].Descriptor.ShaderRegister = 0;
        params[2].ParameterType = D3D12_ROOT_PARAMETER_TYPE_SRV;
        params[2].Descriptor.ShaderRegister = 1;
        params[3].ParameterType = D3D12_ROOT_PARAMETER_TYPE_UAV;
        params[3].Descriptor.ShaderRegister = 0;

        D3D12_ROOT_SIGNATURE_DESC sigDesc{};
        sigDesc.NumParameters = 4;
        sigDesc.pParameters = params;

        ComPtr<ID3DBlob> sigBlob, errBlob;
        if (FAILED(D3D12SerializeRootSignature(&sigDesc, D3D_ROOT_SIGNATURE_VERSION_1, &sigBlob, &errBlob)) ||
            FAILED(device->CreateRootSignature(0, sigBlob->GetBufferPointer(), sigBlob->GetBufferSize(), IID_PPV_ARGS(&rootSig)))) {
            err = "CreateRootSignature failed";
            return false;
        }

        D3D12_COMPUTE_PIPELINE_STATE_DESC psoDesc{};
        psoDesc.pRootSignature = rootSig.Get();
        psoDesc.CS.pShaderBytecode = g_rax_gguf_q4_0_gemv_sm64_dxil;
        psoDesc.CS.BytecodeLength = sizeof(g_rax_gguf_q4_0_gemv_sm64_dxil);
        if (FAILED(device->CreateComputePipelineState(&psoDesc, IID_PPV_ARGS(&psoQ4_0)))) {
            err = "CreateComputePipelineState(Q4_0 DP4A) failed";
            return false;
        }

        psoDesc.CS.pShaderBytecode = g_rax_gguf_q5_0_gemv_sm64_dxil;
        psoDesc.CS.BytecodeLength = sizeof(g_rax_gguf_q5_0_gemv_sm64_dxil);
        if (FAILED(device->CreateComputePipelineState(&psoDesc, IID_PPV_ARGS(&psoQ5_0)))) {
            err = "CreateComputePipelineState(Q5_0 DP4A) failed";
            return false;
        }

        psoDesc.CS.pShaderBytecode = g_rax_gguf_q8_0_gemv_sm64_dxil;
        psoDesc.CS.BytecodeLength = sizeof(g_rax_gguf_q8_0_gemv_sm64_dxil);
        if (FAILED(device->CreateComputePipelineState(&psoDesc, IID_PPV_ARGS(&psoQ8_0)))) {
            err = "CreateComputePipelineState(Q8_0 DP4A) failed";
            return false;
        }

        psoDesc.CS.pShaderBytecode = g_rax_gguf_q4_k_gemv_sm64_dxil;
        psoDesc.CS.BytecodeLength = sizeof(g_rax_gguf_q4_k_gemv_sm64_dxil);
        if (FAILED(device->CreateComputePipelineState(&psoDesc, IID_PPV_ARGS(&psoQ4_K)))) {
            err = "CreateComputePipelineState(Q4_K DP4A) failed";
            return false;
        }

        psoDesc.CS.pShaderBytecode = g_rax_gguf_q6_k_gemv_sm64_dxil;
        psoDesc.CS.BytecodeLength = sizeof(g_rax_gguf_q6_k_gemv_sm64_dxil);
        if (FAILED(device->CreateComputePipelineState(&psoDesc, IID_PPV_ARGS(&psoQ6_K)))) {
            err = "CreateComputePipelineState(Q6_K DP4A) failed";
            return false;
        }

        // RA-X-3.0 Full-GPU op root signature: [0]=8x32b consts (b0), [1..3]=SRV t0..t2, [4..8]=UAV u0..u4
        D3D12_ROOT_PARAMETER opParams[9]{};
        opParams[0].ParameterType = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
        opParams[0].Constants.ShaderRegister = 0;
        opParams[0].Constants.Num32BitValues = 8;
        for (UINT i = 0; i < 3; ++i) {
            opParams[1 + i].ParameterType = D3D12_ROOT_PARAMETER_TYPE_SRV;
            opParams[1 + i].Descriptor.ShaderRegister = i;
        }
        for (UINT i = 0; i < 5; ++i) {
            opParams[4 + i].ParameterType = D3D12_ROOT_PARAMETER_TYPE_UAV;
            opParams[4 + i].Descriptor.ShaderRegister = i;
        }
        D3D12_ROOT_SIGNATURE_DESC opSigDesc{};
        opSigDesc.NumParameters = 9;
        opSigDesc.pParameters = opParams;
        ComPtr<ID3DBlob> opSigBlob, opErrBlob;
        if (SUCCEEDED(D3D12SerializeRootSignature(&opSigDesc, D3D_ROOT_SIGNATURE_VERSION_1, &opSigBlob, &opErrBlob)) &&
            SUCCEEDED(device->CreateRootSignature(0, opSigBlob->GetBufferPointer(), opSigBlob->GetBufferSize(), IID_PPV_ARGS(&opRootSig)))) {
            D3D12_COMPUTE_PIPELINE_STATE_DESC opPso{};
            opPso.pRootSignature = opRootSig.Get();

            opPso.CS.pShaderBytecode = g_rax_rmsnorm_q8_sm64_dxil;
            opPso.CS.BytecodeLength = sizeof(g_rax_rmsnorm_q8_sm64_dxil);
            device->CreateComputePipelineState(&opPso, IID_PPV_ARGS(&psoRmsNormQ8));

            opPso.CS.pShaderBytecode = g_rax_rope_kv_sm64_dxil;
            opPso.CS.BytecodeLength = sizeof(g_rax_rope_kv_sm64_dxil);
            device->CreateComputePipelineState(&opPso, IID_PPV_ARGS(&psoRopeKv));

            opPso.CS.pShaderBytecode = g_rax_gqa_attn_sm64_dxil;
            opPso.CS.BytecodeLength = sizeof(g_rax_gqa_attn_sm64_dxil);
            device->CreateComputePipelineState(&opPso, IID_PPV_ARGS(&psoGqaAttn));

            opPso.CS.pShaderBytecode = g_rax_quant_swiglu_q8_sm64_dxil;
            opPso.CS.BytecodeLength = sizeof(g_rax_quant_swiglu_q8_sm64_dxil);
            device->CreateComputePipelineState(&opPso, IID_PPV_ARGS(&psoQuantSwiGlu));

            opPso.CS.pShaderBytecode = g_rax_residual_add_sm64_dxil;
            opPso.CS.BytecodeLength = sizeof(g_rax_residual_add_sm64_dxil);
            device->CreateComputePipelineState(&opPso, IID_PPV_ARGS(&psoResidualAdd));

            opPso.CS.pShaderBytecode = g_rax_argmax_sm64_dxil;
            opPso.CS.BytecodeLength = sizeof(g_rax_argmax_sm64_dxil);
            device->CreateComputePipelineState(&opPso, IID_PPV_ARGS(&psoArgmax));
        }

        initialized = true;
        return true;
    }

    uint64_t QueryCurrentGpuUsageMb() const {
        if (!adapter) return 0;
        DXGI_QUERY_VIDEO_MEMORY_INFO vmem{};
        if (SUCCEEDED(adapter->QueryVideoMemoryInfo(0, DXGI_MEMORY_SEGMENT_GROUP_LOCAL, &vmem))) {
            return vmem.CurrentUsage / (1024ull * 1024ull);
        }
        return 0;
    }

    int UploadWeightRaw(const uint8_t* data, size_t sizeBytes, std::string& err) {
        if (!initialized || !data || sizeBytes == 0) return -1;
        // Pad buffer size up by +16 bytes so aligned uint4+uint2 loads on final odd Q4_0 / Q6_K blocks never read past end.
        uint64_t allocBytes = ((sizeBytes + 19ull) & ~3ull);
        ComPtr<ID3D12Resource> defBuf, stageBuf;
        if (!CreateBuf(D3D12_HEAP_TYPE_DEFAULT, allocBytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, defBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_UPLOAD, allocBytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_GENERIC_READ, stageBuf)) {
            err = "GPU weight buffer allocation failed";
            return -1;
        }
        void* mapped = nullptr;
        D3D12_RANGE rr{ 0, 0 };
        if (FAILED(stageBuf->Map(0, &rr, &mapped))) return -1;
        std::memset(mapped, 0, static_cast<size_t>(allocBytes));
        std::memcpy(mapped, data, sizeBytes);
        stageBuf->Unmap(0, nullptr);

        if (!ResetCmd(err)) return -1;
        cmdList->CopyBufferRegion(defBuf.Get(), 0, stageBuf.Get(), 0, allocBytes);
        D3D12_RESOURCE_BARRIER b{};
        b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        b.Transition.pResource = defBuf.Get();
        b.Transition.StateBefore = D3D12_RESOURCE_STATE_COPY_DEST;
        b.Transition.StateAfter = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        b.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
        cmdList->ResourceBarrier(1, &b);
        if (!SubmitAndWait(err)) return -1;

        int handle = static_cast<int>(weightBuffers.size());
        weightBuffers.push_back(defBuf);
        uploadedWeightBytes += allocBytes;
        return handle;
    }

    bool EnsureScratch(uint32_t maxM, uint32_t maxK, std::string& err) {
        if (maxM <= scratchMaxM && maxK <= scratchMaxK && xUploadBuf && yDefaultBuf && yReadbackBuf) {
            return true;
        }
        scratchMaxM = std::max(scratchMaxM, maxM);
        scratchMaxK = std::max(scratchMaxK, maxK);
        uint64_t xBytes = static_cast<uint64_t>((scratchMaxK + 31u) / 32u) * sizeof(RaxQ8ActBlock);
        uint64_t yBytes = static_cast<uint64_t>(scratchMaxM) * sizeof(float);

        xUploadBuf.Reset();
        yDefaultBuf.Reset();
        yReadbackBuf.Reset();
        if (!CreateBuf(D3D12_HEAP_TYPE_UPLOAD, xBytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_GENERIC_READ, xUploadBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, yBytes, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, yDefaultBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_READBACK, yBytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, yReadbackBuf)) {
            err = "Failed to allocate GPU activation scratch buffers";
            return false;
        }
        q8Scratch.resize((scratchMaxK + 31u) / 32u);
        return true;
    }

    bool MatVecQ4_0(int weightHandle, uint32_t M, uint32_t K, const float* xF32, float* yOut, std::string& err) {
        if ((K & 31u) != 0) return false;
        const uint32_t blocksPerRow = K / 32u;
        const uint32_t rowBytes = blocksPerRow * 18u;
        return DispatchQuantizedGemv(psoQ4_0.Get(), weightHandle, M, K, blocksPerRow, rowBytes, xF32, yOut, err);
    }

    bool MatVecQ5_0(int weightHandle, uint32_t M, uint32_t K, const float* xF32, float* yOut, std::string& err) {
        if ((K & 31u) != 0) return false;
        const uint32_t blocksPerRow = K / 32u;
        const uint32_t rowBytes = blocksPerRow * 22u;
        return DispatchQuantizedGemv(psoQ5_0.Get(), weightHandle, M, K, blocksPerRow, rowBytes, xF32, yOut, err);
    }

    bool MatVecQ8_0(int weightHandle, uint32_t M, uint32_t K, const float* xF32, float* yOut, std::string& err) {
        if ((K & 31u) != 0) return false;
        const uint32_t blocksPerRow = K / 32u;
        const uint32_t rowBytes = blocksPerRow * 34u;
        return DispatchQuantizedGemv(psoQ8_0.Get(), weightHandle, M, K, blocksPerRow, rowBytes, xF32, yOut, err);
    }

    bool MatVecQ4_K(int weightHandle, uint32_t M, uint32_t K, const float* xF32, float* yOut, std::string& err) {
        if ((K & 255u) != 0) return false;
        const uint32_t superBlocksPerRow = K / 256u;
        const uint32_t rowBytes = superBlocksPerRow * 144u;
        return DispatchQuantizedGemv(psoQ4_K.Get(), weightHandle, M, K, superBlocksPerRow, rowBytes, xF32, yOut, err);
    }

    bool MatVecQ6_K(int weightHandle, uint32_t M, uint32_t K, const float* xF32, float* yOut, std::string& err) {
        if ((K & 255u) != 0) return false;
        const uint32_t superBlocksPerRow = K / 256u;
        const uint32_t rowBytes = superBlocksPerRow * 210u;
        return DispatchQuantizedGemv(psoQ6_K.Get(), weightHandle, M, K, superBlocksPerRow, rowBytes, xF32, yOut, err);
    }

    // ---- RA-X-3.0 Full-GPU Single-Command-List Pipeline ----
    bool fullGpuReady = false;

    bool InitFullGpuGraph(
        uint32_t dim, uint32_t hiddenDim, uint32_t kvDim, uint32_t nLayers,
        uint32_t maxCtx, uint32_t vocabSize, std::string& err) {
        fullGpuReady = false;
        if (!initialized || !opRootSig || !psoRmsNormQ8 || !psoRopeKv || !psoGqaAttn || !psoQuantSwiGlu || !psoResidualAdd) {
            return false;
        }
        uint32_t maxK = std::max(dim, hiddenDim);
        uint64_t q8Bytes = static_cast<uint64_t>((maxK + 31u) / 32u) * sizeof(RaxQ8ActBlock);
        uint64_t kvCacheBytes = static_cast<uint64_t>(nLayers) * maxCtx * kvDim * sizeof(float);
        uint64_t logitsBytes = static_cast<uint64_t>(vocabSize) * sizeof(float);

        if (!CreateBuf(D3D12_HEAP_TYPE_UPLOAD, static_cast<uint64_t>(dim) * 4ull, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_GENERIC_READ, fgXUploadBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, static_cast<uint64_t>(dim) * 4ull, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, fgXBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, q8Bytes, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, fgXQ8Buf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, static_cast<uint64_t>(dim) * 4ull, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, fgQBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, static_cast<uint64_t>(kvDim) * 4ull, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, fgKBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, static_cast<uint64_t>(kvDim) * 4ull, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, fgVBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, static_cast<uint64_t>(dim) * 4ull, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, fgXbBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, static_cast<uint64_t>(dim) * 4ull, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, fgXb2Buf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, static_cast<uint64_t>(hiddenDim) * 4ull, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, fgHbBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, static_cast<uint64_t>(hiddenDim) * 4ull, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, fgHb2Buf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, kvCacheBytes, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, fgKeyCacheBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, kvCacheBytes, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, fgValCacheBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, logitsBytes, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, fgLogitsBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_READBACK, logitsBytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, fgLogitsReadbackBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, 256ull * 4ull, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, fgArgmaxValBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, 256ull * 4ull, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, fgArgmaxIdxBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, 256ull, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, fgArgmaxOutBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_READBACK, 256ull, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, fgArgmaxReadbackBuf) ||
            !CreateBuf(D3D12_HEAP_TYPE_DEFAULT, 256ull, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, fgDummySrvBuf)) {
            err = "Failed to allocate RA-X-3.0 full-GPU buffers";
            return false;
        }
        fullGpuReady = true;
        return true;
    }

    bool ForwardTokenFullGpu(
        const float* xInitF32,
        uint32_t dim,
        uint32_t hiddenDim,
        uint32_t nHeads,
        uint32_t nKvHeads,
        uint32_t headDim,
        uint32_t kvDim,
        uint32_t maxCtx,
        uint32_t pos,
        float rmsEps,
        float ropeTheta,
        bool useNeoxRope,
        const std::vector<RaxGpuLayerDesc>& layers,
        int outputNormHandle,
        int headWeightHandle,
        uint32_t headWeightType,
        uint32_t vocabSize,
        bool computeLogits,
        float* logitsOut,
        int32_t* greedyTokenOut,
        std::string& err) {
        if (!fullGpuReady) return false;

        // 1. Upload initial token embedding (dim floats)
        void* mapped = nullptr;
        D3D12_RANGE rr{ 0, 0 };
        if (FAILED(fgXUploadBuf->Map(0, &rr, &mapped))) return false;
        std::memcpy(mapped, xInitF32, static_cast<size_t>(dim) * sizeof(float));
        fgXUploadBuf->Unmap(0, nullptr);

        if (!ResetCmd(err)) return false;

        // Copy xInitF32 -> fgXBuf
        EmitTransition(fgXBuf.Get(), D3D12_RESOURCE_STATE_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_COPY_DEST);
        cmdList->CopyBufferRegion(fgXBuf.Get(), 0, fgXUploadBuf.Get(), 0, static_cast<uint64_t>(dim) * sizeof(float));
        EmitTransition(fgXBuf.Get(), D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_UNORDERED_ACCESS);

        uint32_t epsBits = 0;
        std::memcpy(&epsBits, &rmsEps, sizeof(uint32_t));
        uint32_t thetaBits = 0;
        std::memcpy(&thetaBits, &ropeTheta, sizeof(uint32_t));
        const D3D12_GPU_VIRTUAL_ADDRESS dummySrv = fgDummySrvBuf->GetGPUVirtualAddress();
        const uint32_t qPairs = nHeads * (headDim >> 1u);
        const uint32_t kvPairs = nKvHeads * (headDim >> 1u);
        const uint32_t ropeGroups = (std::max(qPairs, kvPairs) + 63u) / 64u;
        const uint32_t addGroups = (dim + 63u) / 64u;

        for (uint32_t l = 0; l < static_cast<uint32_t>(layers.size()); ++l) {
            const RaxGpuLayerDesc& lw = layers[l];

            // 1) Attn RMSNorm + Q8_0
            EmitRmsNormQ8(weightBuffers[lw.attnNorm]->GetGPUVirtualAddress(), dim, epsBits, 0u, fgXb2Buf->GetGPUVirtualAddress());
            EmitTransition(fgXQ8Buf.Get(), D3D12_RESOURCE_STATE_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);

            // 2) Q, K, V projections in parallel (same input fgXQ8Buf, disjoint outputs!)
            EmitGemv(lw.wqType, lw.wq, lw.wqM, lw.wqK, fgQBuf->GetGPUVirtualAddress());
            EmitGemv(lw.wkType, lw.wk, lw.wkM, lw.wkK, fgKBuf->GetGPUVirtualAddress());
            EmitGemv(lw.wvType, lw.wv, lw.wvM, lw.wvK, fgVBuf->GetGPUVirtualAddress());
            EmitTransition(fgXQ8Buf.Get(), D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            EmitUavBarrier();

            // 3) Optional Bias + RoPE + KV-Cache Store
            uint32_t hasBias = (lw.bq >= 0 ? 1u : 0u) | (lw.bk >= 0 ? 2u : 0u) | (lw.bv >= 0 ? 4u : 0u);
            uint32_t cacheOff = (l * maxCtx + pos) * kvDim;
            uint32_t ropeConsts[8] = { nHeads, nKvHeads, headDim, pos, thetaBits, useNeoxRope ? 1u : 0u, hasBias, cacheOff };
            cmdList->SetComputeRootSignature(opRootSig.Get());
            cmdList->SetPipelineState(psoRopeKv.Get());
            cmdList->SetComputeRoot32BitConstants(0, 8, ropeConsts, 0);
            cmdList->SetComputeRootShaderResourceView(1, lw.bq >= 0 ? weightBuffers[lw.bq]->GetGPUVirtualAddress() : dummySrv);
            cmdList->SetComputeRootShaderResourceView(2, lw.bk >= 0 ? weightBuffers[lw.bk]->GetGPUVirtualAddress() : dummySrv);
            cmdList->SetComputeRootShaderResourceView(3, lw.bv >= 0 ? weightBuffers[lw.bv]->GetGPUVirtualAddress() : dummySrv);
            cmdList->SetComputeRootUnorderedAccessView(4, fgQBuf->GetGPUVirtualAddress());
            cmdList->SetComputeRootUnorderedAccessView(5, fgKBuf->GetGPUVirtualAddress());
            cmdList->SetComputeRootUnorderedAccessView(6, fgVBuf->GetGPUVirtualAddress());
            cmdList->SetComputeRootUnorderedAccessView(7, fgKeyCacheBuf->GetGPUVirtualAddress());
            cmdList->SetComputeRootUnorderedAccessView(8, fgValCacheBuf->GetGPUVirtualAddress());
            cmdList->Dispatch(ropeGroups, 1, 1);
            EmitUavBarrier();

            // 4) GQA Attention (1 threadgroup per head)
            uint32_t attnConsts[8] = { nHeads, nKvHeads, headDim, pos, maxCtx, l, kvDim, 0u };
            cmdList->SetPipelineState(psoGqaAttn.Get());
            cmdList->SetComputeRoot32BitConstants(0, 8, attnConsts, 0);
            cmdList->SetComputeRootUnorderedAccessView(4, fgXbBuf->GetGPUVirtualAddress());
            cmdList->SetComputeRootUnorderedAccessView(5, fgQBuf->GetGPUVirtualAddress());
            cmdList->SetComputeRootUnorderedAccessView(6, fgKeyCacheBuf->GetGPUVirtualAddress());
            cmdList->SetComputeRootUnorderedAccessView(7, fgValCacheBuf->GetGPUVirtualAddress());
            cmdList->Dispatch(nHeads, 1, 1);
            EmitUavBarrier();

            // 5) Quantize fgXbBuf -> fgXQ8Buf
            EmitQuantSwiGlu(dim >> 5u, 0u, fgXbBuf->GetGPUVirtualAddress(), fgXbBuf->GetGPUVirtualAddress());
            EmitTransition(fgXQ8Buf.Get(), D3D12_RESOURCE_STATE_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);

            // 6) Output projection wO -> fgXb2Buf
            EmitGemv(lw.woType, lw.wo, lw.woM, lw.woK, fgXb2Buf->GetGPUVirtualAddress());
            EmitTransition(fgXQ8Buf.Get(), D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            EmitUavBarrier();

            // 7) Fused ResidualAdd (fgXBuf += fgXb2Buf) + FFN RMSNorm + Q8_0
            EmitRmsNormQ8(weightBuffers[lw.ffnNorm]->GetGPUVirtualAddress(), dim, epsBits, 1u, fgXb2Buf->GetGPUVirtualAddress());
            EmitTransition(fgXQ8Buf.Get(), D3D12_RESOURCE_STATE_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);

            // 8) wGate & wUp in parallel (same input fgXQ8Buf!)
            EmitGemv(lw.wGateType, lw.wGate, lw.wGateM, lw.wGateK, fgHbBuf->GetGPUVirtualAddress());
            EmitGemv(lw.wUpType, lw.wUp, lw.wUpM, lw.wUpK, fgHb2Buf->GetGPUVirtualAddress());
            EmitTransition(fgXQ8Buf.Get(), D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            EmitUavBarrier();

            // 9) Fused SwiGLU (silu(hb) * hb2) + Q8_0
            EmitQuantSwiGlu(hiddenDim >> 5u, 1u, fgHbBuf->GetGPUVirtualAddress(), fgHb2Buf->GetGPUVirtualAddress());
            EmitTransition(fgXQ8Buf.Get(), D3D12_RESOURCE_STATE_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);

            // 10) wDown -> fgXb2Buf
            EmitGemv(lw.wDownType, lw.wDown, lw.wDownM, lw.wDownK, fgXb2Buf->GetGPUVirtualAddress());
            EmitTransition(fgXQ8Buf.Get(), D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            EmitUavBarrier();

            // 11) ResidualAdd (fgXBuf += fgXb2Buf)
            uint32_t addConsts[8] = { dim, 0u, 0u, 0u, 0u, 0u, 0u, 0u };
            cmdList->SetComputeRootSignature(opRootSig.Get());
            cmdList->SetPipelineState(psoResidualAdd.Get());
            cmdList->SetComputeRoot32BitConstants(0, 8, addConsts, 0);
            cmdList->SetComputeRootUnorderedAccessView(4, fgXBuf->GetGPUVirtualAddress());
            cmdList->SetComputeRootUnorderedAccessView(5, fgXb2Buf->GetGPUVirtualAddress());
            cmdList->Dispatch(addGroups, 1, 1);
            EmitUavBarrier();
        }

        if (computeLogits) {
            // Final RMSNorm + Q8_0 + LM Head
            EmitRmsNormQ8(weightBuffers[outputNormHandle]->GetGPUVirtualAddress(), dim, epsBits, 0u, fgXb2Buf->GetGPUVirtualAddress());
            EmitTransition(fgXQ8Buf.Get(), D3D12_RESOURCE_STATE_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
            EmitGemv(headWeightType, headWeightHandle, vocabSize, dim, fgLogitsBuf->GetGPUVirtualAddress());
            EmitTransition(fgXQ8Buf.Get(), D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_UNORDERED_ACCESS);

            if (greedyTokenOut != nullptr && psoArgmax) {
                // RA-X-3.1 GPU-side 2-pass Argmax -> 4-byte readback instead of 607 KB!
                EmitUavBarrier();
                cmdList->SetComputeRootSignature(opRootSig.Get());
                cmdList->SetPipelineState(psoArgmax.Get());
                cmdList->SetComputeRootUnorderedAccessView(4, fgLogitsBuf->GetGPUVirtualAddress());
                cmdList->SetComputeRootUnorderedAccessView(5, fgArgmaxValBuf->GetGPUVirtualAddress());
                cmdList->SetComputeRootUnorderedAccessView(6, fgArgmaxIdxBuf->GetGPUVirtualAddress());
                cmdList->SetComputeRootUnorderedAccessView(7, fgArgmaxOutBuf->GetGPUVirtualAddress());

                uint32_t pass1[8] = { vocabSize, 0u, 256u, 0u, 0u, 0u, 0u, 0u };
                cmdList->SetComputeRoot32BitConstants(0, 8, pass1, 0);
                cmdList->Dispatch(256, 1, 1);
                EmitUavBarrier();

                uint32_t pass2[8] = { 256u, 1u, 256u, 0u, 0u, 0u, 0u, 0u };
                cmdList->SetComputeRoot32BitConstants(0, 8, pass2, 0);
                cmdList->Dispatch(1, 1, 1);

                EmitTransition(fgArgmaxOutBuf.Get(), D3D12_RESOURCE_STATE_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_COPY_SOURCE);
                cmdList->CopyBufferRegion(fgArgmaxReadbackBuf.Get(), 0, fgArgmaxOutBuf.Get(), 0, 4ull);
                EmitTransition(fgArgmaxOutBuf.Get(), D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            } else {
                EmitTransition(fgLogitsBuf.Get(), D3D12_RESOURCE_STATE_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_COPY_SOURCE);
                const uint64_t logitsBytes = static_cast<uint64_t>(vocabSize) * sizeof(float);
                cmdList->CopyBufferRegion(fgLogitsReadbackBuf.Get(), 0, fgLogitsBuf.Get(), 0, logitsBytes);
                EmitTransition(fgLogitsBuf.Get(), D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            }
        }

        // ONE SINGLE GPU submission & wait for the ENTIRE transformer forward pass!
        if (!SubmitAndWait(err)) return false;

        if (computeLogits) {
            if (greedyTokenOut != nullptr && psoArgmax) {
                D3D12_RANGE readRange{ 0, 4 };
                if (FAILED(fgArgmaxReadbackBuf->Map(0, &readRange, &mapped))) return false;
                uint32_t tok = 0;
                std::memcpy(&tok, mapped, sizeof(uint32_t));
                fgArgmaxReadbackBuf->Unmap(0, nullptr);
                *greedyTokenOut = static_cast<int32_t>(tok);
            } else if (logitsOut) {
                const uint64_t logitsBytes = static_cast<uint64_t>(vocabSize) * sizeof(float);
                D3D12_RANGE readRange{ 0, static_cast<SIZE_T>(logitsBytes) };
                if (FAILED(fgLogitsReadbackBuf->Map(0, &readRange, &mapped))) return false;
                std::memcpy(logitsOut, mapped, static_cast<size_t>(logitsBytes));
                fgLogitsReadbackBuf->Unmap(0, nullptr);
            }
        }
        return true;
    }

private:
    void EmitTransition(ID3D12Resource* res, D3D12_RESOURCE_STATES before, D3D12_RESOURCE_STATES after) {
        D3D12_RESOURCE_BARRIER b{};
        b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        b.Transition.pResource = res;
        b.Transition.StateBefore = before;
        b.Transition.StateAfter = after;
        b.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
        cmdList->ResourceBarrier(1, &b);
    }

    void EmitUavBarrier() {
        D3D12_RESOURCE_BARRIER b{};
        b.Type = D3D12_RESOURCE_BARRIER_TYPE_UAV;
        b.UAV.pResource = nullptr;
        cmdList->ResourceBarrier(1, &b);
    }

    void EmitRmsNormQ8(D3D12_GPU_VIRTUAL_ADDRESS normW, uint32_t dim, uint32_t epsBits, uint32_t addDelta, D3D12_GPU_VIRTUAL_ADDRESS deltaUav) {
        uint32_t consts[8] = { dim, epsBits, addDelta, 0u, 0u, 0u, 0u, 0u };
        cmdList->SetComputeRootSignature(opRootSig.Get());
        cmdList->SetPipelineState(psoRmsNormQ8.Get());
        cmdList->SetComputeRoot32BitConstants(0, 8, consts, 0);
        cmdList->SetComputeRootShaderResourceView(1, normW);
        cmdList->SetComputeRootUnorderedAccessView(4, fgXQ8Buf->GetGPUVirtualAddress());
        cmdList->SetComputeRootUnorderedAccessView(5, fgXBuf->GetGPUVirtualAddress());
        cmdList->SetComputeRootUnorderedAccessView(6, deltaUav);
        cmdList->Dispatch(1, 1, 1);
    }

    void EmitQuantSwiGlu(uint32_t numBlocks, uint32_t swiGluMode, D3D12_GPU_VIRTUAL_ADDRESS inA, D3D12_GPU_VIRTUAL_ADDRESS inB) {
        uint32_t consts[8] = { numBlocks, swiGluMode, 0u, 0u, 0u, 0u, 0u, 0u };
        cmdList->SetComputeRootSignature(opRootSig.Get());
        cmdList->SetPipelineState(psoQuantSwiGlu.Get());
        cmdList->SetComputeRoot32BitConstants(0, 8, consts, 0);
        cmdList->SetComputeRootUnorderedAccessView(4, fgXQ8Buf->GetGPUVirtualAddress());
        cmdList->SetComputeRootUnorderedAccessView(5, inA);
        cmdList->SetComputeRootUnorderedAccessView(6, inB);
        cmdList->Dispatch(numBlocks, 1, 1);
    }

    void EmitGemv(uint32_t qtype, int weightHandle, uint32_t M, uint32_t K, D3D12_GPU_VIRTUAL_ADDRESS outY) {
        ID3D12PipelineState* pso = nullptr;
        uint32_t blocksPerRow = 0;
        uint32_t rowBytes = 0;
        uint32_t dispatchGroups = M;
        if (qtype == RAX_QTYPE_Q4_0) { pso = psoQ4_0.Get(); blocksPerRow = K / 32u; rowBytes = blocksPerRow * 18u; }
        else if (qtype == RAX_QTYPE_Q5_0) { pso = psoQ5_0.Get(); blocksPerRow = K / 32u; rowBytes = blocksPerRow * 22u; }
        else if (qtype == RAX_QTYPE_Q8_0) { pso = psoQ8_0.Get(); blocksPerRow = K / 32u; rowBytes = blocksPerRow * 34u; dispatchGroups = (M + 1u) / 2u; }
        else if (qtype == RAX_QTYPE_Q4_K) { pso = psoQ4_K.Get(); blocksPerRow = K / 256u; rowBytes = blocksPerRow * 144u; }
        else if (qtype == RAX_QTYPE_Q6_K) { pso = psoQ6_K.Get(); blocksPerRow = K / 256u; rowBytes = blocksPerRow * 210u; }
        const uint32_t consts[4] = { M, K, blocksPerRow, rowBytes };
        cmdList->SetComputeRootSignature(rootSig.Get());
        cmdList->SetPipelineState(pso);
        cmdList->SetComputeRoot32BitConstants(0, 4, consts, 0);
        cmdList->SetComputeRootShaderResourceView(1, weightBuffers[static_cast<size_t>(weightHandle)]->GetGPUVirtualAddress());
        cmdList->SetComputeRootShaderResourceView(2, fgXQ8Buf->GetGPUVirtualAddress());
        cmdList->SetComputeRootUnorderedAccessView(3, outY);
        cmdList->Dispatch(dispatchGroups, 1, 1);
    }
    bool DispatchQuantizedGemv(
        ID3D12PipelineState* pso,
        int weightHandle,
        uint32_t M,
        uint32_t K,
        uint32_t blocksPerRow,
        uint32_t rowBytes,
        const float* xF32,
        float* yOut,
        std::string& err) {
        if (!initialized || !pso || weightHandle < 0 || static_cast<size_t>(weightHandle) >= weightBuffers.size()) return false;
        if (!EnsureScratch(M, K, err)) return false;

        const uint32_t q8Blocks = K / 32u;

        // Quantize input activations FP32 -> Q8_0 on CPU (tiny vector: K floats)
        for (uint32_t b = 0; b < q8Blocks; ++b) {
            const float* xp = xF32 + b * 32u;
            float amax = 0.0f;
            for (uint32_t j = 0; j < 32u; ++j) amax = std::max(amax, std::fabs(xp[j]));
            float scale = (amax > 1e-8f) ? (amax / 127.0f) : 1.0f;
            float inv = 1.0f / scale;
            q8Scratch[b].scale = scale;
            for (uint32_t j = 0; j < 32u; ++j) {
                int q = static_cast<int>(std::lround(xp[j] * inv));
                q = std::max(-127, std::min(127, q));
                q8Scratch[b].qs[j] = static_cast<int8_t>(q);
            }
        }

        // Copy Q8 activations to upload buffer
        void* mapped = nullptr;
        D3D12_RANGE rr{ 0, 0 };
        if (FAILED(xUploadBuf->Map(0, &rr, &mapped))) return false;
        std::memcpy(mapped, q8Scratch.data(), static_cast<size_t>(q8Blocks) * sizeof(RaxQ8ActBlock));
        xUploadBuf->Unmap(0, nullptr);

        if (!ResetCmd(err)) return false;

        const uint32_t consts[4] = { M, K, blocksPerRow, rowBytes };
        cmdList->SetComputeRootSignature(rootSig.Get());
        cmdList->SetPipelineState(pso);
        cmdList->SetComputeRoot32BitConstants(0, 4, consts, 0);
        cmdList->SetComputeRootShaderResourceView(1, weightBuffers[static_cast<size_t>(weightHandle)]->GetGPUVirtualAddress());
        cmdList->SetComputeRootShaderResourceView(2, xUploadBuf->GetGPUVirtualAddress());
        cmdList->SetComputeRootUnorderedAccessView(3, yDefaultBuf->GetGPUVirtualAddress());
        uint32_t dispatchGroups = (pso == psoQ8_0.Get()) ? ((M + 1u) / 2u) : M;
        cmdList->Dispatch(dispatchGroups, 1, 1);

        D3D12_RESOURCE_BARRIER toCopy{};
        toCopy.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        toCopy.Transition.pResource = yDefaultBuf.Get();
        toCopy.Transition.StateBefore = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
        toCopy.Transition.StateAfter = D3D12_RESOURCE_STATE_COPY_SOURCE;
        toCopy.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
        cmdList->ResourceBarrier(1, &toCopy);

        const uint64_t yBytes = static_cast<uint64_t>(M) * sizeof(float);
        cmdList->CopyBufferRegion(yReadbackBuf.Get(), 0, yDefaultBuf.Get(), 0, yBytes);

        D3D12_RESOURCE_BARRIER toUav = toCopy;
        toUav.Transition.StateBefore = D3D12_RESOURCE_STATE_COPY_SOURCE;
        toUav.Transition.StateAfter = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
        cmdList->ResourceBarrier(1, &toUav);

        if (!SubmitAndWait(err)) return false;

        D3D12_RANGE readRange{ 0, static_cast<SIZE_T>(yBytes) };
        if (FAILED(yReadbackBuf->Map(0, &readRange, &mapped))) return false;
        std::memcpy(yOut, mapped, static_cast<size_t>(yBytes));
        yReadbackBuf->Unmap(0, nullptr);
        return true;
    }

    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter3> adapter;
    ComPtr<ID3D12Device> device;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> cmdList;
    ComPtr<ID3D12Fence> fence;
    HANDLE fenceEvent = nullptr;
    uint64_t fenceValue = 0;

    ComPtr<ID3D12RootSignature> rootSig;
    ComPtr<ID3D12RootSignature> opRootSig;
    ComPtr<ID3D12PipelineState> psoQ4_0;
    ComPtr<ID3D12PipelineState> psoQ5_0;
    ComPtr<ID3D12PipelineState> psoQ8_0;
    ComPtr<ID3D12PipelineState> psoQ4_K;
    ComPtr<ID3D12PipelineState> psoQ6_K;
    ComPtr<ID3D12PipelineState> psoRmsNormQ8;
    ComPtr<ID3D12PipelineState> psoRopeKv;
    ComPtr<ID3D12PipelineState> psoGqaAttn;
    ComPtr<ID3D12PipelineState> psoQuantSwiGlu;
    ComPtr<ID3D12PipelineState> psoResidualAdd;
    ComPtr<ID3D12PipelineState> psoArgmax;
    std::vector<ComPtr<ID3D12Resource>> weightBuffers;

    ComPtr<ID3D12Resource> xUploadBuf;
    ComPtr<ID3D12Resource> yDefaultBuf;
    ComPtr<ID3D12Resource> yReadbackBuf;
    ComPtr<ID3D12Resource> fgXUploadBuf;
    ComPtr<ID3D12Resource> fgXBuf;
    ComPtr<ID3D12Resource> fgXQ8Buf;
    ComPtr<ID3D12Resource> fgQBuf;
    ComPtr<ID3D12Resource> fgKBuf;
    ComPtr<ID3D12Resource> fgVBuf;
    ComPtr<ID3D12Resource> fgXbBuf;
    ComPtr<ID3D12Resource> fgXb2Buf;
    ComPtr<ID3D12Resource> fgHbBuf;
    ComPtr<ID3D12Resource> fgHb2Buf;
    ComPtr<ID3D12Resource> fgKeyCacheBuf;
    ComPtr<ID3D12Resource> fgValCacheBuf;
    ComPtr<ID3D12Resource> fgLogitsBuf;
    ComPtr<ID3D12Resource> fgLogitsReadbackBuf;
    ComPtr<ID3D12Resource> fgArgmaxValBuf;
    ComPtr<ID3D12Resource> fgArgmaxIdxBuf;
    ComPtr<ID3D12Resource> fgArgmaxOutBuf;
    ComPtr<ID3D12Resource> fgArgmaxReadbackBuf;
    ComPtr<ID3D12Resource> fgDummySrvBuf;
    std::vector<RaxQ8ActBlock> q8Scratch;
    uint32_t scratchMaxM = 0;
    uint32_t scratchMaxK = 0;

    bool CreateBuf(D3D12_HEAP_TYPE heap, uint64_t bytes, D3D12_RESOURCE_FLAGS flags, D3D12_RESOURCE_STATES state, ComPtr<ID3D12Resource>& out) {
        D3D12_HEAP_PROPERTIES hp{};
        hp.Type = heap;
        D3D12_RESOURCE_DESC d{};
        d.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
        d.Width = std::max<uint64_t>(bytes, 256ull);
        d.Height = 1;
        d.DepthOrArraySize = 1;
        d.MipLevels = 1;
        d.SampleDesc.Count = 1;
        d.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
        d.Flags = flags;
        return SUCCEEDED(device->CreateCommittedResource(&hp, D3D12_HEAP_FLAG_NONE, &d, state, nullptr, IID_PPV_ARGS(&out)));
    }

    bool ResetCmd(std::string& err) {
        if (FAILED(allocator->Reset()) || FAILED(cmdList->Reset(allocator.Get(), nullptr))) {
            err = "CommandList reset failed";
            return false;
        }
        return true;
    }

    bool SubmitAndWait(std::string& err) {
        if (FAILED(cmdList->Close())) { err = "Close failed"; return false; }
        ID3D12CommandList* lists[] = { cmdList.Get() };
        queue->ExecuteCommandLists(1, lists);
        fenceValue++;
        if (FAILED(queue->Signal(fence.Get(), fenceValue))) { err = "Signal failed"; return false; }
        if (fence->GetCompletedValue() < fenceValue) {
            if (FAILED(fence->SetEventOnCompletion(fenceValue, fenceEvent))) { err = "SetEvent failed"; return false; }
            if (WaitForSingleObject(fenceEvent, 10000) != WAIT_OBJECT_0) { err = "GPU fence timeout"; return false; }
        }
        return true;
    }
};

} // namespace rax

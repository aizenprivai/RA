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

namespace rax {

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
        psoQ4_0.Reset();
        psoQ5_0.Reset();
        psoQ8_0.Reset();
        psoQ4_K.Reset();
        psoQ6_K.Reset();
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

private:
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
        cmdList->Dispatch(M, 1, 1);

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
    ComPtr<ID3D12PipelineState> psoQ4_0;
    ComPtr<ID3D12PipelineState> psoQ5_0;
    ComPtr<ID3D12PipelineState> psoQ8_0;
    ComPtr<ID3D12PipelineState> psoQ4_K;
    ComPtr<ID3D12PipelineState> psoQ6_K;
    std::vector<ComPtr<ID3D12Resource>> weightBuffers;

    ComPtr<ID3D12Resource> xUploadBuf;
    ComPtr<ID3D12Resource> yDefaultBuf;
    ComPtr<ID3D12Resource> yReadbackBuf;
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

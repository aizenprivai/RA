// RA-X-0 — Xbox Series S / Windows 11 D3D12 Compute Capability & Quantized GEMV Probe
//
// Strictly uses UWP-AppContainer-safe Direct3D 12 + DXGI 1.6 APIs (no Vulkan, no JIT, no desktop-only Win32).
// Exports C-ABI functions (`rax_probe_run_json`, `rax_probe_free_string`) for UWP P/Invoke,
// and compiles as a standalone CLI benchmark tool when `RAX_PROBE_CLI` is defined.

#define NOMINMAX
#include <windows.h>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <wrl/client.h>

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <iomanip>
#include <sstream>
#include <string>
#include <vector>

#include "../generated/rax_probe_stream_dxil.h"
#include "../generated/rax_probe_q4_gemv_sm60_dxil.h"
#include "../generated/rax_probe_q4_gemv_sm64_dxil.h"
#include "../generated/rax_probe_q4k_gemv_sm64_dxil.h"
#include "../generated/rax_probe_rmsnorm_mul_dxil.h"
#include "../generated/rax_probe_swiglu_dxil.h"

using Microsoft::WRL::ComPtr;

namespace {

static std::string EscapeJson(const std::string& input) {
    std::string out;
    out.reserve(input.size() + 8);
    for (unsigned char c : input) {
        switch (c) {
            case '\"': out += "\\\""; break;
            case '\\': out += "\\\\"; break;
            case '\b': out += "\\b"; break;
            case '\f': out += "\\f"; break;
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

static std::string WideToUtf8(const wchar_t* wide) {
    if (!wide || !*wide) return std::string();
    int len = WideCharToMultiByte(CP_UTF8, 0, wide, -1, nullptr, 0, nullptr, nullptr);
    if (len <= 1) return std::string();
    std::string res(static_cast<size_t>(len - 1), '\0');
    WideCharToMultiByte(CP_UTF8, 0, wide, -1, &res[0], len, nullptr, nullptr);
    return res;
}

static std::string HrToHex(HRESULT hr) {
    char buf[16];
    std::snprintf(buf, sizeof(buf), "0x%08lX", static_cast<unsigned long>(hr));
    return std::string(buf);
}

static std::string FeatureLevelToString(D3D_FEATURE_LEVEL fl) {
    unsigned v = static_cast<unsigned>(fl);
    if (v == 0) return "unknown";
    char buf[16];
    std::snprintf(buf, sizeof(buf), "%u.%u", (v >> 12) & 0xFu, (v >> 8) & 0xFu);
    return std::string(buf);
}

static const char* RootSigVersionToString(D3D_ROOT_SIGNATURE_VERSION v) {
    switch (v) {
        case D3D_ROOT_SIGNATURE_VERSION_1_1: return "1.1";
        case D3D_ROOT_SIGNATURE_VERSION_1_0: return "1.0";
        default: return "unknown";
    }
}

static const char* ShaderModelToString(D3D_SHADER_MODEL sm) {
    switch (sm) {
        case D3D_SHADER_MODEL_6_9: return "6.9";
        case D3D_SHADER_MODEL_6_8: return "6.8";
        case D3D_SHADER_MODEL_6_7: return "6.7";
        case D3D_SHADER_MODEL_6_6: return "6.6";
        case D3D_SHADER_MODEL_6_5: return "6.5";
        case D3D_SHADER_MODEL_6_4: return "6.4";
        case D3D_SHADER_MODEL_6_3: return "6.3";
        case D3D_SHADER_MODEL_6_2: return "6.2";
        case D3D_SHADER_MODEL_6_1: return "6.1";
        case D3D_SHADER_MODEL_6_0: return "6.0";
        default: return "5.1";
    }
}

static D3D_SHADER_MODEL QueryHighestShaderModel(ID3D12Device* dev) {
    const D3D_SHADER_MODEL candidates[] = {
        D3D_SHADER_MODEL_6_9,
        D3D_SHADER_MODEL_6_8,
        D3D_SHADER_MODEL_6_7,
        D3D_SHADER_MODEL_6_6,
        D3D_SHADER_MODEL_6_5,
        D3D_SHADER_MODEL_6_4,
        D3D_SHADER_MODEL_6_3,
        D3D_SHADER_MODEL_6_2,
        D3D_SHADER_MODEL_6_1,
        D3D_SHADER_MODEL_6_0,
    };
    for (D3D_SHADER_MODEL candidate : candidates) {
        D3D12_FEATURE_DATA_SHADER_MODEL data{};
        data.HighestShaderModel = candidate;
        if (SUCCEEDED(dev->CheckFeatureSupport(D3D12_FEATURE_SHADER_MODEL, &data, sizeof(data)))) {
            return data.HighestShaderModel;
        }
    }
    return D3D_SHADER_MODEL_5_1;
}

static double NowSeconds() {
    static LARGE_INTEGER freq = []() {
        LARGE_INTEGER f{};
        QueryPerformanceFrequency(&f);
        return f;
    }();
    LARGE_INTEGER now{};
    QueryPerformanceCounter(&now);
    return static_cast<double>(now.QuadPart) / static_cast<double>(freq.QuadPart);
}

struct D3D12Context {
    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter3> adapter;
    ComPtr<ID3D12Device> device;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> cmdList;
    ComPtr<ID3D12Fence> fence;
    HANDLE fenceEvent = nullptr;
    uint64_t fenceValue = 0;

    ~D3D12Context() {
        if (fenceEvent) {
            CloseHandle(fenceEvent);
            fenceEvent = nullptr;
        }
    }

    bool SubmitAndWait(std::string& err) {
        HRESULT hr = cmdList->Close();
        if (FAILED(hr)) {
            err = "CommandList::Close failed";
            return false;
        }
        ID3D12CommandList* lists[] = { cmdList.Get() };
        queue->ExecuteCommandLists(1, lists);
        fenceValue++;
        hr = queue->Signal(fence.Get(), fenceValue);
        if (FAILED(hr)) {
            err = "CommandQueue::Signal failed";
            return false;
        }
        if (fence->GetCompletedValue() < fenceValue) {
            hr = fence->SetEventOnCompletion(fenceValue, fenceEvent);
            if (FAILED(hr)) {
                err = "Fence::SetEventOnCompletion failed";
                return false;
            }
            DWORD waitRes = WaitForSingleObject(fenceEvent, 10000);
            if (waitRes != WAIT_OBJECT_0) {
                err = "GPU fence wait timed out";
                return false;
            }
        }
        return true;
    }

    bool ResetList(std::string& err) {
        HRESULT hr = allocator->Reset();
        if (FAILED(hr)) {
            err = "CommandAllocator::Reset failed";
            return false;
        }
        hr = cmdList->Reset(allocator.Get(), nullptr);
        if (FAILED(hr)) {
            err = "CommandList::Reset failed";
            return false;
        }
        return true;
    }
};

static bool CreateBuffer(
    ID3D12Device* dev,
    D3D12_HEAP_TYPE heapType,
    uint64_t sizeBytes,
    D3D12_RESOURCE_FLAGS flags,
    D3D12_RESOURCE_STATES initialState,
    ComPtr<ID3D12Resource>& outRes) {
    D3D12_HEAP_PROPERTIES hp{};
    hp.Type = heapType;

    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
    desc.Width = sizeBytes;
    desc.Height = 1;
    desc.DepthOrArraySize = 1;
    desc.MipLevels = 1;
    desc.SampleDesc.Count = 1;
    desc.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
    desc.Flags = flags;

    HRESULT hr = dev->CreateCommittedResource(
        &hp, D3D12_HEAP_FLAG_NONE, &desc, initialState, nullptr, IID_PPV_ARGS(&outRes));
    return SUCCEEDED(hr);
}

static bool CreateComputePipeline(
    ID3D12Device* dev,
    const D3D12_ROOT_PARAMETER* params,
    UINT numParams,
    const void* dxilBytes,
    size_t dxilSize,
    ComPtr<ID3D12RootSignature>& outSig,
    ComPtr<ID3D12PipelineState>& outPso,
    std::string& err) {
    D3D12_ROOT_SIGNATURE_DESC sigDesc{};
    sigDesc.NumParameters = numParams;
    sigDesc.pParameters = params;
    sigDesc.Flags = D3D12_ROOT_SIGNATURE_FLAG_NONE;

    ComPtr<ID3DBlob> sigBlob;
    ComPtr<ID3DBlob> errBlob;
    HRESULT hr = D3D12SerializeRootSignature(&sigDesc, D3D_ROOT_SIGNATURE_VERSION_1, &sigBlob, &errBlob);
    if (FAILED(hr)) {
        err = "D3D12SerializeRootSignature failed";
        return false;
    }
    hr = dev->CreateRootSignature(0, sigBlob->GetBufferPointer(), sigBlob->GetBufferSize(), IID_PPV_ARGS(&outSig));
    if (FAILED(hr)) {
        err = "CreateRootSignature failed";
        return false;
    }

    D3D12_COMPUTE_PIPELINE_STATE_DESC psoDesc{};
    psoDesc.pRootSignature = outSig.Get();
    psoDesc.CS.pShaderBytecode = dxilBytes;
    psoDesc.CS.BytecodeLength = dxilSize;

    hr = dev->CreateComputePipelineState(&psoDesc, IID_PPV_ARGS(&outPso));
    if (FAILED(hr)) {
        err = "CreateComputePipelineState failed";
        return false;
    }
    return true;
}

static bool UploadToDefaultBuffer(
    D3D12Context& ctx,
    ID3D12Resource* dstDefault,
    const void* srcData,
    uint64_t sizeBytes,
    D3D12_RESOURCE_STATES afterState,
    std::string& err) {
    ComPtr<ID3D12Resource> staging;
    if (!CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_UPLOAD, sizeBytes, D3D12_RESOURCE_FLAG_NONE,
                      D3D12_RESOURCE_STATE_GENERIC_READ, staging)) {
        err = "Failed to allocate upload staging buffer";
        return false;
    }
    void* mapped = nullptr;
    D3D12_RANGE readRange{ 0, 0 };
    if (FAILED(staging->Map(0, &readRange, &mapped))) {
        err = "Failed to map upload staging buffer";
        return false;
    }
    std::memcpy(mapped, srcData, static_cast<size_t>(sizeBytes));
    staging->Unmap(0, nullptr);

    if (!ctx.ResetList(err)) return false;
    ctx.cmdList->CopyBufferRegion(dstDefault, 0, staging.Get(), 0, sizeBytes);

    D3D12_RESOURCE_BARRIER barrier{};
    barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
    barrier.Transition.pResource = dstDefault;
    barrier.Transition.StateBefore = D3D12_RESOURCE_STATE_COPY_DEST;
    barrier.Transition.StateAfter = afterState;
    barrier.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
    ctx.cmdList->ResourceBarrier(1, &barrier);

    return ctx.SubmitAndWait(err);
}

// Q4_0 block (20 bytes / 32 weights)
#pragma pack(push, 1)
struct Q4Block {
    float scale;
    uint8_t qs[16];
};
struct Q4KSubBlock {
    float scale;
    float minVal;
    uint8_t qs[16];
};
struct Q8Block {
    float scale;
    int8_t qs[32];
};
#pragma pack(pop)

static_assert(sizeof(Q4Block) == 20, "Q4Block must be 20 bytes");
static_assert(sizeof(Q4KSubBlock) == 24, "Q4KSubBlock must be 24 bytes");
static_assert(sizeof(Q8Block) == 36, "Q8Block must be 36 bytes");

static std::string RunProbeJsonInternal() {
    std::string err;
    D3D12Context ctx;

    HRESULT factoryHr = CreateDXGIFactory1(IID_PPV_ARGS(&ctx.factory));
    if (FAILED(factoryHr)) {
        return "{\"ok\":false,\"dxgi_factory_hr\":\"" + HrToHex(factoryHr) +
               "\",\"error\":\"CreateDXGIFactory1 failed (" + HrToHex(factoryHr) + ")\"}";
    }

    struct AdapterDiag {
        UINT index = 0;
        std::string description;
        UINT vendorId = 0;
        UINT deviceId = 0;
        UINT flags = 0;
        bool isSoftware = false;
        uint64_t dedicatedVideoMb = 0;
        uint64_t sharedSystemMb = 0;
        HRESULT fl12_0Hr = E_NOTIMPL;
        HRESULT fl11_1Hr = E_NOTIMPL;
        HRESULT fl11_0Hr = E_NOTIMPL;
    };
    std::vector<AdapterDiag> adapterDiags;

    auto buildDiagJson = [&](HRESULT defaultFl11Hr, HRESULT devCreateHr, D3D_FEATURE_LEVEL createdFl) -> std::string {
        std::ostringstream d;
        d << "\"dxgi_factory_hr\":\"" << HrToHex(factoryHr) << "\","
          << "\"adapter_count\":" << adapterDiags.size() << ","
          << "\"adapters\":[";
        for (size_t i = 0; i < adapterDiags.size(); ++i) {
            const auto& a = adapterDiags[i];
            if (i > 0) d << ",";
            d << "{"
              << "\"index\":" << a.index << ","
              << "\"description\":\"" << EscapeJson(a.description) << "\","
              << "\"vendor_id\":" << a.vendorId << ","
              << "\"device_id\":" << a.deviceId << ","
              << "\"flags\":" << a.flags << ","
              << "\"is_software\":" << (a.isSoftware ? "true" : "false") << ","
              << "\"dedicated_video_mb\":" << a.dedicatedVideoMb << ","
              << "\"shared_system_mb\":" << a.sharedSystemMb << ","
              << "\"fl12_0_hr\":\"" << HrToHex(a.fl12_0Hr) << "\","
              << "\"fl11_1_hr\":\"" << HrToHex(a.fl11_1Hr) << "\","
              << "\"fl11_0_hr\":\"" << HrToHex(a.fl11_0Hr) << "\""
              << "}";
        }
        d << "],"
          << "\"default_adapter_fl11_0_hr\":\"" << HrToHex(defaultFl11Hr) << "\","
          << "\"device_create_hr\":\"" << HrToHex(devCreateHr) << "\","
          << "\"created_feature_level\":\"" << FeatureLevelToString(createdFl) << "\"";
        return d.str();
    };

    ComPtr<IDXGIAdapter1> chosenAdapter;
    DXGI_ADAPTER_DESC1 chosenDesc{};
    D3D_FEATURE_LEVEL createdFl = static_cast<D3D_FEATURE_LEVEL>(0);
    HRESULT devCreateHr = E_FAIL;
    HRESULT defaultFl11Hr = E_NOTIMPL;

    for (UINT i = 0; ; ++i) {
        ComPtr<IDXGIAdapter1> cand;
        if (ctx.factory->EnumAdapters1(i, &cand) == DXGI_ERROR_NOT_FOUND) break;
        DXGI_ADAPTER_DESC1 desc{};
        cand->GetDesc1(&desc);

        AdapterDiag diag;
        diag.index = i;
        diag.description = WideToUtf8(desc.Description);
        diag.vendorId = desc.VendorId;
        diag.deviceId = desc.DeviceId;
        diag.flags = desc.Flags;
        diag.isSoftware = (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0;
        diag.dedicatedVideoMb = desc.DedicatedVideoMemory / (1024ull * 1024ull);
        diag.sharedSystemMb = desc.SharedSystemMemory / (1024ull * 1024ull);

        if (!diag.isSoftware) {
            diag.fl12_0Hr = D3D12CreateDevice(cand.Get(), D3D_FEATURE_LEVEL_12_0, _uuidof(ID3D12Device), nullptr);
            diag.fl11_1Hr = D3D12CreateDevice(cand.Get(), D3D_FEATURE_LEVEL_11_1, _uuidof(ID3D12Device), nullptr);
            diag.fl11_0Hr = D3D12CreateDevice(cand.Get(), D3D_FEATURE_LEVEL_11_0, _uuidof(ID3D12Device), nullptr);

            if (!ctx.device) {
                const D3D_FEATURE_LEVEL tryLevels[] = {
                    D3D_FEATURE_LEVEL_12_0,
                    D3D_FEATURE_LEVEL_11_1,
                    D3D_FEATURE_LEVEL_11_0
                };
                for (D3D_FEATURE_LEVEL fl : tryLevels) {
                    HRESULT tryHr = D3D12CreateDevice(cand.Get(), fl, IID_PPV_ARGS(&ctx.device));
                    devCreateHr = tryHr;
                    if (SUCCEEDED(tryHr)) {
                        chosenAdapter = cand;
                        chosenDesc = desc;
                        createdFl = fl;
                        break;
                    }
                    ctx.device.Reset();
                }
            }
        }
        adapterDiags.push_back(std::move(diag));
    }

    // Xbox UWP fallback: try default adapter (nullptr) with FL 11_0 if EnumAdapters1 loop did not yield a device
    if (!ctx.device) {
        defaultFl11Hr = D3D12CreateDevice(nullptr, D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&ctx.device));
        devCreateHr = defaultFl11Hr;
        if (SUCCEEDED(defaultFl11Hr) && ctx.device) {
            createdFl = D3D_FEATURE_LEVEL_11_0;
            LUID luid = ctx.device->GetAdapterLuid();
            if (SUCCEEDED(ctx.factory->EnumAdapterByLuid(luid, IID_PPV_ARGS(&chosenAdapter))) && chosenAdapter) {
                chosenAdapter->GetDesc1(&chosenDesc);
            }
        }
    }

    if (!ctx.device) {
        return "{\"ok\":false," + buildDiagJson(defaultFl11Hr, devCreateHr, createdFl) +
               ",\"error\":\"No hardware D3D12 adapter created (hr=" + HrToHex(devCreateHr) + ")\"}";
    }
    if (chosenAdapter) {
        chosenAdapter.As(&ctx.adapter);
    }

    D3D12_COMMAND_QUEUE_DESC qd{};
    qd.Type = D3D12_COMMAND_LIST_TYPE_COMPUTE;
    HRESULT hr = ctx.device->CreateCommandQueue(&qd, IID_PPV_ARGS(&ctx.queue));
    if (FAILED(hr)) {
        qd.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
        hr = ctx.device->CreateCommandQueue(&qd, IID_PPV_ARGS(&ctx.queue));
        if (FAILED(hr)) {
            return "{\"ok\":false," + buildDiagJson(defaultFl11Hr, devCreateHr, createdFl) +
                   ",\"error\":\"CreateCommandQueue failed (" + HrToHex(hr) + ")\"}";
        }
    }
    const bool dedicatedComputeQueue = (qd.Type == D3D12_COMMAND_LIST_TYPE_COMPUTE);

    hr = ctx.device->CreateCommandAllocator(qd.Type, IID_PPV_ARGS(&ctx.allocator));
    if (FAILED(hr)) return "{\"ok\":false," + buildDiagJson(defaultFl11Hr, devCreateHr, createdFl) + ",\"error\":\"CreateCommandAllocator failed (" + HrToHex(hr) + ")\"}";

    hr = ctx.device->CreateCommandList(0, qd.Type, ctx.allocator.Get(), nullptr, IID_PPV_ARGS(&ctx.cmdList));
    if (FAILED(hr)) return "{\"ok\":false," + buildDiagJson(defaultFl11Hr, devCreateHr, createdFl) + ",\"error\":\"CreateCommandList failed (" + HrToHex(hr) + ")\"}";
    ctx.cmdList->Close();

    hr = ctx.device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&ctx.fence));
    if (FAILED(hr)) return "{\"ok\":false," + buildDiagJson(defaultFl11Hr, devCreateHr, createdFl) + ",\"error\":\"CreateFence failed (" + HrToHex(hr) + ")\"}";

    ctx.fenceEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    if (!ctx.fenceEvent) return "{\"ok\":false," + buildDiagJson(defaultFl11Hr, devCreateHr, createdFl) + ",\"error\":\"CreateEventW failed\"}";

    // Query capabilities
    const D3D_FEATURE_LEVEL flCandidates[] = {
        D3D_FEATURE_LEVEL_12_2,
        D3D_FEATURE_LEVEL_12_1,
        D3D_FEATURE_LEVEL_12_0,
        D3D_FEATURE_LEVEL_11_1,
        D3D_FEATURE_LEVEL_11_0
    };
    D3D12_FEATURE_DATA_FEATURE_LEVELS flData{};
    flData.NumFeatureLevels = static_cast<UINT>(sizeof(flCandidates) / sizeof(flCandidates[0]));
    flData.pFeatureLevelsRequested = flCandidates;
    D3D_FEATURE_LEVEL maxFeatureLevel = createdFl;
    if (SUCCEEDED(ctx.device->CheckFeatureSupport(D3D12_FEATURE_FEATURE_LEVELS, &flData, sizeof(flData)))) {
        maxFeatureLevel = flData.MaxSupportedFeatureLevel;
    }

    D3D12_FEATURE_DATA_ROOT_SIGNATURE rsData{};
    rsData.HighestVersion = D3D_ROOT_SIGNATURE_VERSION_1_1;
    if (FAILED(ctx.device->CheckFeatureSupport(D3D12_FEATURE_ROOT_SIGNATURE, &rsData, sizeof(rsData)))) {
        rsData.HighestVersion = D3D_ROOT_SIGNATURE_VERSION_1_0;
    }

    D3D12_FEATURE_DATA_D3D12_OPTIONS opts0{};
    ctx.device->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS, &opts0, sizeof(opts0));

    D3D_SHADER_MODEL highestSm = QueryHighestShaderModel(ctx.device.Get());
    bool supportsDp4a = (highestSm >= D3D_SHADER_MODEL_6_4);

    D3D12_FEATURE_DATA_ARCHITECTURE1 arch{};
    arch.NodeIndex = 0;
    ctx.device->CheckFeatureSupport(D3D12_FEATURE_ARCHITECTURE1, &arch, sizeof(arch));

    D3D12_FEATURE_DATA_D3D12_OPTIONS1 opts1{};
    ctx.device->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS1, &opts1, sizeof(opts1));

    D3D12_FEATURE_DATA_D3D12_OPTIONS4 opts4{};
    ctx.device->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS4, &opts4, sizeof(opts4));

    DXGI_QUERY_VIDEO_MEMORY_INFO vmem{};
    if (ctx.adapter) {
        ctx.adapter->QueryVideoMemoryInfo(0, DXGI_MEMORY_SEGMENT_GROUP_LOCAL, &vmem);
    }

    // 1. Round-trip submission latency probe (50 empty compute submits)
    std::vector<double> rtSamplesUs;
    rtSamplesUs.reserve(50);
    for (int i = 0; i < 55; ++i) {
        if (!ctx.ResetList(err)) break;
        double t0 = NowSeconds();
        if (!ctx.SubmitAndWait(err)) break;
        double t1 = NowSeconds();
        if (i >= 5) {
            rtSamplesUs.push_back((t1 - t0) * 1e6);
        }
    }
    double rtMedianUs = 0.0;
    double rtP90Us = 0.0;
    if (!rtSamplesUs.empty()) {
        std::sort(rtSamplesUs.begin(), rtSamplesUs.end());
        rtMedianUs = rtSamplesUs[rtSamplesUs.size() / 2];
        rtP90Us = rtSamplesUs[(rtSamplesUs.size() * 9) / 10];
    }

    // 2. Heap read bandwidth probe (32 MB buffer: DEFAULT vs UPLOAD)
    double defaultBwGbs = 0.0;
    double uploadBwGbs = 0.0;
    {
        const uint64_t bwBytes = 32ull * 1024ull * 1024ull;
        const uint32_t numVec4 = static_cast<uint32_t>(bwBytes / 16ull);
        const uint32_t numGroups = 512;
        const uint32_t totalThreads = numGroups * 256;

        D3D12_ROOT_PARAMETER params[3]{};
        params[0].ParameterType = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
        params[0].Constants.ShaderRegister = 0;
        params[0].Constants.Num32BitValues = 4;
        params[1].ParameterType = D3D12_ROOT_PARAMETER_TYPE_SRV;
        params[1].Descriptor.ShaderRegister = 0;
        params[2].ParameterType = D3D12_ROOT_PARAMETER_TYPE_UAV;
        params[2].Descriptor.ShaderRegister = 0;

        ComPtr<ID3D12RootSignature> sig;
        ComPtr<ID3D12PipelineState> pso;
        if (CreateComputePipeline(ctx.device.Get(), params, 3, g_rax_probe_stream_dxil, sizeof(g_rax_probe_stream_dxil), sig, pso, err)) {
            ComPtr<ID3D12Resource> defaultBuf, uploadBuf, outBuf;
            bool ok = CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_DEFAULT, bwBytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, defaultBuf)
                   && CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_UPLOAD, bwBytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_GENERIC_READ, uploadBuf)
                   && CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_DEFAULT, 1024, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, outBuf);
            if (ok) {
                // Initialize uploadBuf and copy once to defaultBuf
                void* p = nullptr;
                D3D12_RANGE rr{ 0, 0 };
                if (SUCCEEDED(uploadBuf->Map(0, &rr, &p))) {
                    std::memset(p, 0x5A, static_cast<size_t>(bwBytes));
                    uploadBuf->Unmap(0, nullptr);
                }
                if (ctx.ResetList(err)) {
                    ctx.cmdList->CopyBufferRegion(defaultBuf.Get(), 0, uploadBuf.Get(), 0, bwBytes);
                    D3D12_RESOURCE_BARRIER b{};
                    b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
                    b.Transition.pResource = defaultBuf.Get();
                    b.Transition.StateBefore = D3D12_RESOURCE_STATE_COPY_DEST;
                    b.Transition.StateAfter = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
                    b.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
                    ctx.cmdList->ResourceBarrier(1, &b);
                    ctx.SubmitAndWait(err);
                }

                auto benchHeap = [&](ID3D12Resource* srcBuf) -> double {
                    const uint32_t consts[4] = { numVec4, totalThreads, 0, 0 };
                    const int warmup = 2;
                    const int iters = 10;
                    for (int w = 0; w < warmup; ++w) {
                        if (!ctx.ResetList(err)) return 0.0;
                        ctx.cmdList->SetComputeRootSignature(sig.Get());
                        ctx.cmdList->SetPipelineState(pso.Get());
                        ctx.cmdList->SetComputeRoot32BitConstants(0, 4, consts, 0);
                        ctx.cmdList->SetComputeRootShaderResourceView(1, srcBuf->GetGPUVirtualAddress());
                        ctx.cmdList->SetComputeRootUnorderedAccessView(2, outBuf->GetGPUVirtualAddress());
                        ctx.cmdList->Dispatch(numGroups, 1, 1);
                        if (!ctx.SubmitAndWait(err)) return 0.0;
                    }
                    double bestSec = 1e9;
                    for (int it = 0; it < iters; ++it) {
                        if (!ctx.ResetList(err)) return 0.0;
                        ctx.cmdList->SetComputeRootSignature(sig.Get());
                        ctx.cmdList->SetPipelineState(pso.Get());
                        ctx.cmdList->SetComputeRoot32BitConstants(0, 4, consts, 0);
                        ctx.cmdList->SetComputeRootShaderResourceView(1, srcBuf->GetGPUVirtualAddress());
                        ctx.cmdList->SetComputeRootUnorderedAccessView(2, outBuf->GetGPUVirtualAddress());
                        ctx.cmdList->Dispatch(numGroups, 1, 1);
                        double t0 = NowSeconds();
                        if (!ctx.SubmitAndWait(err)) return 0.0;
                        double dt = NowSeconds() - t0;
                        if (dt < bestSec) bestSec = dt;
                    }
                    return (bestSec > 0.0) ? (static_cast<double>(bwBytes) / (bestSec * 1e9)) : 0.0;
                };

                defaultBwGbs = benchHeap(defaultBuf.Get());
                uploadBwGbs = benchHeap(uploadBuf.Get());
            }
        }
    }

    // 3. Q4_0 Quantized GEMV Benchmark (M = 4096, K = 4096) — CPU reference vs GPU SM6.0 & SM6.4 DP4A
    const uint32_t M = 4096;
    const uint32_t K = 4096;
    const uint32_t blocksPerRow = K / 32;
    const uint32_t rowBytes = blocksPerRow * sizeof(Q4Block);
    const uint64_t weightBytes = static_cast<uint64_t>(M) * rowBytes;

    std::vector<Q4Block> weights(static_cast<size_t>(M) * blocksPerRow);
    std::vector<float> inputF32(K);
    std::vector<Q8Block> inputQ8(blocksPerRow);

    // Deterministic synthetic weights and activations
    uint32_t rng = 0x13579BDFu;
    auto nextRand = [&]() -> uint32_t {
        rng ^= rng << 13;
        rng ^= rng >> 17;
        rng ^= rng << 5;
        return rng;
    };
    for (uint32_t i = 0; i < K; ++i) {
        inputF32[i] = (static_cast<float>(nextRand() & 0xFF) / 127.5f) - 1.0f;
    }
    for (uint32_t b = 0; b < blocksPerRow; ++b) {
        float maxAbs = 0.0f;
        for (uint32_t j = 0; j < 32; ++j) {
            maxAbs = std::max(maxAbs, std::fabs(inputF32[b * 32 + j]));
        }
        float scale = (maxAbs > 1e-6f) ? (maxAbs / 127.0f) : 1.0f;
        inputQ8[b].scale = scale;
        float invScale = 1.0f / scale;
        for (uint32_t j = 0; j < 32; ++j) {
            int q = static_cast<int>(std::lround(inputF32[b * 32 + j] * invScale));
            q = std::max(-127, std::min(127, q));
            inputQ8[b].qs[j] = static_cast<int8_t>(q);
        }
    }
    for (size_t i = 0; i < weights.size(); ++i) {
        weights[i].scale = 0.02f + 0.01f * static_cast<float>(nextRand() & 7u);
        for (int j = 0; j < 16; ++j) {
            weights[i].qs[j] = static_cast<uint8_t>(nextRand() & 0xFFu);
        }
    }

    // CPU reference Q4_0 x FP32 (single-threaded deterministic baseline)
    std::vector<float> cpuRef(M, 0.0f);
    double cpuSec = 0.0;
    {
        double t0 = NowSeconds();
        for (uint32_t row = 0; row < M; ++row) {
            float sum = 0.0f;
            const Q4Block* rowPtr = &weights[static_cast<size_t>(row) * blocksPerRow];
            for (uint32_t b = 0; b < blocksPerRow; ++b) {
                const Q4Block& blk = rowPtr[b];
                float bsum = 0.0f;
                const float* xp = &inputF32[b * 32];
                for (uint32_t j = 0; j < 16; ++j) {
                    int q0 = static_cast<int>(blk.qs[j] & 0x0Fu) - 8;
                    int q1 = static_cast<int>((blk.qs[j] >> 4) & 0x0Fu) - 8;
                    bsum += static_cast<float>(q0) * xp[j * 2] + static_cast<float>(q1) * xp[j * 2 + 1];
                }
                sum += blk.scale * bsum;
            }
            cpuRef[row] = sum;
        }
        cpuSec = NowSeconds() - t0;
    }
    double cpuQ4BwGbs = (cpuSec > 0.0) ? (static_cast<double>(weightBytes) / (cpuSec * 1e9)) : 0.0;

    // CPU reference Q4_0 x Q8_0 (for DP4A SM6.4 exact parity)
    std::vector<float> cpuRefQ8(M, 0.0f);
    for (uint32_t row = 0; row < M; ++row) {
        float sum = 0.0f;
        const Q4Block* rowPtr = &weights[static_cast<size_t>(row) * blocksPerRow];
        for (uint32_t b = 0; b < blocksPerRow; ++b) {
            const Q4Block& wBlk = rowPtr[b];
            const Q8Block& xBlk = inputQ8[b];
            int acc = 0;
            for (uint32_t j = 0; j < 16; ++j) {
                int q0 = static_cast<int>(wBlk.qs[j] & 0x0Fu) - 8;
                int q1 = static_cast<int>((wBlk.qs[j] >> 4) & 0x0Fu) - 8;
                acc += q0 * static_cast<int>(xBlk.qs[j * 2]) + q1 * static_cast<int>(xBlk.qs[j * 2 + 1]);
            }
            sum += (wBlk.scale * xBlk.scale) * static_cast<float>(acc);
        }
        cpuRefQ8[row] = sum;
    }

    double gpuQ4BwGbs = 0.0;
    double gpuQ4Gflops = 0.0;
    double gpuQ4MaxErr = 0.0;
    bool gpuQ4ParityOk = false;
    std::string gpuQ4KernelUsed = "none";

    {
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

        const bool useDp4a = supportsDp4a;
        const void* dxilPtr = useDp4a ? static_cast<const void*>(g_rax_probe_q4_gemv_sm64_dxil)
                                      : static_cast<const void*>(g_rax_probe_q4_gemv_sm60_dxil);
        const size_t dxilLen = useDp4a ? sizeof(g_rax_probe_q4_gemv_sm64_dxil)
                                       : sizeof(g_rax_probe_q4_gemv_sm60_dxil);

        ComPtr<ID3D12RootSignature> sig;
        ComPtr<ID3D12PipelineState> pso;
        bool psoOk = CreateComputePipeline(ctx.device.Get(), params, 4, dxilPtr, dxilLen, sig, pso, err);
        bool actualDp4a = useDp4a;
        if (!psoOk && useDp4a) {
            actualDp4a = false;
            psoOk = CreateComputePipeline(ctx.device.Get(), params, 4, g_rax_probe_q4_gemv_sm60_dxil, sizeof(g_rax_probe_q4_gemv_sm60_dxil), sig, pso, err);
        }

        if (psoOk) {
            gpuQ4KernelUsed = actualDp4a ? "cs_6_4_dp4a_q4_q8" : "cs_6_0_q4_f32";
            const uint64_t xBytes = actualDp4a ? (blocksPerRow * sizeof(Q8Block)) : (K * sizeof(float));
            const uint64_t yBytes = M * sizeof(float);

            ComPtr<ID3D12Resource> wBuf, xBuf, yBuf, yReadback;
            bool allocOk = CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_DEFAULT, weightBytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, wBuf)
                        && CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_DEFAULT, xBytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, xBuf)
                        && CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_DEFAULT, yBytes, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, yBuf)
                        && CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_READBACK, yBytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, yReadback);

            if (allocOk
                && UploadToDefaultBuffer(ctx, wBuf.Get(), weights.data(), weightBytes, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, err)
                && UploadToDefaultBuffer(ctx, xBuf.Get(), actualDp4a ? static_cast<const void*>(inputQ8.data()) : static_cast<const void*>(inputF32.data()), xBytes, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, err)) {

                const uint32_t consts[4] = { M, K, blocksPerRow, rowBytes };

                // Warmup + timed runs
                double bestSec = 1e9;
                for (int it = 0; it < 12; ++it) {
                    if (!ctx.ResetList(err)) break;
                    ctx.cmdList->SetComputeRootSignature(sig.Get());
                    ctx.cmdList->SetPipelineState(pso.Get());
                    ctx.cmdList->SetComputeRoot32BitConstants(0, 4, consts, 0);
                    ctx.cmdList->SetComputeRootShaderResourceView(1, wBuf->GetGPUVirtualAddress());
                    ctx.cmdList->SetComputeRootShaderResourceView(2, xBuf->GetGPUVirtualAddress());
                    ctx.cmdList->SetComputeRootUnorderedAccessView(3, yBuf->GetGPUVirtualAddress());
                    ctx.cmdList->Dispatch(M, 1, 1);

                    double t0 = NowSeconds();
                    if (!ctx.SubmitAndWait(err)) break;
                    double dt = NowSeconds() - t0;
                    if (it >= 2 && dt < bestSec) {
                        bestSec = dt;
                    }
                }

                // Readback and verify numerical parity
                if (ctx.ResetList(err)) {
                    D3D12_RESOURCE_BARRIER b{};
                    b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
                    b.Transition.pResource = yBuf.Get();
                    b.Transition.StateBefore = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
                    b.Transition.StateAfter = D3D12_RESOURCE_STATE_COPY_SOURCE;
                    b.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
                    ctx.cmdList->ResourceBarrier(1, &b);
                    ctx.cmdList->CopyBufferRegion(yReadback.Get(), 0, yBuf.Get(), 0, yBytes);
                    if (ctx.SubmitAndWait(err)) {
                        void* mapped = nullptr;
                        D3D12_RANGE rr{ 0, static_cast<SIZE_T>(yBytes) };
                        if (SUCCEEDED(yReadback->Map(0, &rr, &mapped))) {
                            const float* gpuOut = static_cast<const float*>(mapped);
                            const std::vector<float>& expected = actualDp4a ? cpuRefQ8 : cpuRef;
                            double maxErr = 0.0;
                            for (uint32_t i = 0; i < M; ++i) {
                                double e = std::fabs(static_cast<double>(gpuOut[i]) - static_cast<double>(expected[i]));
                                if (e > maxErr) maxErr = e;
                            }
                            yReadback->Unmap(0, nullptr);
                            gpuQ4MaxErr = maxErr;
                            gpuQ4ParityOk = (maxErr < 1e-3);
                        }
                    }
                }

                if (bestSec < 1e8 && bestSec > 0.0) {
                    gpuQ4BwGbs = static_cast<double>(weightBytes) / (bestSec * 1e9);
                    gpuQ4Gflops = (2.0 * static_cast<double>(M) * static_cast<double>(K)) / (bestSec * 1e9);
                }
            }
        }
    }

    // 4. Q4_K Asymmetric Super-Block DP4A GEMV (4096x4096, SM 6.4+)
    double q4kBwGbs = 0.0;
    double q4kGflops = 0.0;
    double q4kMaxErr = 0.0;
    bool q4kParityOk = false;
    if (supportsDp4a) {
        const uint32_t superBlocksPerRow = K / 256;
        const uint32_t subBlocksPerRow = K / 32;
        const uint32_t rowBytesK = subBlocksPerRow * sizeof(Q4KSubBlock);
        const uint64_t weightBytesK = static_cast<uint64_t>(M) * rowBytesK;

        std::vector<Q4KSubBlock> wK(static_cast<size_t>(M) * subBlocksPerRow);
        for (size_t i = 0; i < wK.size(); ++i) {
            wK[i].scale = 0.015f + 0.005f * static_cast<float>(nextRand() & 7u);
            wK[i].minVal = 0.08f + 0.01f * static_cast<float>(nextRand() & 3u);
            for (int j = 0; j < 16; ++j) wK[i].qs[j] = static_cast<uint8_t>(nextRand() & 0xFFu);
        }

        std::vector<float> cpuRefK(M, 0.0f);
        for (uint32_t row = 0; row < M; ++row) {
            float sum = 0.0f;
            const Q4KSubBlock* rp = &wK[static_cast<size_t>(row) * subBlocksPerRow];
            for (uint32_t sb = 0; sb < subBlocksPerRow; ++sb) {
                int dotQ = 0;
                int sumX = 0;
                for (uint32_t j = 0; j < 16; ++j) {
                    int q0 = static_cast<int>(rp[sb].qs[j] & 0x0Fu);
                    int q1 = static_cast<int>((rp[sb].qs[j] >> 4) & 0x0Fu);
                    int x0 = static_cast<int>(inputQ8[sb].qs[j * 2]);
                    int x1 = static_cast<int>(inputQ8[sb].qs[j * 2 + 1]);
                    dotQ += q0 * x0 + q1 * x1;
                    sumX += x0 + x1;
                }
                sum += inputQ8[sb].scale * (rp[sb].scale * static_cast<float>(dotQ) - rp[sb].minVal * static_cast<float>(sumX));
            }
            cpuRefK[row] = sum;
        }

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

        ComPtr<ID3D12RootSignature> sig;
        ComPtr<ID3D12PipelineState> pso;
        if (CreateComputePipeline(ctx.device.Get(), params, 4, g_rax_probe_q4k_gemv_sm64_dxil, sizeof(g_rax_probe_q4k_gemv_sm64_dxil), sig, pso, err)) {
            const uint64_t xBytes = subBlocksPerRow * sizeof(Q8Block);
            const uint64_t yBytes = M * sizeof(float);
            ComPtr<ID3D12Resource> wBuf, xBuf, yBuf, yRb;
            if (CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_DEFAULT, weightBytesK, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, wBuf)
                && CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_DEFAULT, xBytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, xBuf)
                && CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_DEFAULT, yBytes, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, yBuf)
                && CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_READBACK, yBytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, yRb)
                && UploadToDefaultBuffer(ctx, wBuf.Get(), wK.data(), weightBytesK, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, err)
                && UploadToDefaultBuffer(ctx, xBuf.Get(), inputQ8.data(), xBytes, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, err)) {
                const uint32_t consts[4] = { M, K, superBlocksPerRow, rowBytesK };
                double bestSec = 1e9;
                for (int it = 0; it < 12; ++it) {
                    if (!ctx.ResetList(err)) break;
                    ctx.cmdList->SetComputeRootSignature(sig.Get());
                    ctx.cmdList->SetPipelineState(pso.Get());
                    ctx.cmdList->SetComputeRoot32BitConstants(0, 4, consts, 0);
                    ctx.cmdList->SetComputeRootShaderResourceView(1, wBuf->GetGPUVirtualAddress());
                    ctx.cmdList->SetComputeRootShaderResourceView(2, xBuf->GetGPUVirtualAddress());
                    ctx.cmdList->SetComputeRootUnorderedAccessView(3, yBuf->GetGPUVirtualAddress());
                    ctx.cmdList->Dispatch(M, 1, 1);
                    double t0 = NowSeconds();
                    if (!ctx.SubmitAndWait(err)) break;
                    double dt = NowSeconds() - t0;
                    if (it >= 2 && dt < bestSec) bestSec = dt;
                }
                if (ctx.ResetList(err)) {
                    D3D12_RESOURCE_BARRIER b{};
                    b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
                    b.Transition.pResource = yBuf.Get();
                    b.Transition.StateBefore = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
                    b.Transition.StateAfter = D3D12_RESOURCE_STATE_COPY_SOURCE;
                    b.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
                    ctx.cmdList->ResourceBarrier(1, &b);
                    ctx.cmdList->CopyBufferRegion(yRb.Get(), 0, yBuf.Get(), 0, yBytes);
                    if (ctx.SubmitAndWait(err)) {
                        void* mapped = nullptr;
                        D3D12_RANGE rr{ 0, static_cast<SIZE_T>(yBytes) };
                        if (SUCCEEDED(yRb->Map(0, &rr, &mapped))) {
                            const float* out = static_cast<const float*>(mapped);
                            double mx = 0.0;
                            for (uint32_t i = 0; i < M; ++i) {
                                mx = std::max(mx, std::fabs(static_cast<double>(out[i]) - static_cast<double>(cpuRefK[i])));
                            }
                            yRb->Unmap(0, nullptr);
                            q4kMaxErr = mx;
                            q4kParityOk = (mx < 1e-3);
                        }
                    }
                }
                if (bestSec < 1e8 && bestSec > 0.0) {
                    q4kBwGbs = static_cast<double>(weightBytesK) / (bestSec * 1e9);
                    q4kGflops = (2.0 * static_cast<double>(M) * static_cast<double>(K)) / (bestSec * 1e9);
                }
            }
        }
    }

    // 5. Fused RMSNorm + Mul parity & bandwidth (Rows=512, Dim=4096)
    double rmsBwGbs = 0.0;
    bool rmsParityOk = false;
    {
        const uint32_t rows = 512;
        const uint32_t dim = 4096;
        const float eps = 1e-5f;
        std::vector<float> x(static_cast<size_t>(rows) * dim);
        std::vector<float> w(dim);
        for (size_t i = 0; i < x.size(); ++i) x[i] = (static_cast<float>(nextRand() & 0xFF) / 127.5f) - 1.0f;
        for (size_t i = 0; i < w.size(); ++i) w[i] = 0.5f + (static_cast<float>(nextRand() & 0xFF) / 255.0f);

        std::vector<float> ref(x.size());
        for (uint32_t r = 0; r < rows; ++r) {
            double sq = 0.0;
            for (uint32_t i = 0; i < dim; ++i) {
                double v = x[static_cast<size_t>(r) * dim + i];
                sq += v * v;
            }
            float inv = 1.0f / std::sqrt(static_cast<float>(sq / dim) + eps);
            for (uint32_t i = 0; i < dim; ++i) {
                ref[static_cast<size_t>(r) * dim + i] = x[static_cast<size_t>(r) * dim + i] * inv * w[i];
            }
        }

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

        ComPtr<ID3D12RootSignature> sig;
        ComPtr<ID3D12PipelineState> pso;
        if (CreateComputePipeline(ctx.device.Get(), params, 4, g_rax_probe_rmsnorm_mul_dxil, sizeof(g_rax_probe_rmsnorm_mul_dxil), sig, pso, err)) {
            uint64_t xBytes = x.size() * sizeof(float);
            uint64_t wBytes = w.size() * sizeof(float);
            ComPtr<ID3D12Resource> xBuf, wBuf, yBuf, yRb;
            if (CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_DEFAULT, xBytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, xBuf)
                && CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_DEFAULT, wBytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, wBuf)
                && CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_DEFAULT, xBytes, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, yBuf)
                && CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_READBACK, xBytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, yRb)
                && UploadToDefaultBuffer(ctx, xBuf.Get(), x.data(), xBytes, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, err)
                && UploadToDefaultBuffer(ctx, wBuf.Get(), w.data(), wBytes, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, err)) {
                uint32_t epsBits = 0;
                std::memcpy(&epsBits, &eps, sizeof(eps));
                const uint32_t consts[4] = { rows, dim, epsBits, 0 };
                double bestSec = 1e9;
                for (int it = 0; it < 10; ++it) {
                    if (!ctx.ResetList(err)) break;
                    ctx.cmdList->SetComputeRootSignature(sig.Get());
                    ctx.cmdList->SetPipelineState(pso.Get());
                    ctx.cmdList->SetComputeRoot32BitConstants(0, 4, consts, 0);
                    ctx.cmdList->SetComputeRootShaderResourceView(1, xBuf->GetGPUVirtualAddress());
                    ctx.cmdList->SetComputeRootShaderResourceView(2, wBuf->GetGPUVirtualAddress());
                    ctx.cmdList->SetComputeRootUnorderedAccessView(3, yBuf->GetGPUVirtualAddress());
                    ctx.cmdList->Dispatch(rows, 1, 1);
                    double t0 = NowSeconds();
                    if (!ctx.SubmitAndWait(err)) break;
                    double dt = NowSeconds() - t0;
                    if (it >= 2 && dt < bestSec) bestSec = dt;
                }
                if (ctx.ResetList(err)) {
                    D3D12_RESOURCE_BARRIER b{};
                    b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
                    b.Transition.pResource = yBuf.Get();
                    b.Transition.StateBefore = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
                    b.Transition.StateAfter = D3D12_RESOURCE_STATE_COPY_SOURCE;
                    b.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
                    ctx.cmdList->ResourceBarrier(1, &b);
                    ctx.cmdList->CopyBufferRegion(yRb.Get(), 0, yBuf.Get(), 0, xBytes);
                    if (ctx.SubmitAndWait(err)) {
                        void* mapped = nullptr;
                        D3D12_RANGE rr{ 0, static_cast<SIZE_T>(xBytes) };
                        if (SUCCEEDED(yRb->Map(0, &rr, &mapped))) {
                            const float* out = static_cast<const float*>(mapped);
                            double mx = 0.0;
                            for (size_t i = 0; i < ref.size(); ++i) {
                                mx = std::max(mx, std::fabs(static_cast<double>(out[i]) - static_cast<double>(ref[i])));
                            }
                            yRb->Unmap(0, nullptr);
                            rmsParityOk = (mx < 1e-4);
                        }
                    }
                }
                if (bestSec < 1e8 && bestSec > 0.0) {
                    rmsBwGbs = static_cast<double>(xBytes * 2ull + wBytes) / (bestSec * 1e9);
                }
            }
        }
    }

    // 6. Fused SwiGLU parity & bandwidth (2M elements)
    double swigluBwGbs = 0.0;
    bool swigluParityOk = false;
    {
        const uint32_t count = 2u * 1024u * 1024u;
        std::vector<float> gate(count), up(count), ref(count);
        for (uint32_t i = 0; i < count; ++i) {
            gate[i] = (static_cast<float>(nextRand() & 0xFF) / 64.0f) - 2.0f;
            up[i] = (static_cast<float>(nextRand() & 0xFF) / 127.5f) - 1.0f;
            ref[i] = (gate[i] / (1.0f + std::exp(-gate[i]))) * up[i];
        }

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

        ComPtr<ID3D12RootSignature> sig;
        ComPtr<ID3D12PipelineState> pso;
        if (CreateComputePipeline(ctx.device.Get(), params, 4, g_rax_probe_swiglu_dxil, sizeof(g_rax_probe_swiglu_dxil), sig, pso, err)) {
            uint64_t bytes = static_cast<uint64_t>(count) * sizeof(float);
            ComPtr<ID3D12Resource> gBuf, uBuf, oBuf, oRb;
            if (CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_DEFAULT, bytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, gBuf)
                && CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_DEFAULT, bytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, uBuf)
                && CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_DEFAULT, bytes, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, oBuf)
                && CreateBuffer(ctx.device.Get(), D3D12_HEAP_TYPE_READBACK, bytes, D3D12_RESOURCE_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST, oRb)
                && UploadToDefaultBuffer(ctx, gBuf.Get(), gate.data(), bytes, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, err)
                && UploadToDefaultBuffer(ctx, uBuf.Get(), up.data(), bytes, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, err)) {
                const uint32_t consts[4] = { count, 0, 0, 0 };
                double bestSec = 1e9;
                for (int it = 0; it < 10; ++it) {
                    if (!ctx.ResetList(err)) break;
                    ctx.cmdList->SetComputeRootSignature(sig.Get());
                    ctx.cmdList->SetPipelineState(pso.Get());
                    ctx.cmdList->SetComputeRoot32BitConstants(0, 4, consts, 0);
                    ctx.cmdList->SetComputeRootShaderResourceView(1, gBuf->GetGPUVirtualAddress());
                    ctx.cmdList->SetComputeRootShaderResourceView(2, uBuf->GetGPUVirtualAddress());
                    ctx.cmdList->SetComputeRootUnorderedAccessView(3, oBuf->GetGPUVirtualAddress());
                    ctx.cmdList->Dispatch((count + 255u) / 256u, 1, 1);
                    double t0 = NowSeconds();
                    if (!ctx.SubmitAndWait(err)) break;
                    double dt = NowSeconds() - t0;
                    if (it >= 2 && dt < bestSec) bestSec = dt;
                }
                if (ctx.ResetList(err)) {
                    D3D12_RESOURCE_BARRIER b{};
                    b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
                    b.Transition.pResource = oBuf.Get();
                    b.Transition.StateBefore = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
                    b.Transition.StateAfter = D3D12_RESOURCE_STATE_COPY_SOURCE;
                    b.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
                    ctx.cmdList->ResourceBarrier(1, &b);
                    ctx.cmdList->CopyBufferRegion(oRb.Get(), 0, oBuf.Get(), 0, bytes);
                    if (ctx.SubmitAndWait(err)) {
                        void* mapped = nullptr;
                        D3D12_RANGE rr{ 0, static_cast<SIZE_T>(bytes) };
                        if (SUCCEEDED(oRb->Map(0, &rr, &mapped))) {
                            const float* out = static_cast<const float*>(mapped);
                            double mx = 0.0;
                            for (uint32_t i = 0; i < count; ++i) {
                                mx = std::max(mx, std::fabs(static_cast<double>(out[i]) - static_cast<double>(ref[i])));
                            }
                            oRb->Unmap(0, nullptr);
                            swigluParityOk = (mx < 1e-4);
                        }
                    }
                }
                if (bestSec < 1e8 && bestSec > 0.0) {
                    swigluBwGbs = static_cast<double>(bytes * 3ull) / (bestSec * 1e9);
                }
            }
        }
    }

    std::ostringstream oss;
    oss << std::fixed << std::setprecision(3);
    oss << "{"
        << "\"ok\":true,"
        << "\"probe_version\":\"RA-X-1.1\","
        << buildDiagJson(defaultFl11Hr, devCreateHr, createdFl) << ","
        << "\"max_feature_level\":\"" << FeatureLevelToString(maxFeatureLevel) << "\","
        << "\"root_signature_version\":\"" << RootSigVersionToString(rsData.HighestVersion) << "\","
        << "\"resource_binding_tier\":" << static_cast<int>(opts0.ResourceBindingTier) << ","
        << "\"resource_heap_tier\":" << static_cast<int>(opts0.ResourceHeapTier) << ","
        << "\"adapter_name\":\"" << EscapeJson(WideToUtf8(chosenDesc.Description)) << "\","
        << "\"vendor_id\":" << chosenDesc.VendorId << ","
        << "\"device_id\":" << chosenDesc.DeviceId << ","
        << "\"dedicated_video_mb\":" << (chosenDesc.DedicatedVideoMemory / (1024ull * 1024ull)) << ","
        << "\"shared_system_mb\":" << (chosenDesc.SharedSystemMemory / (1024ull * 1024ull)) << ","
        << "\"gpu_budget_mb\":" << (vmem.Budget / (1024ull * 1024ull)) << ","
        << "\"gpu_current_usage_mb\":" << (vmem.CurrentUsage / (1024ull * 1024ull)) << ","
        << "\"dedicated_compute_queue\":" << (dedicatedComputeQueue ? "true" : "false") << ","
        << "\"shader_model\":\"" << ShaderModelToString(highestSm) << "\","
        << "\"supports_dp4a\":" << (supportsDp4a ? "true" : "false") << ","
        << "\"uma\":" << (arch.UMA ? "true" : "false") << ","
        << "\"cache_coherent_uma\":" << (arch.CacheCoherentUMA ? "true" : "false") << ","
        << "\"wave_ops\":" << (opts1.WaveOps ? "true" : "false") << ","
        << "\"wave_lane_count_min\":" << opts1.WaveLaneCountMin << ","
        << "\"wave_lane_count_max\":" << opts1.WaveLaneCountMax << ","
        << "\"native_16bit_ops\":" << (opts4.Native16BitShaderOpsSupported ? "true" : "false") << ","
        << "\"rt_median_us\":" << rtMedianUs << ","
        << "\"rt_p90_us\":" << rtP90Us << ","
        << "\"default_heap_bw_gbs\":" << defaultBwGbs << ","
        << "\"upload_heap_bw_gbs\":" << uploadBwGbs << ","
        << "\"q4_gemv_shape\":\"4096x4096\","
        << "\"q4_gemv_kernel\":\"" << gpuQ4KernelUsed << "\","
        << "\"q4_gemv_bw_gbs\":" << gpuQ4BwGbs << ","
        << "\"q4_gemv_gflops\":" << gpuQ4Gflops << ","
        << "\"cpu_q4_gemv_bw_gbs\":" << cpuQ4BwGbs << ","
        << "\"q4_parity_ok\":" << (gpuQ4ParityOk ? "true" : "false") << ","
        << "\"q4_max_abs_err\":" << std::setprecision(6) << gpuQ4MaxErr << ","
        << std::setprecision(3)
        << "\"q4k_gemv_bw_gbs\":" << q4kBwGbs << ","
        << "\"q4k_gemv_gflops\":" << q4kGflops << ","
        << "\"q4k_parity_ok\":" << (q4kParityOk ? "true" : "false") << ","
        << "\"q4k_max_abs_err\":" << std::setprecision(6) << q4kMaxErr << ","
        << std::setprecision(3)
        << "\"rmsnorm_mul_bw_gbs\":" << rmsBwGbs << ","
        << "\"rmsnorm_mul_parity_ok\":" << (rmsParityOk ? "true" : "false") << ","
        << "\"swiglu_bw_gbs\":" << swigluBwGbs << ","
        << "\"swiglu_parity_ok\":" << (swigluParityOk ? "true" : "false")
        << "}";
    return oss.str();
}

} // namespace

#ifdef RAX_PROBE_CLI
int main() {
    std::string report = RunProbeJsonInternal();
    std::printf("%s\n", report.c_str());
    return 0;
}
#else
extern "C" {

__declspec(dllexport) char* rax_probe_run_json() {
    std::string report = RunProbeJsonInternal();
    char* out = static_cast<char*>(std::malloc(report.size() + 1));
    if (!out) return nullptr;
    std::memcpy(out, report.c_str(), report.size() + 1);
    return out;
}

__declspec(dllexport) void rax_probe_free_string(char* ptr) {
    if (ptr) {
        std::free(ptr);
    }
}

}
#endif

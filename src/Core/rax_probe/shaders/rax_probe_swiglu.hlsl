// RA-X-1 Fused SwiGLU Activation Compute Shader (Shader Model 6.0)
// Computes Out[i] = (Gate[i] / (1 + exp(-Gate[i]))) * Up[i]
// Single memory pass over Gate and Up tensors for LLM FFN layers (Llama / Qwen / LFM2 / Gemma).

StructuredBuffer<float> GateBuf : register(t0);
StructuredBuffer<float> UpBuf : register(t1);
RWStructuredBuffer<float> OutBuf : register(u0);

cbuffer SwigluParams : register(b0)
{
    uint Count;
    uint Pad0;
    uint Pad1;
    uint Pad2;
};

[numthreads(256, 1, 1)]
void main(uint3 dtid : SV_DispatchThreadID)
{
    uint idx = dtid.x;
    if (idx >= Count) return;

    float g = GateBuf[idx];
    float silu = g / (1.0f + exp(-g));
    OutBuf[idx] = silu * UpBuf[idx];
}

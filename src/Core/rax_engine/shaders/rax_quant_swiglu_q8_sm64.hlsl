// RA-X-3.0 Parallel FP32->Q8_0 Quantize & Optional Fused SwiGLU (cs_6_4)
// Dispatch(K / 32, 1, 1) — one threadgroup (32 threads) per 32-element RaxQ8ActBlock!
// Mode 0: quantize InA -> OutQ8
// Mode 1: SwiGLU silu(InA) * InB -> OutQ8

RWByteAddressBuffer OutQ8 : register(u0);
RWStructuredBuffer<float> InA : register(u1);
RWStructuredBuffer<float> InB : register(u2);

cbuffer QuantParams : register(b0)
{
    uint NumBlocks;
    uint SwiGluMode; // 0 = direct FP32->Q8, 1 = silu(InA) * InB -> Q8
    uint Pad0;
    uint Pad1;
};

groupshared float s_vals[32];

int pack_i8x4(int a, int b, int c, int d)
{
    return (a & 0xFF) | ((b & 0xFF) << 8) | ((c & 0xFF) << 16) | ((d & 0xFF) << 24);
}

[numthreads(32, 1, 1)]
void main(uint3 gid : SV_GroupID, uint3 gtid : SV_GroupThreadID)
{
    uint b = gid.x;
    if (b >= NumBlocks) return;
    uint tid = gtid.x;
    uint idx = (b << 5u) + tid;

    float v = InA[idx];
    if (SwiGluMode != 0u)
    {
        v = (v / (1.0f + exp(-v))) * InB[idx];
    }
    s_vals[tid] = v;
    GroupMemoryBarrierWithGroupSync();

    if (tid == 0u)
    {
        float amax = 0.0f;
        [unroll]
        for (uint j = 0u; j < 32u; ++j)
        {
            amax = max(amax, abs(s_vals[j]));
        }
        float scale = (amax > 1e-8f) ? (amax / 127.0f) : 1.0f;
        float invScale = 1.0f / scale;

        uint outOff = b * 36u;
        OutQ8.Store(outOff, asuint(scale));

        [unroll]
        for (uint w = 0u; w < 8u; ++w)
        {
            uint j0 = w * 4u;
            float f0 = s_vals[j0 + 0u] * invScale;
            float f1 = s_vals[j0 + 1u] * invScale;
            float f2 = s_vals[j0 + 2u] * invScale;
            float f3 = s_vals[j0 + 3u] * invScale;
            int q0 = clamp((f0 >= 0.0f) ? (int)(f0 + 0.5f) : (int)(f0 - 0.5f), -127, 127);
            int q1 = clamp((f1 >= 0.0f) ? (int)(f1 + 0.5f) : (int)(f1 - 0.5f), -127, 127);
            int q2 = clamp((f2 >= 0.0f) ? (int)(f2 + 0.5f) : (int)(f2 - 0.5f), -127, 127);
            int q3 = clamp((f3 >= 0.0f) ? (int)(f3 + 0.5f) : (int)(f3 - 0.5f), -127, 127);
            OutQ8.Store(outOff + 4u + w * 4u, (uint)pack_i8x4(q0, q1, q2, q3));
        }
    }
}

// RA-X-3.1 Parallel Fused RMSNorm + FP32->Q8_0 Activation Quantization (cs_6_4)
// Eliminates 2,744 serial GroupMemoryBarrierWithGroupSync() calls/token:
//   - Pass 1: WaveActiveSum reduction for sum-of-squares
//   - Pass 2: Parallel 1 thread per 32-element Q8 block (0 barriers!)

StructuredBuffer<float> NormW : register(t0);
RWByteAddressBuffer OutQ8 : register(u0);
RWStructuredBuffer<float> InOutX : register(u1);
RWStructuredBuffer<float> DeltaX : register(u2);

cbuffer RmsParams : register(b0)
{
    uint Dim;
    uint EpsBits;     // asfloat(EpsBits) = rmsEps
    uint AddDelta;    // 0 = norm InOutX; 1 = InOutX[i] += DeltaX[i] then norm InOutX
    uint Pad0;
};

groupshared float s_wave[8];
groupshared float s_invRms;

int pack_i8x4(int a, int b, int c, int d)
{
    return (a & 0xFF) | ((b & 0xFF) << 8) | ((c & 0xFF) << 16) | ((d & 0xFF) << 24);
}

[numthreads(64, 1, 1)]
void main(uint3 gtid : SV_GroupThreadID)
{
    uint tid = gtid.x;
    float eps = asfloat(EpsBits);

    // Pass 1: optional residual add + parallel sum of squares
    float localSq = 0.0f;
    [loop]
    for (uint i = tid; i < Dim; i += 64u)
    {
        float v = InOutX[i];
        if (AddDelta != 0u)
        {
            v += DeltaX[i];
            InOutX[i] = v;
        }
        localSq += v * v;
    }

    float wSq = WaveActiveSum(localSq);
    uint wSize = WaveGetLaneCount();
    if (wSize >= 64u)
    {
        if (tid == 0u) s_invRms = 1.0f / sqrt(wSq / (float)Dim + eps);
        GroupMemoryBarrierWithGroupSync();
    }
    else
    {
        uint numWaves = 64u / wSize;
        if (WaveIsFirstLane()) s_wave[tid / wSize] = wSq;
        GroupMemoryBarrierWithGroupSync();
        if (tid == 0u)
        {
            float totalSq = 0.0f;
            for (uint w = 0u; w < numWaves; ++w) totalSq += s_wave[w];
            s_invRms = 1.0f / sqrt(totalSq / (float)Dim + eps);
        }
        GroupMemoryBarrierWithGroupSync();
    }

    float invRms = s_invRms;
    uint numBlocks = Dim >> 5u;

    // Pass 2: each thread quantizes its own 32-element block in parallel (ZERO barriers!)
    [loop]
    for (uint b = tid; b < numBlocks; b += 64u)
    {
        uint baseIdx = b << 5u;
        float vals[32];
        float amax = 0.0f;
        [unroll]
        for (uint j = 0u; j < 32u; ++j)
        {
            float v = InOutX[baseIdx + j] * invRms * NormW[baseIdx + j];
            vals[j] = v;
            amax = max(amax, abs(v));
        }

        float scale = (amax > 1e-8f) ? (amax / 127.0f) : 1.0f;
        float invScale = 1.0f / scale;
        uint outOff = b * 36u;
        OutQ8.Store(outOff, asuint(scale));

        [unroll]
        for (uint w = 0u; w < 8u; ++w)
        {
            uint j0 = w * 4u;
            float f0 = vals[j0 + 0u] * invScale;
            float f1 = vals[j0 + 1u] * invScale;
            float f2 = vals[j0 + 2u] * invScale;
            float f3 = vals[j0 + 3u] * invScale;
            int q0 = clamp((f0 >= 0.0f) ? (int)(f0 + 0.5f) : (int)(f0 - 0.5f), -127, 127);
            int q1 = clamp((f1 >= 0.0f) ? (int)(f1 + 0.5f) : (int)(f1 - 0.5f), -127, 127);
            int q2 = clamp((f2 >= 0.0f) ? (int)(f2 + 0.5f) : (int)(f2 - 0.5f), -127, 127);
            int q3 = clamp((f3 >= 0.0f) ? (int)(f3 + 0.5f) : (int)(f3 - 0.5f), -127, 127);
            OutQ8.Store(outOff + 4u + w * 4u, (uint)pack_i8x4(q0, q1, q2, q3));
        }
    }
}

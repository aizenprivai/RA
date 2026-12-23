// RA-X-3.2 Race-Free Fused RMSNorm + FP32->Q8_0 Activation Quantization (cs_6_4)
//
// Synchronization & Memory Visibility Audit Fix:
//   - Previously, Pass 1 wrote InOutX (UAV) strided by 64 and Pass 2 read contiguous 32-element
//     blocks across threads with only GroupMemoryBarrierWithGroupSync() (LDS-only, NOT UAV!).
//   - Fast path (Dim <= 2048, numBlocks <= 64 — covers Qwen2.5 0.5B & 1.5B): each thread owns
//     a single 32-element block in registers, writes InOutX once, and quantizes directly from
//     registers -> ZERO inter-thread UAV dependency, ZERO redundant InOutX read, 100% race-free!
//   - General path (Dim > 2048): uses AllMemoryBarrierWithGroupSync() for full UAV device-memory
//     visibility before Pass 2 reads InOutX.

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

void store_q8_block(uint b, float vals[32], float invRms)
{
    uint baseIdx = b << 5u;
    float amax = 0.0f;
    [unroll]
    for (uint j = 0u; j < 32u; ++j)
    {
        float v = vals[j] * invRms * NormW[baseIdx + j];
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

[numthreads(64, 1, 1)]
void main(uint3 gtid : SV_GroupThreadID)
{
    uint tid = gtid.x;
    float eps = asfloat(EpsBits);
    uint numBlocks = Dim >> 5u;

    if (numBlocks <= 64u)
    {
        // Fast register-resident path: 1 thread per 32-element block, ZERO inter-thread UAV reads!
        float vals[32];
        float localSq = 0.0f;
        if (tid < numBlocks)
        {
            uint baseIdx = tid << 5u;
            [unroll]
            for (uint j = 0u; j < 32u; ++j)
            {
                float v = InOutX[baseIdx + j];
                if (AddDelta != 0u)
                {
                    v += DeltaX[baseIdx + j];
                    InOutX[baseIdx + j] = v;
                }
                vals[j] = v;
                localSq += v * v;
            }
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

        if (tid < numBlocks)
        {
            store_q8_block(tid, vals, s_invRms);
        }
        return;
    }

    // General path (Dim > 2048): full AllMemoryBarrierWithGroupSync() guarantees UAV visibility across threads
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
        AllMemoryBarrierWithGroupSync();
    }
    else
    {
        uint numWaves = 64u / wSize;
        if (WaveIsFirstLane()) s_wave[tid / wSize] = wSq;
        AllMemoryBarrierWithGroupSync();
        if (tid == 0u)
        {
            float totalSq = 0.0f;
            for (uint w = 0u; w < numWaves; ++w) totalSq += s_wave[w];
            s_invRms = 1.0f / sqrt(totalSq / (float)Dim + eps);
        }
        GroupMemoryBarrierWithGroupSync();
    }

    float invRms = s_invRms;
    [loop]
    for (uint b = tid; b < numBlocks; b += 64u)
    {
        uint baseIdx = b << 5u;
        float vals[32];
        [unroll]
        for (uint j = 0u; j < 32u; ++j)
        {
            vals[j] = InOutX[baseIdx + j];
        }
        store_q8_block(b, vals, invRms);
    }
}

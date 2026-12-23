// RA-X-3.0 Fused RMSNorm + FP32->Q8_0 Activation Quantization (cs_6_4)
// Input:  InX (t0, float[dim]), NormW (t1, float[dim])
// Output: OutQ8 (u0, RaxQ8ActBlock[dim/32], 36 bytes each)
// Optional: if AddDelta != 0, first computes InOutX[i] += Delta[i] (u1 += t2)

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

groupshared float s_sumSq[64];
groupshared float s_invRms;
groupshared float s_blockVals[32];

int pack_i8x4(int a, int b, int c, int d)
{
    return (a & 0xFF) | ((b & 0xFF) << 8) | ((c & 0xFF) << 16) | ((d & 0xFF) << 24);
}

[numthreads(64, 1, 1)]
void main(uint3 gtid : SV_GroupThreadID)
{
    uint tid = gtid.x;
    float eps = asfloat(EpsBits);

    // Pass 1: optional residual add + sum of squares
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

    s_sumSq[tid] = localSq;
    GroupMemoryBarrierWithGroupSync();

    [unroll]
    for (uint stride = 32u; stride > 0u; stride >>= 1u)
    {
        if (tid < stride) s_sumSq[tid] += s_sumSq[tid + stride];
        GroupMemoryBarrierWithGroupSync();
    }

    if (tid == 0u)
    {
        s_invRms = 1.0f / sqrt(s_sumSq[0] / (float)Dim + eps);
    }
    GroupMemoryBarrierWithGroupSync();

    float invRms = s_invRms;
    uint numBlocks = Dim >> 5u;

    [loop]
    for (uint b = 0u; b < numBlocks; ++b)
    {
        uint baseIdx = b << 5u;
        if (tid < 32u)
        {
            s_blockVals[tid] = InOutX[baseIdx + tid] * invRms * NormW[baseIdx + tid];
        }
        GroupMemoryBarrierWithGroupSync();

        if (tid == 0u)
        {
            float amax = 0.0f;
            [unroll]
            for (uint j = 0u; j < 32u; ++j)
            {
                amax = max(amax, abs(s_blockVals[j]));
            }
            float scale = (amax > 1e-8f) ? (amax / 127.0f) : 1.0f;
            float invScale = 1.0f / scale;

            uint outOff = b * 36u;
            OutQ8.Store(outOff, asuint(scale));

            [unroll]
            for (uint w = 0u; w < 8u; ++w)
            {
                uint j0 = w * 4u;
                float f0 = s_blockVals[j0 + 0u] * invScale;
                float f1 = s_blockVals[j0 + 1u] * invScale;
                float f2 = s_blockVals[j0 + 2u] * invScale;
                float f3 = s_blockVals[j0 + 3u] * invScale;
                int q0 = clamp((f0 >= 0.0f) ? (int)(f0 + 0.5f) : (int)(f0 - 0.5f), -127, 127);
                int q1 = clamp((f1 >= 0.0f) ? (int)(f1 + 0.5f) : (int)(f1 - 0.5f), -127, 127);
                int q2 = clamp((f2 >= 0.0f) ? (int)(f2 + 0.5f) : (int)(f2 - 0.5f), -127, 127);
                int q3 = clamp((f3 >= 0.0f) ? (int)(f3 + 0.5f) : (int)(f3 - 0.5f), -127, 127);
                OutQ8.Store(outOff + 4u + w * 4u, (uint)pack_i8x4(q0, q1, q2, q3));
            }
        }
        GroupMemoryBarrierWithGroupSync();
    }
}

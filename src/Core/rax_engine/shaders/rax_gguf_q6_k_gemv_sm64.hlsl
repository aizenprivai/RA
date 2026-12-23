// RA-X-3.2 Exp C: Official GGUF Q6_K x Q8_0 GEMV Compute Shader (Shader Model 6.4 — Xbox Series S RDNA 2 DP4A)
//
// Optimizations vs RA-X-3.1:
//   - Vectorized Load4 for qlA, qlB, qh, scWords, and InputQ8 (8 Load4 calls instead of 32 scalar loads!)
//   - 64-weight work distribution (4 threads per 256-weight super-block -> 100% active lanes in iter 0 on K=4864)
//   - WaveActiveSum reduction (zero 6-step LDS barrier tree)

ByteAddressBuffer WeightsQ6_K : register(t0);
ByteAddressBuffer InputQ8 : register(t1);
RWStructuredBuffer<float> OutputY : register(u0);

cbuffer GemvParams : register(b0)
{
    uint M;            // output rows
    uint K;            // inner dimension (multiple of 256)
    uint BlocksPerRow; // K / 256 (number of Q6_K super-blocks per row)
    uint RowBytes;     // BlocksPerRow * 210
};

groupshared float s_wave[8];

uint4 load_u4_even(uint byteOff)
{
    uint aligned = byteOff & ~3u;
    uint4 a = WeightsQ6_K.Load4(aligned);
    if ((byteOff & 2u) == 0u) return a;
    uint b = WeightsQ6_K.Load(aligned + 16u);
    return uint4(
        (a.x >> 16u) | (a.y << 16u),
        (a.y >> 16u) | (a.z << 16u),
        (a.z >> 16u) | (a.w << 16u),
        (a.w >> 16u) | (b   << 16u));
}

uint load_u16_even(uint byteOff)
{
    uint aligned = byteOff & ~3u;
    uint w = WeightsQ6_K.Load(aligned);
    return ((byteOff & 3u) == 0u) ? (w & 0xFFFFu) : (w >> 16u);
}

int get_i8_from_u4(uint4 w, uint idx)
{
    uint word = (idx < 4u) ? w.x : ((idx < 8u) ? w.y : ((idx < 12u) ? w.z : w.w));
    int v = (int)((word >> ((idx & 3u) * 8u)) & 0xFFu);
    return (v >= 128) ? (v - 256) : v;
}

uint pack_q6_4(uint ql4, uint qh4, uint nibbleShift, uint qhShift)
{
    int q0 = (int)(((ql4 >> (0u  + nibbleShift)) & 0x0Fu) | (((qh4 >> (0u  + qhShift)) & 3u) << 4u)) - 32;
    int q1 = (int)(((ql4 >> (8u  + nibbleShift)) & 0x0Fu) | (((qh4 >> (8u  + qhShift)) & 3u) << 4u)) - 32;
    int q2 = (int)(((ql4 >> (16u + nibbleShift)) & 0x0Fu) | (((qh4 >> (16u + qhShift)) & 3u) << 4u)) - 32;
    int q3 = (int)(((ql4 >> (24u + nibbleShift)) & 0x0Fu) | (((qh4 >> (24u + qhShift)) & 3u) << 4u)) - 32;
    return ((uint)(q0 & 0xFF))
         | ((uint)(q1 & 0xFF) << 8u)
         | ((uint)(q2 & 0xFF) << 16u)
         | ((uint)(q3 & 0xFF) << 24u);
}

[numthreads(64, 1, 1)]
void main(uint3 gid : SV_GroupID, uint3 gtid : SV_GroupThreadID)
{
    uint row = gid.x;
    if (row >= M) return;

    uint tid = gtid.x;
    uint rowBase = row * RowBytes;
    uint totalItems = BlocksPerRow * 4u;
    float sum = 0.0f;

    [loop]
    for (uint item = tid; item < totalItems; item += 64u)
    {
        uint sb = item >> 2u;
        uint h = (item >> 1u) & 1u;
        uint q = item & 1u;
        uint sbOff = rowBase + sb * 210u;

        uint4 scWords = load_u4_even(sbOff + 192u);
        float d = f16tof32(load_u16_even(sbOff + 208u));

        uint actBaseBlock = sb * 8u;
        uint cOff = q * 16u;
        uint qlBase = sbOff + h * 64u;
        uint qhBase = sbOff + 128u + h * 32u;
        uint scBase = h * 8u + q;

        uint4 qlA = load_u4_even(qlBase + cOff);
        uint4 qlB = load_u4_even(qlBase + 32u + cOff);
        uint4 qhW = load_u4_even(qhBase + cOff);

        uint xOff0 = (actBaseBlock + h * 4u + 0u) * 36u;
        uint xOff1 = (actBaseBlock + h * 4u + 1u) * 36u;
        uint xOff2 = (actBaseBlock + h * 4u + 2u) * 36u;
        uint xOff3 = (actBaseBlock + h * 4u + 3u) * 36u;

        float xScale0 = asfloat(InputQ8.Load(xOff0));
        float xScale1 = asfloat(InputQ8.Load(xOff1));
        float xScale2 = asfloat(InputQ8.Load(xOff2));
        float xScale3 = asfloat(InputQ8.Load(xOff3));

        uint4 x0 = InputQ8.Load4(xOff0 + 4u + cOff);
        uint4 x1 = InputQ8.Load4(xOff1 + 4u + cOff);
        uint4 x2 = InputQ8.Load4(xOff2 + 4u + cOff);
        uint4 x3 = InputQ8.Load4(xOff3 + 4u + cOff);

        int d0 = 0, d1 = 0, d2 = 0, d3 = 0;

        d0 = dot4add_i8packed(pack_q6_4(qlA.x, qhW.x, 0u, 0u), x0.x, d0);
        d0 = dot4add_i8packed(pack_q6_4(qlA.y, qhW.y, 0u, 0u), x0.y, d0);
        d0 = dot4add_i8packed(pack_q6_4(qlA.z, qhW.z, 0u, 0u), x0.z, d0);
        d0 = dot4add_i8packed(pack_q6_4(qlA.w, qhW.w, 0u, 0u), x0.w, d0);

        d1 = dot4add_i8packed(pack_q6_4(qlB.x, qhW.x, 0u, 2u), x1.x, d1);
        d1 = dot4add_i8packed(pack_q6_4(qlB.y, qhW.y, 0u, 2u), x1.y, d1);
        d1 = dot4add_i8packed(pack_q6_4(qlB.z, qhW.z, 0u, 2u), x1.z, d1);
        d1 = dot4add_i8packed(pack_q6_4(qlB.w, qhW.w, 0u, 2u), x1.w, d1);

        d2 = dot4add_i8packed(pack_q6_4(qlA.x, qhW.x, 4u, 4u), x2.x, d2);
        d2 = dot4add_i8packed(pack_q6_4(qlA.y, qhW.y, 4u, 4u), x2.y, d2);
        d2 = dot4add_i8packed(pack_q6_4(qlA.z, qhW.z, 4u, 4u), x2.z, d2);
        d2 = dot4add_i8packed(pack_q6_4(qlA.w, qhW.w, 4u, 4u), x2.w, d2);

        d3 = dot4add_i8packed(pack_q6_4(qlB.x, qhW.x, 4u, 6u), x3.x, d3);
        d3 = dot4add_i8packed(pack_q6_4(qlB.y, qhW.y, 4u, 6u), x3.y, d3);
        d3 = dot4add_i8packed(pack_q6_4(qlB.z, qhW.z, 4u, 6u), x3.z, d3);
        d3 = dot4add_i8packed(pack_q6_4(qlB.w, qhW.w, 4u, 6u), x3.w, d3);

        float qSum = 0.0f;
        qSum += xScale0 * (float)get_i8_from_u4(scWords, scBase + 0u) * (float)d0;
        qSum += xScale1 * (float)get_i8_from_u4(scWords, scBase + 2u) * (float)d1;
        qSum += xScale2 * (float)get_i8_from_u4(scWords, scBase + 4u) * (float)d2;
        qSum += xScale3 * (float)get_i8_from_u4(scWords, scBase + 6u) * (float)d3;

        sum += d * qSum;
    }

    float wSum = WaveActiveSum(sum);
    uint wSize = WaveGetLaneCount();
    if (wSize >= 64u)
    {
        if (tid == 0u) OutputY[row] = wSum;
    }
    else
    {
        uint numWaves = 64u / wSize;
        if (WaveIsFirstLane()) s_wave[tid / wSize] = wSum;
        GroupMemoryBarrierWithGroupSync();
        if (tid == 0u)
        {
            float total = 0.0f;
            for (uint w = 0u; w < numWaves; ++w) total += s_wave[w];
            OutputY[row] = total;
        }
    }
}

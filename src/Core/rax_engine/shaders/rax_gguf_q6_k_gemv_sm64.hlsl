// RA-X-3.1 Official GGUF Q6_K x Q8_0 GEMV Compute Shader (Shader Model 6.4 — Xbox Series S RDNA 2 DP4A)
//
// 64-weight work distribution (4 threads per 256-weight super-block: 2 halves x 2 16-element quarters):
//   - On K=4864 (19 super-blocks): 76 work items across 64 threads -> 100% active lanes in iter 0 (vs 29.7%!)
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

uint load_u32_even(uint byteOff)
{
    uint aligned = byteOff & ~3u;
    if ((byteOff & 3u) == 0u)
    {
        return WeightsQ6_K.Load(aligned);
    }
    uint2 pair = WeightsQ6_K.Load2(aligned);
    return (pair.x >> 16u) | (pair.y << 16u);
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
    uint totalItems = BlocksPerRow * 4u; // 4 items of 64 weights per 256-weight super-block
    float sum = 0.0f;

    [loop]
    for (uint item = tid; item < totalItems; item += 64u)
    {
        uint sb = item >> 2u;
        uint h = (item >> 1u) & 1u;  // 0 or 1 (128-element half)
        uint q = item & 1u;          // 0 -> c=0..3 (is=0), 1 -> c=4..7 (is=1)
        uint sbOff = rowBase + sb * 210u;

        uint4 scWords = uint4(
            load_u32_even(sbOff + 192u),
            load_u32_even(sbOff + 196u),
            load_u32_even(sbOff + 200u),
            load_u32_even(sbOff + 204u));
        float d = f16tof32(load_u16_even(sbOff + 208u));

        uint actBaseBlock = sb * 8u;
        uint qlBase = sbOff + h * 64u;
        uint qhBase = sbOff + 128u + h * 32u;
        uint scBase = h * 8u + q;

        uint xOff0 = (actBaseBlock + h * 4u + 0u) * 36u;
        uint xOff1 = (actBaseBlock + h * 4u + 1u) * 36u;
        uint xOff2 = (actBaseBlock + h * 4u + 2u) * 36u;
        uint xOff3 = (actBaseBlock + h * 4u + 3u) * 36u;

        float xScale0 = asfloat(InputQ8.Load(xOff0));
        float xScale1 = asfloat(InputQ8.Load(xOff1));
        float xScale2 = asfloat(InputQ8.Load(xOff2));
        float xScale3 = asfloat(InputQ8.Load(xOff3));

        int d0 = 0, d1 = 0, d2 = 0, d3 = 0;
        uint cStart = q * 4u;

        [unroll]
        for (uint k = 0u; k < 4u; ++k)
        {
            uint c = cStart + k;
            uint qlA = load_u32_even(qlBase + c * 4u);
            uint qlB = load_u32_even(qlBase + 32u + c * 4u);
            uint qhW = load_u32_even(qhBase + c * 4u);

            uint x0 = InputQ8.Load(xOff0 + 4u + c * 4u);
            uint x1 = InputQ8.Load(xOff1 + 4u + c * 4u);
            uint x2 = InputQ8.Load(xOff2 + 4u + c * 4u);
            uint x3 = InputQ8.Load(xOff3 + 4u + c * 4u);

            d0 = dot4add_i8packed(pack_q6_4(qlA, qhW, 0u, 0u), x0, d0);
            d1 = dot4add_i8packed(pack_q6_4(qlB, qhW, 0u, 2u), x1, d1);
            d2 = dot4add_i8packed(pack_q6_4(qlA, qhW, 4u, 4u), x2, d2);
            d3 = dot4add_i8packed(pack_q6_4(qlB, qhW, 4u, 6u), x3, d3);
        }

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

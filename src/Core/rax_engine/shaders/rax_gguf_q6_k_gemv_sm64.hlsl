// RA-X-2.1 Official GGUF Q6_K x Q8_0 GEMV Compute Shader (Shader Model 6.4 — Xbox Series S RDNA 2 DP4A)
//
// Exact GGML/GGUF `block_q6_K` binary layout (210 bytes per 256 weights = QK_K):
//   [0..127]   uint8  ql[128]    (lower 4 bits of quants)
//   [128..191] uint8  qh[64]     (upper 2 bits of quants)
//   [192..207] int8   scales[16] (16 signed int8 sub-block scales, 16 weights each)
//   [208..209] uint16 d          (IEEE-754 binary16 super-block scale)
//
// Note: 210 bytes is 2-byte aligned (odd blocks start at +2 mod 4).
// All loads use aligned 32-bit `Load`/`Load2` helpers with zero unaligned access.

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

groupshared float s_partial[64];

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

// Combine 4 bytes of ql (using nibbleShift = 0 or 4) and 4 bytes of qh (using qhShift = 0,2,4,6)
// into 4 packed signed int8 lanes in [-32..+31]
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
    float sum = 0.0f;

    [loop]
    for (uint sb = tid; sb < BlocksPerRow; sb += 64u)
    {
        uint sbOff = rowBase + sb * 210u;

        // Read 16 signed int8 scales at +192..207 and fp16 d at +208..209
        uint4 scWords = uint4(
            load_u32_even(sbOff + 192u),
            load_u32_even(sbOff + 196u),
            load_u32_even(sbOff + 200u),
            load_u32_even(sbOff + 204u));
        float d = f16tof32(load_u16_even(sbOff + 208u));

        uint actBaseBlock = sb * 8u;

        // Two halves of 128 elements each
        [unroll]
        for (uint h = 0u; h < 2u; ++h)
        {
            uint qlBase = sbOff + h * 64u;
            uint qhBase = sbOff + 128u + h * 32u;
            uint scBase = h * 8u;

            // Load 4 activation blocks (each 32 elements = 8 uint32 words) for this 128-element half
            uint xOff0 = (actBaseBlock + h * 4u + 0u) * 36u;
            uint xOff1 = (actBaseBlock + h * 4u + 1u) * 36u;
            uint xOff2 = (actBaseBlock + h * 4u + 2u) * 36u;
            uint xOff3 = (actBaseBlock + h * 4u + 3u) * 36u;

            float xScale0 = asfloat(InputQ8.Load(xOff0));
            float xScale1 = asfloat(InputQ8.Load(xOff1));
            float xScale2 = asfloat(InputQ8.Load(xOff2));
            float xScale3 = asfloat(InputQ8.Load(xOff3));

            // First 16 elements (c = 0..3 -> is = 0) and second 16 elements (c = 4..7 -> is = 1)
            int d0Lo = 0, d0Hi = 0;
            int d1Lo = 0, d1Hi = 0;
            int d2Lo = 0, d2Hi = 0;
            int d3Lo = 0, d3Hi = 0;

            [unroll]
            for (uint c = 0u; c < 4u; ++c)
            {
                uint qlA = load_u32_even(qlBase + c * 4u);
                uint qlB = load_u32_even(qlBase + 32u + c * 4u);
                uint qhW = load_u32_even(qhBase + c * 4u);

                uint x0 = InputQ8.Load(xOff0 + 4u + c * 4u);
                uint x1 = InputQ8.Load(xOff1 + 4u + c * 4u);
                uint x2 = InputQ8.Load(xOff2 + 4u + c * 4u);
                uint x3 = InputQ8.Load(xOff3 + 4u + c * 4u);

                d0Lo = dot4add_i8packed(pack_q6_4(qlA, qhW, 0u, 0u), x0, d0Lo);
                d1Lo = dot4add_i8packed(pack_q6_4(qlB, qhW, 0u, 2u), x1, d1Lo);
                d2Lo = dot4add_i8packed(pack_q6_4(qlA, qhW, 4u, 4u), x2, d2Lo);
                d3Lo = dot4add_i8packed(pack_q6_4(qlB, qhW, 4u, 6u), x3, d3Lo);
            }

            [unroll]
            for (uint c2 = 4u; c2 < 8u; ++c2)
            {
                uint qlA = load_u32_even(qlBase + c2 * 4u);
                uint qlB = load_u32_even(qlBase + 32u + c2 * 4u);
                uint qhW = load_u32_even(qhBase + c2 * 4u);

                uint x0 = InputQ8.Load(xOff0 + 4u + c2 * 4u);
                uint x1 = InputQ8.Load(xOff1 + 4u + c2 * 4u);
                uint x2 = InputQ8.Load(xOff2 + 4u + c2 * 4u);
                uint x3 = InputQ8.Load(xOff3 + 4u + c2 * 4u);

                d0Hi = dot4add_i8packed(pack_q6_4(qlA, qhW, 0u, 0u), x0, d0Hi);
                d1Hi = dot4add_i8packed(pack_q6_4(qlB, qhW, 0u, 2u), x1, d1Hi);
                d2Hi = dot4add_i8packed(pack_q6_4(qlA, qhW, 4u, 4u), x2, d2Hi);
                d3Hi = dot4add_i8packed(pack_q6_4(qlB, qhW, 4u, 6u), x3, d3Hi);
            }

            float hSum = 0.0f;
            hSum += xScale0 * ((float)get_i8_from_u4(scWords, scBase + 0u) * (float)d0Lo
                             + (float)get_i8_from_u4(scWords, scBase + 1u) * (float)d0Hi);
            hSum += xScale1 * ((float)get_i8_from_u4(scWords, scBase + 2u) * (float)d1Lo
                             + (float)get_i8_from_u4(scWords, scBase + 3u) * (float)d1Hi);
            hSum += xScale2 * ((float)get_i8_from_u4(scWords, scBase + 4u) * (float)d2Lo
                             + (float)get_i8_from_u4(scWords, scBase + 5u) * (float)d2Hi);
            hSum += xScale3 * ((float)get_i8_from_u4(scWords, scBase + 6u) * (float)d3Lo
                             + (float)get_i8_from_u4(scWords, scBase + 7u) * (float)d3Hi);

            sum += d * hSum;
        }
    }

    s_partial[tid] = sum;
    GroupMemoryBarrierWithGroupSync();

    [unroll]
    for (uint s = 32u; s > 0u; s >>= 1u)
    {
        if (tid < s) s_partial[tid] += s_partial[tid + s];
        GroupMemoryBarrierWithGroupSync();
    }

    if (tid == 0u)
    {
        OutputY[row] = s_partial[0];
    }
}

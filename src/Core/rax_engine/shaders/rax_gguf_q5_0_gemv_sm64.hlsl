// RA-X-3.2 Official GGUF Q5_0 x Q8_0 GEMV Compute Shader (Shader Model 6.4 — Xbox Series S RDNA 2 DP4A)
//
// Engineering Notes (Verified on Xbox Series S SraKmd_arden, fixed Wave64: wave_lane_count_min/max = 64):
//   - [numthreads(32, 1, 1)] runs on half a Wave64 (28/64 active lanes on K=896), but avoids the 5 LDS
//     barriers required by 2-row/Wave64 — controlled Xbox A/B testing proved +2.0% faster prefill on Q5_0
//     with zero-barrier WaveActiveSum vs 2-row LDS.
//   - 2 vectorized loads (Load4 + Load2) per 22-byte block instead of 6 scalar/Load2 calls
//   - SM 6.0+ compliant WaveActiveSum reduction (0 barriers & 0 LDS on RDNA 2 Wave64)

ByteAddressBuffer WeightsQ5_0 : register(t0);
ByteAddressBuffer InputQ8 : register(t1);
RWStructuredBuffer<float> OutputY : register(u0);

cbuffer GemvParams : register(b0)
{
    uint M;            // output rows
    uint K;            // inner dimension (multiple of 32)
    uint BlocksPerRow; // K / 32
    uint RowBytes;     // BlocksPerRow * 22
};

groupshared float s_wave[4];

uint unpack_q5_4(uint q, uint qh, uint nibbleShift, uint bitBase)
{
    int q0 = (int)(((q >> (0u  + nibbleShift)) & 0xFu) | (((qh >> (bitBase + 0u)) & 1u) << 4u)) - 16;
    int q1 = (int)(((q >> (8u  + nibbleShift)) & 0xFu) | (((qh >> (bitBase + 1u)) & 1u) << 4u)) - 16;
    int q2 = (int)(((q >> (16u + nibbleShift)) & 0xFu) | (((qh >> (bitBase + 2u)) & 1u) << 4u)) - 16;
    int q3 = (int)(((q >> (24u + nibbleShift)) & 0xFu) | (((qh >> (bitBase + 3u)) & 1u) << 4u)) - 16;
    return ((uint)(q0 & 0xFF))
         | ((uint)(q1 & 0xFF) << 8u)
         | ((uint)(q2 & 0xFF) << 16u)
         | ((uint)(q3 & 0xFF) << 24u);
}

[numthreads(32, 1, 1)]
void main(uint3 gid : SV_GroupID, uint3 gtid : SV_GroupThreadID)
{
    uint row = gid.x;
    if (row >= M) return;

    uint tid = gtid.x;
    uint rowBase = row * RowBytes;
    float sum = 0.0f;

    [loop]
    for (uint b = tid; b < BlocksPerRow; b += 32u)
    {
        uint off = rowBase + b * 22u;
        uint aligned = off & ~3u;
        uint4 a = WeightsQ5_0.Load4(aligned);
        uint2 b2 = WeightsQ5_0.Load2(aligned + 16u);

        float wScale;
        uint qh, q0, q1, q2, q3;
        if ((off & 2u) == 0u)
        {
            wScale = f16tof32(a.x & 0xFFFFu);
            qh = (a.x >> 16u) | (a.y << 16u);
            q0 = (a.y >> 16u) | (a.z << 16u);
            q1 = (a.z >> 16u) | (a.w << 16u);
            q2 = (a.w >> 16u) | (b2.x << 16u);
            q3 = (b2.x >> 16u) | (b2.y << 16u);
        }
        else
        {
            wScale = f16tof32(a.x >> 16u);
            qh = a.y;
            q0 = a.z;
            q1 = a.w;
            q2 = b2.x;
            q3 = b2.y;
        }

        uint xOff = b * 36u;
        float xScale = asfloat(InputQ8.Load(xOff));
        uint4 xLo = InputQ8.Load4(xOff + 4u);
        uint4 xHi = InputQ8.Load4(xOff + 20u);

        int acc = 0;
        acc = dot4add_i8packed(unpack_q5_4(q0, qh, 0u,  0u), xLo.x, acc);
        acc = dot4add_i8packed(unpack_q5_4(q1, qh, 0u,  4u), xLo.y, acc);
        acc = dot4add_i8packed(unpack_q5_4(q2, qh, 0u,  8u), xLo.z, acc);
        acc = dot4add_i8packed(unpack_q5_4(q3, qh, 0u, 12u), xLo.w, acc);
        acc = dot4add_i8packed(unpack_q5_4(q0, qh, 4u, 16u), xHi.x, acc);
        acc = dot4add_i8packed(unpack_q5_4(q1, qh, 4u, 20u), xHi.y, acc);
        acc = dot4add_i8packed(unpack_q5_4(q2, qh, 4u, 24u), xHi.z, acc);
        acc = dot4add_i8packed(unpack_q5_4(q3, qh, 4u, 28u), xHi.w, acc);

        sum += (wScale * xScale) * (float)acc;
    }

    float wSum = WaveActiveSum(sum);
    uint wSize = WaveGetLaneCount();
    if (wSize >= 32u)
    {
        if (tid == 0u) OutputY[row] = wSum;
    }
    else
    {
        uint numWaves = 32u / wSize;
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

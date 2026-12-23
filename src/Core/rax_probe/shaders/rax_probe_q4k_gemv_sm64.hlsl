// RA-X-1 Quantized Q4_K-style 256-weight Super-Block DP4A GEMV Shader (Shader Model 6.4)
// Evaluates asymmetric 4-bit super-blocks (256 weights / 160 bytes: 8 sub-blocks of 32 weights,
// each with fp32 scale + fp32 min + 16 packed bytes) against Q8_0 activations using hardware
// `dot4add_i8packed` (4x int8 MAC per instruction).
// Measures whether super-block amortization improves effective bandwidth over flat Q4_0.

ByteAddressBuffer WeightsQ4K : register(t0);
ByteAddressBuffer InputQ8 : register(t1);
RWStructuredBuffer<float> OutputY : register(u0);

cbuffer GemvParams : register(b0)
{
    uint M;
    uint K;               // multiple of 256
    uint SuperBlocksPerRow; // K / 256
    uint RowBytes;        // SuperBlocksPerRow * 192
};

// Super-block layout (192 bytes for 256 weights = 6.0 bits/weight effective with fp32 metadata;
// 8 sub-blocks x 24 bytes: [0..3] scale, [4..7] min, [8..23] 16 bytes = 32 unsigned 4-bit nibbles)
groupshared float s_partial[64];

uint unpack4_u4_to_i8(uint halfword)
{
    uint q0 = (halfword >>  0u) & 0xFu;
    uint q1 = (halfword >>  4u) & 0xFu;
    uint q2 = (halfword >>  8u) & 0xFu;
    uint q3 = (halfword >> 12u) & 0xFu;
    return q0 | (q1 << 8u) | (q2 << 16u) | (q3 << 24u);
}

[numthreads(64, 1, 1)]
void main(uint3 gid : SV_GroupID, uint3 gtid : SV_GroupThreadID)
{
    uint row = gid.x;
    if (row >= M) return;

    uint tid = gtid.x;
    uint rowBase = row * RowBytes;
    float sum = 0.0f;

    // 8 sub-blocks per super-block -> parallelize across all sub-blocks (K / 32)
    uint totalSubBlocks = SuperBlocksPerRow * 8u;
    [loop]
    for (uint sb = tid; sb < totalSubBlocks; sb += 64u)
    {
        uint wOff = rowBase + sb * 24u;
        uint2 meta = WeightsQ4K.Load2(wOff);
        float wScale = asfloat(meta.x);
        float wMin = asfloat(meta.y);
        uint4 wPacked = WeightsQ4K.Load4(wOff + 8u);

        uint xOff = sb * 36u;
        float xScale = asfloat(InputQ8.Load(xOff));
        uint4 xLo = InputQ8.Load4(xOff + 4u);
        uint4 xHi = InputQ8.Load4(xOff + 20u);

        int dotQ = 0;
        dotQ = dot4add_i8packed(unpack4_u4_to_i8(wPacked.x & 0xFFFFu), xLo.x, dotQ);
        dotQ = dot4add_i8packed(unpack4_u4_to_i8(wPacked.x >> 16u),    xLo.y, dotQ);
        dotQ = dot4add_i8packed(unpack4_u4_to_i8(wPacked.y & 0xFFFFu), xLo.z, dotQ);
        dotQ = dot4add_i8packed(unpack4_u4_to_i8(wPacked.y >> 16u),    xLo.w, dotQ);
        dotQ = dot4add_i8packed(unpack4_u4_to_i8(wPacked.z & 0xFFFFu), xHi.x, dotQ);
        dotQ = dot4add_i8packed(unpack4_u4_to_i8(wPacked.z >> 16u),    xHi.y, dotQ);
        dotQ = dot4add_i8packed(unpack4_u4_to_i8(wPacked.w & 0xFFFFu), xHi.z, dotQ);
        dotQ = dot4add_i8packed(unpack4_u4_to_i8(wPacked.w >> 16u),    xHi.w, dotQ);

        // Sum of x_q for the asymmetric min term: dot(1, x_q) via DP4A with 0x01010101
        int sumX = 0;
        const uint ones = 0x01010101u;
        sumX = dot4add_i8packed(ones, xLo.x, sumX);
        sumX = dot4add_i8packed(ones, xLo.y, sumX);
        sumX = dot4add_i8packed(ones, xLo.z, sumX);
        sumX = dot4add_i8packed(ones, xLo.w, sumX);
        sumX = dot4add_i8packed(ones, xHi.x, sumX);
        sumX = dot4add_i8packed(ones, xHi.y, sumX);
        sumX = dot4add_i8packed(ones, xHi.z, sumX);
        sumX = dot4add_i8packed(ones, xHi.w, sumX);

        sum += xScale * (wScale * (float)dotQ - wMin * (float)sumX);
    }

    s_partial[tid] = sum;
    GroupMemoryBarrierWithGroupSync();

    [unroll]
    for (uint s = 32u; s > 0u; s >>= 1u)
    {
        if (tid < s) s_partial[tid] += s_partial[tid + s];
        GroupMemoryBarrierWithGroupSync();
    }

    if (tid == 0)
    {
        OutputY[row] = s_partial[0];
    }
}

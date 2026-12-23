// RA-X-2.2 Official GGUF Q5_0 x Q8_0 GEMV Compute Shader (Shader Model 6.4 — Xbox Series S RDNA 2 DP4A)
//
// Exact GGML/GGUF `block_q5_0` binary layout (22 bytes per 32 weights):
//   [0..1]   uint16 d      (IEEE-754 binary16 scale)
//   [2..5]   uint8  qh[4]  (32 high bits: bit j = high bit of weight j)
//   [6..21]  uint8  qs[16] (low 4 bits: nibble j = weight j & 0xF, element 16+j uses high nibble)
//   weight[j]    = d * (((qs low nibble j)  | (((qh >> j)       & 1) << 4)) - 16)
//   weight[16+j] = d * (((qs high nibble j) | (((qh >> (16+j))  & 1) << 4)) - 16)
//
// 22 bytes is 2-byte aligned; all loads use aligned 32-bit helpers with zero unaligned access.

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

groupshared float s_partial[64];

uint load_u16_even(uint byteOff)
{
    uint aligned = byteOff & ~3u;
    uint w = WeightsQ5_0.Load(aligned);
    return ((byteOff & 3u) == 0u) ? (w & 0xFFFFu) : (w >> 16u);
}

uint load_u32_even(uint byteOff)
{
    uint aligned = byteOff & ~3u;
    if ((byteOff & 2u) == 0u)
    {
        return WeightsQ5_0.Load(aligned);
    }
    uint2 pair = WeightsQ5_0.Load2(aligned);
    return (pair.x >> 16u) | (pair.y << 16u);
}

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

[numthreads(64, 1, 1)]
void main(uint3 gid : SV_GroupID, uint3 gtid : SV_GroupThreadID)
{
    uint row = gid.x;
    if (row >= M) return;

    uint tid = gtid.x;
    uint rowBase = row * RowBytes;
    float sum = 0.0f;

    [loop]
    for (uint b = tid; b < BlocksPerRow; b += 64u)
    {
        uint off = rowBase + b * 22u;
        float wScale = f16tof32(load_u16_even(off));
        uint qh = load_u32_even(off + 2u);
        uint q0 = load_u32_even(off + 6u);
        uint q1 = load_u32_even(off + 10u);
        uint q2 = load_u32_even(off + 14u);
        uint q3 = load_u32_even(off + 18u);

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

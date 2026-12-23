// RA-X-2.2 Official GGUF Q8_0 x Q8_0 GEMV Compute Shader (Shader Model 6.4 — Xbox Series S RDNA 2 DP4A)
//
// Exact GGML/GGUF `block_q8_0` binary layout (34 bytes per 32 weights):
//   [0..1]   uint16 d      (IEEE-754 binary16 scale)
//   [2..33]  int8   qs[32]
//
// 34 bytes is 2-byte aligned; all loads use aligned 32-bit helpers with zero unaligned access.

ByteAddressBuffer WeightsQ8_0 : register(t0);
ByteAddressBuffer InputQ8 : register(t1);
RWStructuredBuffer<float> OutputY : register(u0);

cbuffer GemvParams : register(b0)
{
    uint M;            // output rows
    uint K;            // inner dimension (multiple of 32)
    uint BlocksPerRow; // K / 32
    uint RowBytes;     // BlocksPerRow * 34
};

groupshared float s_partial[64];

uint load_u16_even(uint byteOff)
{
    uint aligned = byteOff & ~3u;
    uint w = WeightsQ8_0.Load(aligned);
    return ((byteOff & 3u) == 0u) ? (w & 0xFFFFu) : (w >> 16u);
}

uint load_u32_even(uint byteOff)
{
    uint aligned = byteOff & ~3u;
    if ((byteOff & 2u) == 0u)
    {
        return WeightsQ8_0.Load(aligned);
    }
    uint2 pair = WeightsQ8_0.Load2(aligned);
    return (pair.x >> 16u) | (pair.y << 16u);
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
        uint off = rowBase + b * 34u;
        float wScale = f16tof32(load_u16_even(off));

        uint w0 = load_u32_even(off + 2u);
        uint w1 = load_u32_even(off + 6u);
        uint w2 = load_u32_even(off + 10u);
        uint w3 = load_u32_even(off + 14u);
        uint w4 = load_u32_even(off + 18u);
        uint w5 = load_u32_even(off + 22u);
        uint w6 = load_u32_even(off + 26u);
        uint w7 = load_u32_even(off + 30u);

        uint xOff = b * 36u;
        float xScale = asfloat(InputQ8.Load(xOff));
        uint4 xLo = InputQ8.Load4(xOff + 4u);
        uint4 xHi = InputQ8.Load4(xOff + 20u);

        int acc = 0;
        acc = dot4add_i8packed(w0, xLo.x, acc);
        acc = dot4add_i8packed(w1, xLo.y, acc);
        acc = dot4add_i8packed(w2, xLo.z, acc);
        acc = dot4add_i8packed(w3, xLo.w, acc);
        acc = dot4add_i8packed(w4, xHi.x, acc);
        acc = dot4add_i8packed(w5, xHi.y, acc);
        acc = dot4add_i8packed(w6, xHi.z, acc);
        acc = dot4add_i8packed(w7, xHi.w, acc);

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

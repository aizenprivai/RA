// RA-X-2 Official GGUF Q4_0 x Q8_0 GEMV Compute Shader (Shader Model 6.4 — Xbox Series S RDNA 2 DP4A)
//
// Exact GGML/GGUF `block_q4_0` binary layout (18 bytes per 32 weights):
//   [0..1]   uint16 d  (IEEE-754 binary16 scale)
//   [2..17]  uint8 qs[16]
//            weight[0..15]  = (qs[0..15] & 0x0F) - 8   (LOW nibbles)
//            weight[16..31] = (qs[0..15] >> 4)   - 8   (HIGH nibbles)
//
// Input activation `RaxQ8Block` (36 bytes per 32 activations):
//   [0..3]   float d
//   [4..35]  int8 qs[32] (8 uint32 words: xLo.xyzw = elements 0..15, xHi.xyzw = elements 16..31)
//
// Note: Because 18 bytes is 2-byte aligned (not always 4-byte aligned), odd blocks start at +2 mod 4.
// We perform aligned 32-bit loads and shift cleanly with zero unaligned access!

ByteAddressBuffer WeightsQ4_0 : register(t0);
ByteAddressBuffer InputQ8 : register(t1);
RWStructuredBuffer<float> OutputY : register(u0);

cbuffer GemvParams : register(b0)
{
    uint M;            // output rows
    uint K;            // inner dimension (multiple of 32)
    uint BlocksPerRow; // K / 32
    uint RowBytes;     // BlocksPerRow * 18
};

groupshared float s_partial[64];

// Extract 4 low nibbles from a uint32 containing 4 qs bytes -> 4 signed int8 lanes (-8..+7)
uint unpack_low4(uint qs4)
{
    int q0 = (int)((qs4 >>  0u) & 0xFu) - 8;
    int q1 = (int)((qs4 >>  8u) & 0xFu) - 8;
    int q2 = (int)((qs4 >> 16u) & 0xFu) - 8;
    int q3 = (int)((qs4 >> 24u) & 0xFu) - 8;
    return ((uint)(q0 & 0xFF))
         | ((uint)(q1 & 0xFF) << 8u)
         | ((uint)(q2 & 0xFF) << 16u)
         | ((uint)(q3 & 0xFF) << 24u);
}

// Extract 4 high nibbles from a uint32 containing 4 qs bytes -> 4 signed int8 lanes (-8..+7)
uint unpack_high4(uint qs4)
{
    int q0 = (int)((qs4 >>  4u) & 0xFu) - 8;
    int q1 = (int)((qs4 >> 12u) & 0xFu) - 8;
    int q2 = (int)((qs4 >> 20u) & 0xFu) - 8;
    int q3 = (int)((qs4 >> 28u) & 0xFu) - 8;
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
        uint byteOff = rowBase + b * 18u;
        uint aligned = byteOff & ~3u;
        uint rem = byteOff & 3u; // either 0 or 2 since 18 is even

        uint4 w0 = WeightsQ4_0.Load4(aligned);
        uint2 w1 = WeightsQ4_0.Load2(aligned + 16u);

        uint dHalf;
        uint q0, q1, q2, q3;

        if (rem == 0u)
        {
            // Layout in words: w0.x = [d:16 | qs0..1:16], w0.y = [qs2..5], w0.z = [qs6..9], w0.w = [qs10..13], w1.x = [qs14..15 | next]
            dHalf = w0.x & 0xFFFFu;
            q0 = (w0.x >> 16u) | (w0.y << 16u);
            q1 = (w0.y >> 16u) | (w0.z << 16u);
            q2 = (w0.z >> 16u) | (w0.w << 16u);
            q3 = (w0.w >> 16u) | (w1.x << 16u);
        }
        else
        {
            // rem == 2: w0.x = [prev:16 | d:16], w0.y = [qs0..3], w0.z = [qs4..7], w0.w = [qs8..11], w1.x = [qs12..15]
            dHalf = w0.x >> 16u;
            q0 = w0.y;
            q1 = w0.z;
            q2 = w0.w;
            q3 = w1.x;
        }

        float wScale = f16tof32(dHalf);

        uint xOff = b * 36u;
        float xScale = asfloat(InputQ8.Load(xOff));
        uint4 xLo = InputQ8.Load4(xOff + 4u);
        uint4 xHi = InputQ8.Load4(xOff + 20u);

        int acc = 0;
        // Low nibbles -> elements 0..15 (xLo)
        acc = dot4add_i8packed(unpack_low4(q0), xLo.x, acc);
        acc = dot4add_i8packed(unpack_low4(q1), xLo.y, acc);
        acc = dot4add_i8packed(unpack_low4(q2), xLo.z, acc);
        acc = dot4add_i8packed(unpack_low4(q3), xLo.w, acc);
        // High nibbles -> elements 16..31 (xHi)
        acc = dot4add_i8packed(unpack_high4(q0), xHi.x, acc);
        acc = dot4add_i8packed(unpack_high4(q1), xHi.y, acc);
        acc = dot4add_i8packed(unpack_high4(q2), xHi.z, acc);
        acc = dot4add_i8packed(unpack_high4(q3), xHi.w, acc);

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

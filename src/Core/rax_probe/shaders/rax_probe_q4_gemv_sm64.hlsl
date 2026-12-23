// RA-X-0 Quantized Q4_0 x Q8_0 GEMV Compute Shader (Shader Model 6.4 — Xbox Series S RDNA 2 DP4A path)
// Uses hardware `dot4add_i8packed` (4x int8 multiply-accumulate in 1 instruction)
// matching the quantized dot-product strategy proven optimal for Xbox Series S RDNA 2.
//
// Weight block (20 bytes / 32 weights): float scale + 16 bytes (32 x int4 nibbles, bias -8)
// Input  block (36 bytes / 32 acts):    float scale + 32 x int8 quantized activations (8 uint32 words)

ByteAddressBuffer WeightsQ4 : register(t0);
ByteAddressBuffer InputQ8 : register(t1);
RWStructuredBuffer<float> OutputY : register(u0);

cbuffer GemvParams : register(b0)
{
    uint M;
    uint K;
    uint BlocksPerRow;
    uint RowBytes;
};

groupshared float s_partial[64];

// Unpack 2 low/high nibbles from 16 bits into 4 signed int8 lanes packed in a uint32.
uint unpack4_i4_to_i8(uint halfword)
{
    int q0 = (int)((halfword >>  0u) & 0xFu) - 8;
    int q1 = (int)((halfword >>  4u) & 0xFu) - 8;
    int q2 = (int)((halfword >>  8u) & 0xFu) - 8;
    int q3 = (int)((halfword >> 12u) & 0xFu) - 8;
    return ((uint)(q0 & 0xFF))
         | ((uint)(q1 & 0xFF) << 8u)
         | ((uint)(q2 & 0xFF) << 16u)
         | ((uint)(q3 & 0xFF) << 24u);
}

[numthreads(64, 1, 1)]
void main(uint3 gid : SV_GroupID, uint3 gtid : SV_GroupThreadID)
{
    uint row = gid.x;
    if (row >= M)
    {
        return;
    }

    uint tid = gtid.x;
    uint rowBase = row * RowBytes;
    float sum = 0.0f;

    [loop]
    for (uint b = tid; b < BlocksPerRow; b += 64)
    {
        uint wOff = rowBase + b * 20u;
        float wScale = asfloat(WeightsQ4.Load(wOff));
        uint4 wPacked = WeightsQ4.Load4(wOff + 4u);

        uint xOff = b * 36u;
        float xScale = asfloat(InputQ8.Load(xOff));
        uint4 xLo = InputQ8.Load4(xOff + 4u);
        uint4 xHi = InputQ8.Load4(xOff + 20u);

        int acc = 0;
        acc = dot4add_i8packed(unpack4_i4_to_i8(wPacked.x & 0xFFFFu), xLo.x, acc);
        acc = dot4add_i8packed(unpack4_i4_to_i8(wPacked.x >> 16u),    xLo.y, acc);
        acc = dot4add_i8packed(unpack4_i4_to_i8(wPacked.y & 0xFFFFu), xLo.z, acc);
        acc = dot4add_i8packed(unpack4_i4_to_i8(wPacked.y >> 16u),    xLo.w, acc);
        acc = dot4add_i8packed(unpack4_i4_to_i8(wPacked.z & 0xFFFFu), xHi.x, acc);
        acc = dot4add_i8packed(unpack4_i4_to_i8(wPacked.z >> 16u),    xHi.y, acc);
        acc = dot4add_i8packed(unpack4_i4_to_i8(wPacked.w & 0xFFFFu), xHi.z, acc);
        acc = dot4add_i8packed(unpack4_i4_to_i8(wPacked.w >> 16u),    xHi.w, acc);

        sum += (wScale * xScale) * (float)acc;
    }

    s_partial[tid] = sum;
    GroupMemoryBarrierWithGroupSync();

    [unroll]
    for (uint s = 32; s > 0; s >>= 1)
    {
        if (tid < s)
        {
            s_partial[tid] += s_partial[tid + s];
        }
        GroupMemoryBarrierWithGroupSync();
    }

    if (tid == 0)
    {
        OutputY[row] = s_partial[0];
    }
}

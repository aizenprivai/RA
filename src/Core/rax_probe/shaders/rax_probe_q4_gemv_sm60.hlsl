// RA-X-0 Quantized Q4_0 GEMV Compute Shader (Shader Model 6.0 universal path)
// Block format (20 bytes per 32 weights):
//   [0..3]  float scale
//   [4..19] 16 bytes = 32 packed signed int4 weights (low nibble first, bias -8)
// Computes Y[row] = sum_k dequant(W_q4[row, k]) * X[k]
// One threadgroup (64 threads) computes 1 output row with tree reduction in groupshared memory.

ByteAddressBuffer WeightsQ4 : register(t0);
StructuredBuffer<float> InputX : register(t1);
RWStructuredBuffer<float> OutputY : register(u0);

cbuffer GemvParams : register(b0)
{
    uint M;          // output rows
    uint K;          // inner dimension (multiple of 32)
    uint BlocksPerRow; // K / 32
    uint RowBytes;   // BlocksPerRow * 20
};

groupshared float s_partial[64];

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
        uint off = rowBase + b * 20u;
        float scale = asfloat(WeightsQ4.Load(off));
        uint4 packed = WeightsQ4.Load4(off + 4u);
        uint xBase = b * 32u;

        float blockSum = 0.0f;

        // Unpack 4 uint32 words = 16 bytes = 32 nibbles
        [unroll]
        for (uint w = 0; w < 4; ++w)
        {
            uint word = (w == 0) ? packed.x : ((w == 1) ? packed.y : ((w == 2) ? packed.z : packed.w));
            uint baseK = xBase + w * 8u;
            [unroll]
            for (uint n = 0; n < 8; ++n)
            {
                int q = (int)((word >> (n * 4u)) & 0xFu) - 8;
                blockSum += (float)q * InputX[baseK + n];
            }
        }
        sum += scale * blockSum;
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

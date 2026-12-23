// RA-X-3.2 Official GGUF Q8_0 x Q8_0 GEMV Compute Shader (Shader Model 6.4 — Xbox Series S RDNA 2 DP4A)
//
// Combined proven winner for large Q8_0 matrices (e.g. 151,936-row LM Head):
//   - 2 rows per Wave64 (32 lanes/row -> 56/64 = 87.5% active lanes on K=896, 2x fewer wave launches)
//   - 3 vectorized loads (Load4 + Load4 + Load) per 34-byte block
//   - SM 6.4 spec-compliant 5-step LDS reduction per 32-lane half (zero non-uniform WaveReadLaneAt)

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

[numthreads(64, 1, 1)]
void main(uint3 gid : SV_GroupID, uint3 gtid : SV_GroupThreadID)
{
    uint tid = gtid.x;
    uint row = (gid.x << 1u) + (tid >> 5u);
    uint lane = tid & 31u;
    float sum = 0.0f;

    if (row < M)
    {
        uint rowBase = row * RowBytes;

        [loop]
        for (uint b = lane; b < BlocksPerRow; b += 32u)
        {
            uint off = rowBase + b * 34u;
            uint aligned = off & ~3u;
            uint4 a = WeightsQ8_0.Load4(aligned);
            uint4 b4 = WeightsQ8_0.Load4(aligned + 16u);
            uint c = WeightsQ8_0.Load(aligned + 32u);

            float wScale;
            uint w0, w1, w2, w3, w4, w5, w6, w7;
            if ((off & 2u) == 0u)
            {
                wScale = f16tof32(a.x & 0xFFFFu);
                w0 = (a.x >> 16u) | (a.y << 16u);
                w1 = (a.y >> 16u) | (a.z << 16u);
                w2 = (a.z >> 16u) | (a.w << 16u);
                w3 = (a.w >> 16u) | (b4.x << 16u);
                w4 = (b4.x >> 16u) | (b4.y << 16u);
                w5 = (b4.y >> 16u) | (b4.z << 16u);
                w6 = (b4.z >> 16u) | (b4.w << 16u);
                w7 = (b4.w >> 16u) | (c << 16u);
            }
            else
            {
                wScale = f16tof32(a.x >> 16u);
                w0 = a.y;
                w1 = a.z;
                w2 = a.w;
                w3 = b4.x;
                w4 = b4.y;
                w5 = b4.z;
                w6 = b4.w;
                w7 = c;
            }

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
    }

    s_partial[tid] = sum;
    GroupMemoryBarrierWithGroupSync();

    [unroll]
    for (uint s = 16u; s > 0u; s >>= 1u)
    {
        if (lane < s) s_partial[tid] += s_partial[tid + s];
        GroupMemoryBarrierWithGroupSync();
    }

    if (lane == 0u && row < M)
    {
        OutputY[row] = s_partial[tid];
    }
}

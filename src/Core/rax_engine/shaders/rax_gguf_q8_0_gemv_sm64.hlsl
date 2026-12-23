// RA-X-3.1 Official GGUF Q8_0 x Q8_0 GEMV Compute Shader (Shader Model 6.4 — Xbox Series S RDNA 2 DP4A)
//
// Optimizations vs RA-X-2.2:
//   - [numthreads(32, 1, 1)] native RDNA 2 Wave32 workgroup (28/32 = 87.5% active lanes on K=896 vs 43.75%)
//   - 3 vectorized loads (Load4 + Load4 + Load) per 34-byte block instead of 9 scalar/Load2 calls
//   - SM 6.0+ compliant WaveActiveSum reduction (0 barriers & 0 LDS on RDNA 2 Wave32/Wave64)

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

groupshared float s_wave[4];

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

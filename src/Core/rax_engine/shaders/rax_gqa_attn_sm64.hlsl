// RA-X-3.2 Zero-Barrier Wave64 Register-Resident Grouped-Query Attention (cs_6_4)
//
// Audit Fix for Long-Context Scaling (pos = 512..2048):
//   - Previously, each step t=0..Pos executed 7 GroupMemoryBarrierWithGroupSync() calls
//     (260,568 serial barriers/token at pos=1551 across 24 layers!).
//   - On Xbox Series S fixed Wave64 (WaveGetLaneCount() == 64):
//       * Q[h] and output accumulators live in per-thread registers (up to 4 floats/lane = HeadDim <= 256)
//       * Dot product uses hardware WaveActiveSum(partial) -> ZERO barriers inside the entire t=0..Pos loop!
//       * Every lane updates identical scalar online-softmax state (maxScore, sumExp, alpha, beta) in registers!
//   - Sub-64 wave GPUs (e.g. Intel UHD SIMD16 desktop self-test) use a clean 2-barrier LDS fallback.

RWStructuredBuffer<float> OutXb : register(u0);
RWStructuredBuffer<float> QBuf : register(u1);
RWStructuredBuffer<float> KeyCache : register(u2);
RWStructuredBuffer<float> ValCache : register(u3);

cbuffer AttnParams : register(b0)
{
    uint NHeads;
    uint NKvHeads;
    uint HeadDim;
    uint Pos;
    uint MaxCtx;
    uint LayerIdx;
    uint KvDim;
    uint Pad0;
};

groupshared float s_wave[8];

[numthreads(64, 1, 1)]
void main(uint3 gid : SV_GroupID, uint3 gtid : SV_GroupThreadID)
{
    uint h = gid.x;
    if (h >= NHeads) return;
    uint tid = gtid.x;

    uint kvMul = NHeads / NKvHeads;
    uint kvh = h / kvMul;
    uint qBase = h * HeadDim;
    uint layerBase = LayerIdx * MaxCtx * KvDim;
    float invSqrtHead = 1.0f / sqrt((float)HeadDim);
    uint wSize = WaveGetLaneCount();

    // Register-resident Q[h] slice and running output slice (HeadDim <= 256 -> at most 4 elements per thread)
    float q0 = (tid + 0u   < HeadDim) ? QBuf[qBase + tid + 0u]   : 0.0f;
    float q1 = (tid + 64u  < HeadDim) ? QBuf[qBase + tid + 64u]  : 0.0f;
    float q2 = (tid + 128u < HeadDim) ? QBuf[qBase + tid + 128u] : 0.0f;
    float q3 = (tid + 192u < HeadDim) ? QBuf[qBase + tid + 192u] : 0.0f;

    float o0 = 0.0f, o1 = 0.0f, o2 = 0.0f, o3 = 0.0f;
    float maxScore = -1e30f;
    float sumExp = 0.0f;

    [loop]
    for (uint t = 0u; t <= Pos; ++t)
    {
        uint kvBase = layerBase + t * KvDim + kvh * HeadDim;

        float partial = 0.0f;
        if (tid + 0u   < HeadDim) partial += q0 * KeyCache[kvBase + tid + 0u];
        if (tid + 64u  < HeadDim) partial += q1 * KeyCache[kvBase + tid + 64u];
        if (tid + 128u < HeadDim) partial += q2 * KeyCache[kvBase + tid + 128u];
        if (tid + 192u < HeadDim) partial += q3 * KeyCache[kvBase + tid + 192u];

        float dotVal = WaveActiveSum(partial);
        if (wSize < 64u)
        {
            uint numWaves = 64u / wSize;
            if (WaveIsFirstLane()) s_wave[tid / wSize] = dotVal;
            GroupMemoryBarrierWithGroupSync();
            dotVal = 0.0f;
            for (uint w = 0u; w < numWaves; ++w) dotVal += s_wave[w];
            GroupMemoryBarrierWithGroupSync();
        }

        float score = dotVal * invSqrtHead;
        float newMax = max(maxScore, score);
        float alpha = exp(maxScore - newMax);
        float beta = exp(score - newMax);

        if (tid + 0u   < HeadDim) o0 = o0 * alpha + beta * ValCache[kvBase + tid + 0u];
        if (tid + 64u  < HeadDim) o1 = o1 * alpha + beta * ValCache[kvBase + tid + 64u];
        if (tid + 128u < HeadDim) o2 = o2 * alpha + beta * ValCache[kvBase + tid + 128u];
        if (tid + 192u < HeadDim) o3 = o3 * alpha + beta * ValCache[kvBase + tid + 192u];

        sumExp = sumExp * alpha + beta;
        maxScore = newMax;
    }

    float invSum = (sumExp > 1e-30f) ? (1.0f / sumExp) : 0.0f;
    if (tid + 0u   < HeadDim) OutXb[qBase + tid + 0u]   = o0 * invSum;
    if (tid + 64u  < HeadDim) OutXb[qBase + tid + 64u]  = o1 * invSum;
    if (tid + 128u < HeadDim) OutXb[qBase + tid + 128u] = o2 * invSum;
    if (tid + 192u < HeadDim) OutXb[qBase + tid + 192u] = o3 * invSum;
}

// RA-X-3.0 Grouped-Query Attention (GQA) Compute Shader (cs_6_4)
// One threadgroup (64 threads) per query head h (Dispatch(NHeads, 1, 1)).
// Uses online softmax so it supports arbitrary Pos up to MaxCtx with zero scratch buffer!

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

groupshared float s_q[256];
groupshared float s_dot[64];
groupshared float s_maxScore;
groupshared float s_sumExp;
groupshared float s_out[256];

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

    // Load Q[h] into groupshared and zero output accumulator
    for (uint d = tid; d < HeadDim; d += 64u)
    {
        s_q[d] = QBuf[qBase + d];
        s_out[d] = 0.0f;
    }
    if (tid == 0u)
    {
        s_maxScore = -1e30f;
        s_sumExp = 0.0f;
    }
    GroupMemoryBarrierWithGroupSync();

    // Online softmax over t = 0..Pos
    [loop]
    for (uint t = 0u; t <= Pos; ++t)
    {
        uint kvBase = layerBase + t * KvDim + kvh * HeadDim;

        // Parallel dot product Q[h] . K[t, kvh]
        float partial = 0.0f;
        for (uint d = tid; d < HeadDim; d += 64u)
        {
            partial += s_q[d] * KeyCache[kvBase + d];
        }
        s_dot[tid] = partial;
        GroupMemoryBarrierWithGroupSync();

        [unroll]
        for (uint stride = 32u; stride > 0u; stride >>= 1u)
        {
            if (tid < stride) s_dot[tid] += s_dot[tid + stride];
            GroupMemoryBarrierWithGroupSync();
        }

        float score = s_dot[0] * invSqrtHead;
        float prevMax = s_maxScore;
        float newMax = max(prevMax, score);
        float alpha = exp(prevMax - newMax);
        float beta = exp(score - newMax);

        // Update running weighted output in parallel
        for (uint d = tid; d < HeadDim; d += 64u)
        {
            s_out[d] = s_out[d] * alpha + beta * ValCache[kvBase + d];
        }

        if (tid == 0u)
        {
            s_sumExp = s_sumExp * alpha + beta;
            s_maxScore = newMax;
        }
        GroupMemoryBarrierWithGroupSync();
    }

    float invSum = (s_sumExp > 1e-30f) ? (1.0f / s_sumExp) : 0.0f;
    for (uint d = tid; d < HeadDim; d += 64u)
    {
        OutXb[qBase + d] = s_out[d] * invSum;
    }
}

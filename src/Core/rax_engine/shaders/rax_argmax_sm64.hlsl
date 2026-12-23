// RA-X-3.1 Two-Pass GPU Argmax Shader (cs_6_4)
// Mode 0 (Pass 1): Dispatch(256, 1, 1) reduces InLogits[0..VocabSize-1] -> PartialVal[0..255], PartialIdx[0..255]
// Mode 1 (Pass 2): Dispatch(1, 1, 1)   reduces PartialVal/Idx[0..NumPartials-1] -> OutToken[0] (4 bytes!)

RWStructuredBuffer<float> InLogits : register(u0);
RWStructuredBuffer<float> PartialVal : register(u1);
RWStructuredBuffer<uint> PartialIdx : register(u2);
RWStructuredBuffer<uint> OutToken : register(u3);

cbuffer ArgmaxParams : register(b0)
{
    uint Count;       // Pass 1: VocabSize; Pass 2: NumPartials (256)
    uint PassMode;    // 0 = Pass 1, 1 = Pass 2
    uint NumGroups;   // Pass 1: 256
    uint Pad0;
};

groupshared float s_val[64];
groupshared uint s_idx[64];

[numthreads(64, 1, 1)]
void main(uint3 gid : SV_GroupID, uint3 gtid : SV_GroupThreadID)
{
    uint tid = gtid.x;
    float bestVal = -3.402823466e+38f;
    uint bestIdx = 0u;

    if (PassMode == 0u)
    {
        uint stride = NumGroups * 64u;
        uint start = gid.x * 64u + tid;
        [loop]
        for (uint i = start; i < Count; i += stride)
        {
            float v = InLogits[i];
            if (v > bestVal || (v == bestVal && i < bestIdx))
            {
                bestVal = v;
                bestIdx = i;
            }
        }
    }
    else
    {
        [loop]
        for (uint i = tid; i < Count; i += 64u)
        {
            float v = PartialVal[i];
            uint idx = PartialIdx[i];
            if (v > bestVal || (v == bestVal && idx < bestIdx))
            {
                bestVal = v;
                bestIdx = idx;
            }
        }
    }

    s_val[tid] = bestVal;
    s_idx[tid] = bestIdx;
    GroupMemoryBarrierWithGroupSync();

    [unroll]
    for (uint s = 32u; s > 0u; s >>= 1u)
    {
        if (tid < s)
        {
            float ov = s_val[tid + s];
            uint oi = s_idx[tid + s];
            if (ov > s_val[tid] || (ov == s_val[tid] && oi < s_idx[tid]))
            {
                s_val[tid] = ov;
                s_idx[tid] = oi;
            }
        }
        GroupMemoryBarrierWithGroupSync();
    }

    if (tid == 0u)
    {
        if (PassMode == 0u)
        {
            PartialVal[gid.x] = s_val[0];
            PartialIdx[gid.x] = s_idx[0];
        }
        else
        {
            OutToken[0] = s_idx[0];
        }
    }
}

// RA-X-3.0 Fused Bias + RoPE + KV-Cache Store (cs_6_4)
// Applies optional bias and rotary position embedding (Interleaved or NeoX) to Q and K,
// adds optional bias to V, and stores K and V into GPU-resident KV caches at [layer, pos].

StructuredBuffer<float> BiasQ : register(t0);
StructuredBuffer<float> BiasK : register(t1);
StructuredBuffer<float> BiasV : register(t2);
RWStructuredBuffer<float> QBuf : register(u0);
RWStructuredBuffer<float> KBuf : register(u1);
RWStructuredBuffer<float> VBuf : register(u2);
RWStructuredBuffer<float> KeyCache : register(u3);
RWStructuredBuffer<float> ValCache : register(u4);

cbuffer RopeKvParams : register(b0)
{
    uint NHeads;
    uint NKvHeads;
    uint HeadDim;
    uint Pos;
    uint RopeThetaBits;
    uint UseNeox;
    uint HasBias;      // bit0=Q, bit1=K, bit2=V
    uint CacheOffset;  // (layer * maxCtx + pos) * kvDim
};

[numthreads(64, 1, 1)]
void main(uint3 dtid : SV_DispatchThreadID)
{
    uint pairIdx = dtid.x;
    uint halfHead = HeadDim >> 1u;
    uint totalQPairs = NHeads * halfHead;
    uint totalKvPairs = NKvHeads * halfHead;
    float theta = asfloat(RopeThetaBits);

    // 1. Q bias + RoPE
    if (pairIdx < totalQPairs)
    {
        uint h = pairIdx / halfHead;
        uint i = pairIdx - h * halfHead;
        uint idx0, idx1;
        float freqExp;
        if (UseNeox != 0u)
        {
            idx0 = h * HeadDim + i;
            idx1 = idx0 + halfHead;
            freqExp = (2.0f * (float)i) / (float)HeadDim;
        }
        else
        {
            idx0 = h * HeadDim + (i << 1u);
            idx1 = idx0 + 1u;
            freqExp = (2.0f * (float)i) / (float)HeadDim;
        }

        float v0 = QBuf[idx0];
        float v1 = QBuf[idx1];
        if ((HasBias & 1u) != 0u)
        {
            v0 += BiasQ[idx0];
            v1 += BiasQ[idx1];
        }

        float angle = (float)Pos / pow(theta, freqExp);
        float c = cos(angle);
        float s = sin(angle);
        QBuf[idx0] = v0 * c - v1 * s;
        QBuf[idx1] = v0 * s + v1 * c;
    }

    // 2. K bias + RoPE + KeyCache store, and V bias + ValCache store
    if (pairIdx < totalKvPairs)
    {
        uint h = pairIdx / halfHead;
        uint i = pairIdx - h * halfHead;
        uint idx0, idx1;
        float freqExp;
        if (UseNeox != 0u)
        {
            idx0 = h * HeadDim + i;
            idx1 = idx0 + halfHead;
            freqExp = (2.0f * (float)i) / (float)HeadDim;
        }
        else
        {
            idx0 = h * HeadDim + (i << 1u);
            idx1 = idx0 + 1u;
            freqExp = (2.0f * (float)i) / (float)HeadDim;
        }

        float k0 = KBuf[idx0];
        float k1 = KBuf[idx1];
        if ((HasBias & 2u) != 0u)
        {
            k0 += BiasK[idx0];
            k1 += BiasK[idx1];
        }
        float angle = (float)Pos / pow(theta, freqExp);
        float c = cos(angle);
        float s = sin(angle);
        float rk0 = k0 * c - k1 * s;
        float rk1 = k0 * s + k1 * c;
        KBuf[idx0] = rk0;
        KBuf[idx1] = rk1;
        KeyCache[CacheOffset + idx0] = rk0;
        KeyCache[CacheOffset + idx1] = rk1;

        float vv0 = VBuf[idx0];
        float vv1 = VBuf[idx1];
        if ((HasBias & 4u) != 0u)
        {
            vv0 += BiasV[idx0];
            vv1 += BiasV[idx1];
        }
        ValCache[CacheOffset + idx0] = vv0;
        ValCache[CacheOffset + idx1] = vv1;
    }
}

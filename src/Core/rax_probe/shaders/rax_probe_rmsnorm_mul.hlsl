// RA-X-1 Fused RMSNorm + Broadcast Mul Compute Shader (Shader Model 6.0)
// Computes Out[r, i] = (X[r, i] * rsqrt(mean(X[r, :]^2) + eps)) * Weight[i]
// One threadgroup (256 threads) processes one row of width Dim in a single fused GPU pass
// (eliminates intermediate write-back to GDDR6 between RMSNorm and Mul).

StructuredBuffer<float> InputX : register(t0);
StructuredBuffer<float> Weight : register(t1);
RWStructuredBuffer<float> OutputY : register(u0);

cbuffer RmsParams : register(b0)
{
    uint Rows;
    uint Dim;
    float Eps;
    uint Pad0;
};

groupshared float s_sq[256];

[numthreads(256, 1, 1)]
void main(uint3 gid : SV_GroupID, uint3 gtid : SV_GroupThreadID)
{
    uint row = gid.x;
    if (row >= Rows) return;

    uint tid = gtid.x;
    uint baseIdx = row * Dim;

    float partialSq = 0.0f;
    [loop]
    for (uint i = tid; i < Dim; i += 256u)
    {
        float v = InputX[baseIdx + i];
        partialSq += v * v;
    }

    s_sq[tid] = partialSq;
    GroupMemoryBarrierWithGroupSync();

    [unroll]
    for (uint s = 128u; s > 0u; s >>= 1u)
    {
        if (tid < s) s_sq[tid] += s_sq[tid + s];
        GroupMemoryBarrierWithGroupSync();
    }

    float invRms = rsqrt((s_sq[0] / (float)Dim) + Eps);

    [loop]
    for (uint i = tid; i < Dim; i += 256u)
    {
        OutputY[baseIdx + i] = InputX[baseIdx + i] * invRms * Weight[i];
    }
}

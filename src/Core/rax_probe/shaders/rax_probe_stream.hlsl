// RA-X-0 Bandwidth Probe Shader (Shader Model 6.0)
// Measures sustained coalesced 16-byte (uint4) read bandwidth across D3D12 DEFAULT vs UPLOAD heaps.

ByteAddressBuffer InputBuf : register(t0);
RWStructuredBuffer<uint> OutputBuf : register(u0);

cbuffer Params : register(b0)
{
    uint NumVec4; // total number of 16-byte uint4 elements
    uint Stride;  // total threads across grid
    uint Pad0;
    uint Pad1;
};

[numthreads(256, 1, 1)]
void main(uint3 dtid : SV_DispatchThreadID)
{
    uint idx = dtid.x;
    uint4 acc = uint4(0, 0, 0, 0);

    [loop]
    for (uint i = idx; i < NumVec4; i += Stride)
    {
        acc ^= InputBuf.Load4(i << 4);
    }

    uint folded = acc.x ^ acc.y ^ acc.z ^ acc.w;
    if (idx < 256)
    {
        OutputBuf[idx] = folded;
    }
}

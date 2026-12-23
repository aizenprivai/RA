// RA-X-3.0 Residual Vector Add (cs_6_4)
// InOutX[i] += Delta[i]

RWStructuredBuffer<float> InOutX : register(u0);
RWStructuredBuffer<float> Delta : register(u1);

cbuffer AddParams : register(b0)
{
    uint Dim;
    uint Pad0;
    uint Pad1;
    uint Pad2;
};

[numthreads(64, 1, 1)]
void main(uint3 dtid : SV_DispatchThreadID)
{
    uint i = dtid.x;
    if (i < Dim)
    {
        InOutX[i] += Delta[i];
    }
}

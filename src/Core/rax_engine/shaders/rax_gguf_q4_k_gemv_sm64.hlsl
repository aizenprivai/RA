// RA-X-2.1 Official GGUF Q4_K x Q8_0 GEMV Compute Shader (Shader Model 6.4 — Xbox Series S RDNA 2 DP4A)
//
// Exact GGML/GGUF `block_q4_K` binary layout (144 bytes per 256 weights = QK_K):
//   [0..1]    uint16 d      (IEEE-754 binary16 super-block scale)
//   [2..3]    uint16 dmin   (IEEE-754 binary16 super-block min scale)
//   [4..15]   uint8  scales[12] (packed 6-bit scales & mins for 8 sub-blocks of 32 weights)
//   [16..143] uint8  qs[128]    (4 groups of 32 bytes; low nibbles = sub-block 2g, high nibbles = sub-block 2g+1)
//
// Input activation `RaxQ8ActBlock` (36 bytes per 32 activations, 8 blocks per Q4_K super-block):
//   [0..3]    float scale
//   [4..35]   int8  qs[32] (8 uint32 words)
//
// Note: 144 bytes is 16-byte aligned, so every super-block starts at a 4-byte aligned address.

ByteAddressBuffer WeightsQ4_K : register(t0);
ByteAddressBuffer InputQ8 : register(t1);
RWStructuredBuffer<float> OutputY : register(u0);

cbuffer GemvParams : register(b0)
{
    uint M;            // output rows
    uint K;            // inner dimension (multiple of 256)
    uint BlocksPerRow; // K / 256 (number of Q4_K super-blocks per row)
    uint RowBytes;     // BlocksPerRow * 144
};

groupshared float s_partial[64];

uint get_byte_u3(uint3 w, uint idx)
{
    uint word = (idx < 4u) ? w.x : ((idx < 8u) ? w.y : w.z);
    return (word >> ((idx & 3u) * 8u)) & 0xFFu;
}

void unpack_scale_min_k4(uint j, uint3 scWords, out float scOut, out float minOut)
{
    uint sc;
    uint mn;
    if (j < 4u)
    {
        sc = get_byte_u3(scWords, j) & 63u;
        mn = get_byte_u3(scWords, j + 4u) & 63u;
    }
    else
    {
        uint bHi = get_byte_u3(scWords, j + 4u);
        uint bLoS = get_byte_u3(scWords, j - 4u);
        uint bLoM = get_byte_u3(scWords, j);
        sc = (bHi & 0x0Fu) | ((bLoS >> 6u) << 4u);
        mn = (bHi >> 4u) | ((bLoM >> 6u) << 4u);
    }
    scOut = (float)sc;
    minOut = (float)mn;
}

[numthreads(64, 1, 1)]
void main(uint3 gid : SV_GroupID, uint3 gtid : SV_GroupThreadID)
{
    uint row = gid.x;
    if (row >= M) return;

    uint tid = gtid.x;
    uint rowBase = row * RowBytes;
    float sum = 0.0f;

    [loop]
    for (uint sb = tid; sb < BlocksPerRow; sb += 64u)
    {
        uint sbOff = rowBase + sb * 144u;

        // Load d (low 16) and dmin (high 16), plus 12 scale bytes (3 uint32 words)
        uint4 hdr = WeightsQ4_K.Load4(sbOff);
        float d = f16tof32(hdr.x & 0xFFFFu);
        float dmin = f16tof32(hdr.x >> 16u);
        uint3 scWords = uint3(hdr.y, hdr.z, hdr.w);

        uint qsBase = sbOff + 16u;
        uint actBaseBlock = sb * 8u;

        [unroll]
        for (uint g = 0u; g < 4u; ++g)
        {
            uint gOff = qsBase + g * 32u;
            uint4 qA = WeightsQ4_K.Load4(gOff);
            uint4 qB = WeightsQ4_K.Load4(gOff + 16u);

            // Sub-block 2*g (low nibbles -> 32 elements)
            float sc0, mn0;
            unpack_scale_min_k4(2u * g, scWords, sc0, mn0);

            uint xOff0 = (actBaseBlock + 2u * g) * 36u;
            float xScale0 = asfloat(InputQ8.Load(xOff0));
            uint4 x0A = InputQ8.Load4(xOff0 + 4u);
            uint4 x0B = InputQ8.Load4(xOff0 + 20u);

            int dot0 = 0;
            dot0 = dot4add_i8packed(qA.x & 0x0F0F0F0Fu, x0A.x, dot0);
            dot0 = dot4add_i8packed(qA.y & 0x0F0F0F0Fu, x0A.y, dot0);
            dot0 = dot4add_i8packed(qA.z & 0x0F0F0F0Fu, x0A.z, dot0);
            dot0 = dot4add_i8packed(qA.w & 0x0F0F0F0Fu, x0A.w, dot0);
            dot0 = dot4add_i8packed(qB.x & 0x0F0F0F0Fu, x0B.x, dot0);
            dot0 = dot4add_i8packed(qB.y & 0x0F0F0F0Fu, x0B.y, dot0);
            dot0 = dot4add_i8packed(qB.z & 0x0F0F0F0Fu, x0B.z, dot0);
            dot0 = dot4add_i8packed(qB.w & 0x0F0F0F0Fu, x0B.w, dot0);

            int sumX0 = 0;
            sumX0 = dot4add_i8packed(0x01010101u, x0A.x, sumX0);
            sumX0 = dot4add_i8packed(0x01010101u, x0A.y, sumX0);
            sumX0 = dot4add_i8packed(0x01010101u, x0A.z, sumX0);
            sumX0 = dot4add_i8packed(0x01010101u, x0A.w, sumX0);
            sumX0 = dot4add_i8packed(0x01010101u, x0B.x, sumX0);
            sumX0 = dot4add_i8packed(0x01010101u, x0B.y, sumX0);
            sumX0 = dot4add_i8packed(0x01010101u, x0B.z, sumX0);
            sumX0 = dot4add_i8packed(0x01010101u, x0B.w, sumX0);

            sum += xScale0 * (d * sc0 * (float)dot0 - dmin * mn0 * (float)sumX0);

            // Sub-block 2*g + 1 (high nibbles -> 32 elements)
            float sc1, mn1;
            unpack_scale_min_k4(2u * g + 1u, scWords, sc1, mn1);

            uint xOff1 = (actBaseBlock + 2u * g + 1u) * 36u;
            float xScale1 = asfloat(InputQ8.Load(xOff1));
            uint4 x1A = InputQ8.Load4(xOff1 + 4u);
            uint4 x1B = InputQ8.Load4(xOff1 + 20u);

            int dot1 = 0;
            dot1 = dot4add_i8packed((qA.x >> 4u) & 0x0F0F0F0Fu, x1A.x, dot1);
            dot1 = dot4add_i8packed((qA.y >> 4u) & 0x0F0F0F0Fu, x1A.y, dot1);
            dot1 = dot4add_i8packed((qA.z >> 4u) & 0x0F0F0F0Fu, x1A.z, dot1);
            dot1 = dot4add_i8packed((qA.w >> 4u) & 0x0F0F0F0Fu, x1A.w, dot1);
            dot1 = dot4add_i8packed((qB.x >> 4u) & 0x0F0F0F0Fu, x1B.x, dot1);
            dot1 = dot4add_i8packed((qB.y >> 4u) & 0x0F0F0F0Fu, x1B.y, dot1);
            dot1 = dot4add_i8packed((qB.z >> 4u) & 0x0F0F0F0Fu, x1B.z, dot1);
            dot1 = dot4add_i8packed((qB.w >> 4u) & 0x0F0F0F0Fu, x1B.w, dot1);

            int sumX1 = 0;
            sumX1 = dot4add_i8packed(0x01010101u, x1A.x, sumX1);
            sumX1 = dot4add_i8packed(0x01010101u, x1A.y, sumX1);
            sumX1 = dot4add_i8packed(0x01010101u, x1A.z, sumX1);
            sumX1 = dot4add_i8packed(0x01010101u, x1A.w, sumX1);
            sumX1 = dot4add_i8packed(0x01010101u, x1B.x, sumX1);
            sumX1 = dot4add_i8packed(0x01010101u, x1B.y, sumX1);
            sumX1 = dot4add_i8packed(0x01010101u, x1B.z, sumX1);
            sumX1 = dot4add_i8packed(0x01010101u, x1B.w, sumX1);

            sum += xScale1 * (d * sc1 * (float)dot1 - dmin * mn1 * (float)sumX1);
        }
    }

    s_partial[tid] = sum;
    GroupMemoryBarrierWithGroupSync();

    [unroll]
    for (uint s = 32u; s > 0u; s >>= 1u)
    {
        if (tid < s) s_partial[tid] += s_partial[tid + s];
        GroupMemoryBarrierWithGroupSync();
    }

    if (tid == 0u)
    {
        OutputY[row] = s_partial[0];
    }
}

// Normalized 13-tap Gaussian, paired into seven bilinear fetches.
static const float kOffset[4] = { 0.0, 1.411764706, 3.294117647, 5.176470588 };
static const float kWeight[4] = { 0.196482550, 0.296906964, 0.094470398, 0.010381363 };

float4 PSMain(PSInput input) : SV_Target
{
    float2 uv = input.uv;
    float2 step = Params0.xy;

    float3 result = SampleSrc(uv) * kWeight[0];

    [unroll]
    for (int i = 1; i < 4; i++)
    {
        float2 o = step * kOffset[i];
        result += SampleSrc(uv + o) * kWeight[i];
        result += SampleSrc(uv - o) * kWeight[i];
    }

    return float4(result, 1.0);
}

// Radial lens softness, not depth of field: capture supplies no depth.
// Params0 = (strength, focusRadius, 0, 0).
static const float2 kFocusDisk[8] =
{
    float2(0.42, 0.00), float2(0.00, 0.42),
    float2(0.297, 0.297), float2(-0.297, 0.297),
    float2(0.924, 0.383), float2(-0.383, 0.924),
    float2(0.383, 0.924), float2(-0.924, 0.383)
};

float4 PSMain(PSInput input) : SV_Target
{
    float2 uv = input.uv;
    float3 sharp = SampleSrc(uv);
    float strength = saturate(Params0.x);
    if (strength <= 0.0001)
        return float4(sharp, 1.0);

    float2 d = (uv - 0.5) * float2(Aspect, 1.0);
    float dist = length(d) / max(length(float2(Aspect, 1.0)) * 0.5, 1e-4);
    float focusRadius = clamp(Params0.y, 0.0, 0.95);
    float defocus = smoothstep(focusRadius, 1.0, dist);
    defocus *= defocus;
    if (defocus <= 0.001)
        return float4(sharp, 1.0);

    float radiusPixels = 8.0 * clamp(SourceSize.y / 1080.0, 0.75, 2.0) * strength * defocus;
    float2 radiusUv = radiusPixels * InvSourceSize;
    float centerLuma = Luma(max(sharp, 0.0));
    float3 sum = sharp * 2.0;
    float weightSum = 2.0;
    [unroll]
    for (int i = 0; i < 8; i++)
    {
        float3 a = SampleSrc(uv + kFocusDisk[i] * radiusUv);
        float3 b = SampleSrc(uv - kFocusDisk[i] * radiusUv);
        float spatial = i < 4 ? 1.0 : 0.55;
        float wa = spatial / (1.0 + 12.0 * abs(Luma(a) - centerLuma));
        float wb = spatial / (1.0 + 12.0 * abs(Luma(b) - centerLuma));
        sum += a * wa + b * wb;
        weightSum += wa + wb;
    }

    return float4(lerp(sharp, sum / weightSum, defocus * strength * 0.85), 1.0);
}

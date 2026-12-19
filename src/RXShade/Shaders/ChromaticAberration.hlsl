// Peripheral lateral dispersion. Params0.x = amount 0..1.
float4 PSMain(PSInput input) : SV_Target
{
    float2 uv = input.uv;
    float3 center = SampleSrc(uv);
    float amount = saturate(Params0.x);
    if (amount <= 0.0001)
        return float4(center, 1.0);

    float2 radial = (uv - 0.5) * float2(Aspect, 1.0);
    float radius = length(radial);
    float cornerRadius = max(length(float2(Aspect, 1.0)) * 0.5, 1e-4);
    float peripheral = smoothstep(0.25, 1.0, radius / cornerRadius);
    float pixels = 1.6 * clamp(SourceSize.y / 1080.0, 0.75, 2.0);
    float2 offset = radial / max(radius, 1e-4) * InvSourceSize;
    offset *= pixels * amount * peripheral * peripheral;

    float3 outer = SampleSrc(uv + offset);
    float3 inner = SampleSrc(uv - offset);
    float3 dispersed = float3(outer.r, center.g, inner.b);
    float contrast = max(abs(Luma(outer) - Luma(center)), abs(Luma(inner) - Luma(center)));
    float edgeProtection = 1.0 - 0.65 * smoothstep(0.08, 0.35, contrast);
    return float4(lerp(center, dispersed, edgeProtection), 1.0);
}

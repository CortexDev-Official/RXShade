// Params0 = (saturation, contrast, temperature, tint)
// Params1 = (vignetteIntensity, vignetteRadius, vignetteSoftness, exposure)

float3 GradeGamut(float3 chroma, float luminance)
{
    float hi = max(chroma.r, max(chroma.g, chroma.b));
    float lo = min(chroma.r, min(chroma.g, chroma.b));
    float scale = min(1.0, min((1.0 - luminance) / max(hi, 1e-5),
                              luminance / max(-lo, 1e-5)));
    return luminance + chroma * scale;
}

float4 PSMain(PSInput input) : SV_Target
{
    float2 uv = input.uv;
    float3 c = saturate(SampleSrc(uv) * Params1.w);
    float y = Luma(c);

    float3 balance = float3(0.12, 0.008, -0.12) * Params0.z
                   + float3(-0.035, 0.07, -0.035) * Params0.w;
    balance -= Luma(balance);
    float colorMask = 4.0 * y * (1.0 - y);
    c = GradeGamut(c - y + balance * colorMask, y);

    // Shape luminance, then fit chroma as a whole instead of clipping channels.
    float shaped = y;
    if (abs(Params0.y - 1.0) > 0.0001)
    {
        float low = pow(y, Params0.y);
        float high = pow(1.0 - y, Params0.y);
        shaped = low / max(low + high, 1e-5);
    }
    float3 chroma = c - y;
    float range = max(c.r, max(c.g, c.b)) - min(c.r, min(c.g, c.b));
    float sat = Params0.x;
    if (sat > 1.0)
        sat = 1.0 + (sat - 1.0) * (1.0 - 0.65 * range);
    c = GradeGamut(chroma * sat, shaped);

    if (Params1.x > 0.0001)
    {
        float2 d = (uv - 0.5) * float2(Aspect, 1.0);
        float dist = length(d) / max(length(float2(Aspect, 1.0)) * 0.5, 1e-4);
        float outer = max(Params1.y, 1e-4);
        float inner = max(outer - max(Params1.z, 1e-4), 0.0);
        float v = smoothstep(inner, outer, dist);
        c *= 1.0 - v * saturate(Params1.x) * 0.7;
    }
    return float4(saturate(c), 1.0);
}

float3 Prefilter(float3 color)
{
    float3 c = pow(max(color, 0.0), 2.2);
    float threshold = pow(saturate(Params0.x), 2.2);
    float brightness = lerp(Luma(c), max(c.r, max(c.g, c.b)), 0.35);
    float knee = max(threshold * Params0.y, 0.015);
    float soft = clamp(brightness - threshold + knee, 0.0, 2.0 * knee);
    soft = soft * soft / (4.0 * knee);
    return c * (max(soft, brightness - threshold) / max(brightness, 1e-5));
}

float4 PSMain(PSInput input) : SV_Target
{
    uint width, height;
    SrcTexture.GetDimensions(width, height);
    float2 texel = 1.0 / float2(width, height);
    float3 sum = 0.0;
    // Threshold before reduction so subpixel lights retain their energy.
    [unroll]
    for (int y = 0; y < 4; y++)
    {
        [unroll]
        for (int x = 0; x < 4; x++)
            sum += Prefilter(SampleSrc(input.uv + (float2(x, y) - 1.5) * texel));
    }
    return float4(sum * 0.0625, 1.0);
}

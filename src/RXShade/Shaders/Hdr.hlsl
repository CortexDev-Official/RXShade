// SDR tone shaping; no scene-referred HDR or clipped-detail recovery.
// Params0 = (exposure, localContrast, highlightRecovery, shadowLift)
// Params1 = (vibrance, radius, 0, 0)

static const float2 kDisc[8] =
{
    float2( 1.0,  0.0), float2(-1.0,  0.0), float2( 0.0,  1.0), float2( 0.0, -1.0),
    float2( 0.7,  0.7), float2(-0.7,  0.7), float2( 0.7, -0.7), float2(-0.7, -0.7)
};

float ToneLuminance(float y)
{
    // Display-referred shaping cannot recover clipped scene information.
    float exposed = y;
    if (abs(Params0.x - 1.0) > 0.0001)
    {
        float linearY = y <= 0.04045 ? y / 12.92 : pow((y + 0.055) / 1.055, 2.4);
        linearY = linearY * Params0.x / max(1.0 + linearY * (Params0.x - 1.0), 1e-4);
        exposed = linearY <= 0.0031308 ? linearY * 12.92 : 1.055 * pow(linearY, 1.0 / 2.4) - 0.055;
    }
    float shadows = exposed * (1.0 - exposed) * (1.0 - exposed);
    float highlights = exposed * exposed * (1.0 - exposed);
    return saturate(exposed + shadows * Params0.w * 0.38
                            - highlights * Params0.z * 0.30);
}

float3 HdrGamut(float3 chroma, float y)
{
    float hi = max(chroma.r, max(chroma.g, chroma.b));
    float lo = min(chroma.r, min(chroma.g, chroma.b));
    float scale = min(1.0, min((1.0 - y) / max(hi, 1e-5), y / max(-lo, 1e-5)));
    return y + chroma * scale;
}

float4 PSMain(PSInput input) : SV_Target
{
    float2 uv = input.uv;
    float3 source = saturate(SampleSrc(uv));
    float sourceY = Luma(source);
    float y = ToneLuminance(sourceY);

    if (Params0.y > 0.001)
    {
        float2 stepUv = InvSourceSize * Params1.y * 2.0;
        float total = 1.0;
        float surround = y;
        float minY = y;
        float maxY = y;
        [unroll]
        for (int i = 0; i < 8; i++)
        {
            float tap = ToneLuminance(Luma(saturate(SampleSrc(uv + kDisc[i] * stepUv))));
            float difference = abs(tap - y);
            float weight = exp2(-difference * difference * 96.0);
            surround += tap * weight;
            total += weight;
            minY = min(minY, tap);
            maxY = max(maxY, tap);
        }
        float detail = y - surround / total;
        float edgeGuard = 1.0 - smoothstep(0.12, 0.40, maxY - minY);
        float tonalGuard = 4.0 * y * (1.0 - y);
        float delta = detail / (1.0 + abs(detail) * 16.0);
        y = clamp(y + delta * Params0.y * edgeGuard * tonalGuard * 1.4, minY, maxY);
    }

    float3 chroma = source - sourceY;
    // Preserve hue through a luminance-only curve; vivid colours need less gain.
    float colorScale = min(y / max(sourceY, 1e-5), 2.0);
    float range = max(source.r, max(source.g, source.b)) - min(source.r, min(source.g, source.b));
    float vibrance = 1.0 + Params1.x * 0.42 * (1.0 - range) * (1.0 - range);
    float3 c = HdrGamut(chroma * colorScale * vibrance, y);
    return float4(saturate(c), 1.0);
}

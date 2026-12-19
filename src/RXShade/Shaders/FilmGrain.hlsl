// Monochrome film texture. Params0 = (intensity, coarseness, 0, 0).

float Hash21(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float4 PSMain(PSInput input) : SV_Target
{
    float2 uv = input.uv;
    float3 c = SampleSrc(uv);

    float intensity = saturate(Params0.x);
    if (intensity <= 0.0001)
        return float4(c, 1.0);

    float cell = lerp(1.0, 2.4, saturate(Params0.y));
    float2 position = uv * SourceSize / cell;
    float2 grid = floor(position);
    float2 f = frac(position);
    f = f * f * (3.0 - 2.0 * f);
    float seed = frac(floor(Time * 24.0) * 0.6180339) * 128.0;
    float2 shift = float2(seed, seed * 0.73);
    float n00 = Hash21(grid + shift);
    float n10 = Hash21(grid + float2(1.0, 0.0) + shift);
    float n01 = Hash21(grid + float2(0.0, 1.0) + shift);
    float n11 = Hash21(grid + 1.0 + shift);
    float noise = lerp(lerp(n00, n10, f.x), lerp(n01, n11, f.x), f.y) - 0.5;

    float luma = saturate(Luma(max(c, 0.0)));
    float midtoneWeight = 4.0 * luma * (1.0 - luma);
    float headroom = max(min(min(c.r, min(c.g, c.b)), 1.0 - max(c.r, max(c.g, c.b))), 0.0);
    float grain = noise * intensity * 0.12 * midtoneWeight;
    c += clamp(grain, -headroom, headroom);
    return float4(c, 1.0);
}

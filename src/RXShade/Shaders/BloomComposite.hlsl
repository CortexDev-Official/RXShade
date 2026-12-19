float4 PSMain(PSInput input) : SV_Target
{
    float3 base = max(SampleSrc(input.uv), 0.0);
    if (Params0.x <= 0.0) return float4(base, 1.0);

    float3 halo = AuxTexture.SampleLevel(LinearClamp, input.uv, 0).rgb;
    float3 core = BloomCoreTexture.SampleLevel(LinearClamp, input.uv, 0).rgb;
    float diffuseGuard = 1.0 - smoothstep(0.08, 0.38, Luma(max(halo, 0.0)));
    float3 scatter = max(lerp(core, halo, 0.38), 0.0) * Params0.x * diffuseGuard;
    float3 linearBase = pow(base, 2.2);
    float3 veil = 1.0 - exp(-scatter * 1.35);
    float3 combined = linearBase + max(1.0 - linearBase, 0.0) * veil;
    return float4(pow(max(combined, 0.0), 1.0 / 2.2), 1.0);
}

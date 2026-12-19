// Straight copy. Two jobs:
//
//  1. "Ingest" - crops the Windows.Graphics.Capture pool texture down to the
//     live content region (UvScale) and converts BGRA8 -> the float16 working
//     format the filter chain runs in.
//
//  2. "Present" - blits the finished frame into a swap chain back buffer.
//
// With every filter switched off, the passthrough path is exactly ONE of
// these per output surface. That is the zero-filter baseline used to prove
// the capture pipeline hits full framerate before any effect is added.

float4 PSMain(PSInput input) : SV_Target
{
    uint width, height;
    SrcTexture.GetDimensions(width, height);
    float2 halfTexel = 0.5 / float2(width, height);
    float2 minimumUv = UvOffset + halfTexel;
    float2 maximumUv = max(minimumUv, UvOffset + UvScale - halfTexel);
    float2 uv = clamp(input.uv * UvScale + UvOffset, minimumUv, maximumUv);
    return float4(SampleSrc(uv), 1.0);
}

using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RXShade.Graphics;
using RXShade.Interop;
using RXShade.Models;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace RXShade;

/// <summary>
/// Offline pipeline harness: runs the real shader chain over a SYNTHETIC scene
/// and writes PNGs.
///
/// Deliberately synthetic rather than a screen grab - it never touches the
/// user's actual screen, and a known scene (blocks standing on a floor, a
/// bright sun) makes it obvious whether the reflection is mirroring the right
/// geometry and whether later passes still affect the reflected band.
///
/// Run: RXShade.exe --rendertest &lt;output-dir&gt;
/// </summary>
internal static class RenderTest
{
    private static int Width = 960;
    private static int Height = 540;

    private readonly record struct TestCase(string Name, FilterSnapshot Settings,
        bool Identity = false, bool Greyscale = false);

    public static int Run(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        using var gfx = GraphicsDevice.Create();
        using var shaders = new ShaderLibrary(gfx);
        shaders.PrecompileAll();
        using var pipeline = new FilterPipeline(gfx, shaders);
        var failures = new List<string>();
        var report = new List<string>();
        int count = 0;

        (string Name, Func<GraphicsDevice, ID3D11Texture2D> Build, int W, int H)[] scenes =
        [
            ("corridor", CreateCorridorScene, 960, 540),
            ("bright", CreateBrightScene, 960, 540),
            ("outdoor", CreateOutdoorScene, 960, 540),
            ("tiny_1x1", CreateOutdoorScene, 1, 1),
            ("tiny_1x7", CreateOutdoorScene, 1, 7),
            ("tiny_9x1", CreateOutdoorScene, 9, 1),
            ("tiny_3x5", CreateOutdoorScene, 3, 5),
            ("odd_17x11", CreateOutdoorScene, 17, 11),
            ("odd_257x145", CreateOutdoorScene, 257, 145),
            ("crop_border", CreatePaddedOutdoorScene, 257, 145),
            ("resize_back", CreateOutdoorScene, 960, 540)
        ];

        foreach (var (sceneName, build, width, height) in scenes)
        {
            Width = width;
            Height = height;
            using var source = build(gfx);
            using var sourceSrv = gfx.Device.CreateShaderResourceView(source);
            using var output = new RenderTexture(gfx.Device, Width, Height, Format.B8G8R8A8_UNorm);
            using var linear = new RenderTexture(gfx.Device, Width, Height, Format.R16G16B16A16_Float);
            int sourceWidth = (int)source.Description.Width;
            int sourceHeight = (int)source.Description.Height;
            int cropX = sourceWidth == Width ? 0 : 3;
            int cropY = sourceHeight == Height ? 0 : 5;
            byte[] sourcePixels = ReadPixels(gfx, source, 4);
            var original = new byte[Width * Height * 4];
            for (int y = 0; y < Height; y++)
                Buffer.BlockCopy(sourcePixels, ((y + cropY) * sourceWidth + cropX) * 4,
                    original, y * Width * 4, Width * 4);
            SavePng(original, Path.Combine(outputDirectory, sceneName + "_input.png"));

            foreach (var test in BuildCases())
            {
                string label = $"{sceneName}_{test.Name}";
                try
                {
                    var result = pipeline.Process(sourceSrv, sourceWidth, sourceHeight, cropX, cropY,
                        Width, Height, test.Settings, 1.7f);
                    var viewport = new Viewport(0, 0, Width, Height, 0, 1);
                    pipeline.BlitTo(output.Rtv, viewport, result, clear: false);
                    byte[] pixels = ReadPixels(gfx, output.Texture, 4);
                    SavePng(pixels, Path.Combine(outputDirectory, label + ".png"));
                    pipeline.BlitTo(linear.Rtv, viewport, result, clear: false);
                    byte[] floats = ReadPixels(gfx, linear.Texture, 8);
                    string metrics = Validate(test, original, pixels, floats);
                    if (result.Width != Width || result.Height != Height ||
                        (test.Settings.AnyEnabled ? result.PassCount < 2 : result.PassCount != 0))
                        throw new InvalidOperationException("Unexpected pipeline size or pass count.");
                    string success = $"PASS {label}: {result.PassCount} passes; {metrics}";
                    report.Add(success);
                    Console.WriteLine(success);
                }
                catch (Exception ex)
                {
                    string failure = $"{label}: {ex.Message}";
                    failures.Add(failure);
                    report.Add($"FAIL {failure}");
                    Console.WriteLine($"FAIL {failure}");
                }
                count++;
            }
        }

        File.WriteAllLines(Path.Combine(outputDirectory, "results.txt"), report);
        File.WriteAllLines(Path.Combine(outputDirectory, "failures.txt"), failures);
        Console.WriteLine($"{count - failures.Count}/{count} render checks passed. PNGs: {outputDirectory}");
        return failures.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// A bright, low-contrast screen standing in for the Roblox menu: pale
    /// background, white cards, dark text. This is the case that exposed the
    /// reflection blowing the frame out to white, so it stays in the suite.
    /// </summary>
    private static ID3D11Texture2D CreateBrightScene(GraphicsDevice gfx)
    {
        var pixels = new byte[Width * Height * 4];

        void Set(int x, int y, byte r, byte g, byte b)
        {
            if ((uint)x >= Width || (uint)y >= Height) return;
            int i = (y * Width + x) * 4;
            pixels[i + 0] = b; pixels[i + 1] = g; pixels[i + 2] = r; pixels[i + 3] = 255;
        }

        void FillRect(int x0, int y0, int w, int h, byte r, byte g, byte b)
        {
            for (int y = y0; y < y0 + h; y++)
                for (int x = x0; x < x0 + w; x++)
                    Set(x, y, r, g, b);
        }

        // Near-white page background.
        FillRect(0, 0, Width, Height, 242, 243, 246);

        // Header bar.
        FillRect(0, 0, Width, 46, 255, 255, 255);
        FillRect(24, 16, 120, 14, 60, 64, 74);

        // Grid of game cards with varied thumbnails.
        var swatches = new (byte R, byte G, byte B)[]
        {
            (226, 196, 74), (120, 140, 190), (96, 168, 132),
            (232, 232, 236), (208, 120, 110), (140, 190, 220)
        };

        for (int row = 0; row < 3; row++)
        {
            for (int col = 0; col < 6; col++)
            {
                int x = 24 + col * 152;
                int y = 78 + row * 150;
                var s = swatches[(row * 6 + col) % swatches.Length];

                FillRect(x, y, 136, 92, s.R, s.G, s.B);        // thumbnail
                FillRect(x, y + 100, 110, 10, 70, 74, 84);      // title line
                FillRect(x, y + 116, 64, 8, 150, 154, 162);     // rating line
            }
        }

        return UploadTexture(gfx, pixels);
    }

    private static IEnumerable<TestCase> BuildCases()
    {
        foreach (var preset in Enum.GetValues<FilterPreset>())
        {
            var settings = new FilterSettings();
            settings.ApplyPreset(preset);
            yield return new TestCase($"preset_{preset.ToString().ToLowerInvariant()}",
                settings.Snapshot(), Identity: preset == FilterPreset.Off);
        }

        (string Name, Func<FilterSnapshot, FilterSnapshot> Enable)[] effects =
        [
            ("fxaa", s => s with { FxaaEnabled = true }),
            ("sharpen", s => s with { SharpenEnabled = true }),
            ("bloom", s => s with { BloomEnabled = true }),
            ("reflection", s => s with { ReflectionEnabled = true }),
            ("focus", s => s with { FocusEnabled = true }),
            ("hdr", s => s with { HdrEnabled = true }),
            ("colorgrade", s => s with { ColorGradeEnabled = true }),
            ("chromatic", s => s with { ChromaticEnabled = true }),
            ("grain", s => s with { GrainEnabled = true })
        ];
        var defaults = new FilterSettings().Snapshot();
        var artistic = defaults with { Saturation = 0.72f, Contrast = 0.62f, Vignette = 0.2f };
        var neutral = defaults with
        {
            FxaaIntensity = 0, SharpenIntensity = 0, BloomIntensity = 0,
            ReflectionIntensity = 0, ReflectionShine = 0, ReflectionSheen = 0,
            FocusStrength = 0, HdrExposure = 0.5f, HdrPunch = 0, HdrHighlights = 0,
            HdrShadows = 0, HdrVibrance = 0, Saturation = 0.5f, Contrast = 0.5f,
            Temperature = 0.5f, Vignette = 0, ChromaticIntensity = 0, GrainIntensity = 0
        };
        var maximum = defaults with
        {
            FxaaIntensity = 1, SharpenIntensity = 1, BloomIntensity = 1, BloomThreshold = 0,
            ReflectionIntensity = 1, ReflectionSheen = 1, ReflectionShine = 1,
            ReflectionWave = 1, ReflectionSharpness = 1, ReflectionHorizon = 1,
            FocusStrength = 1, FocusRadius = 0, HdrExposure = 1, HdrPunch = 1,
            HdrHighlights = 1, HdrShadows = 1, HdrVibrance = 1,
            Saturation = 1, Contrast = 1, Temperature = 1, Vignette = 1,
            ChromaticIntensity = 1, GrainIntensity = 1, GrainCoarseness = 1
        };
        var all = artistic;
        var zeroAll = neutral;
        var maxAll = maximum;
        foreach (var (name, enable) in effects)
        {
            yield return new TestCase($"only_{name}", enable(artistic));
            yield return new TestCase($"zero_{name}", enable(neutral), Identity: true);
            yield return new TestCase($"max_{name}", enable(maximum));
            all = enable(all);
            zeroAll = enable(zeroAll);
            maxAll = enable(maxAll);
        }
        yield return new TestCase("all_on", all);
        yield return new TestCase("zero_all", zeroAll, Identity: true);
        yield return new TestCase("max_all", maxAll);
        yield return new TestCase("max_all_cool", maxAll with
        {
            Temperature = 0, HdrExposure = 0, ReflectionHorizon = 0,
            ReflectionSharpness = 0, FocusRadius = 1, BloomThreshold = 1, GrainCoarseness = 0
        });
        yield return new TestCase("reflection_greyscale", artistic with
        {
            ReflectionEnabled = true, ReflectionIntensity = 1, ReflectionSheen = 1,
            ColorGradeEnabled = true, Saturation = 0, Temperature = 0.5f
        }, Greyscale: true);
        yield return new TestCase("all_greyscale", all with
        {
            Saturation = 0, Temperature = 0.5f, ChromaticIntensity = 0
        }, Greyscale: true);
    }

    private static ID3D11Texture2D CreateOutdoorScene(GraphicsDevice gfx)
    {
        var pixels = new byte[Width * Height * 4];
        (float R, float G, float B)[] swatches =
        [
            (0.85f, 0.08f, 0.04f), (0.05f, 0.8f, 0.14f), (0.04f, 0.16f, 0.95f),
            (0.95f, 0.8f, 0.05f), (0.85f, 0.06f, 0.7f), (0.05f, 0.8f, 0.85f)
        ];
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            float u = (x + 0.5f) / Width;
            float v = (y + 0.5f) / Height;
            float r, g, b;
            if (v < 0.58f)
            {
                r = 0.16f + v * 0.8f; g = 0.36f + v * 0.65f; b = 0.76f + v * 0.3f;
                if ((u - 0.78f) * (u - 0.78f) + (v - 0.18f) * (v - 0.18f) < 0.004f)
                    (r, g, b) = (1, 0.98f, 0.86f);
                if (v > 0.44f + 0.05f * MathF.Sin(u * 22))
                    (r, g, b) = (0.10f, 0.24f, 0.14f);
            }
            else
            {
                float tile = ((int)(u * 24) + (int)(v * 18)) % 2 == 0 ? 0.12f : 0;
                (r, g, b) = (0.24f + tile, 0.31f + tile, 0.18f + tile);
            }
            if (v > 0.34f && v < 0.58f && u > 0.10f && u < 0.64f)
            {
                var color = swatches[Math.Clamp((int)((u - 0.1f) / 0.09f), 0, 5)];
                float shade = 0.45f + 0.55f * (0.58f - v) / 0.24f;
                (r, g, b) = (color.R * shade, color.G * shade, color.B * shade);
            }
            if (v > 0.86f)
            {
                float value = v > 0.94f ? (u > v - 0.7f ? 0.98f : 0.02f) : u;
                (r, g, b) = (value, value, value);
            }
            int i = (y * Width + x) * 4;
            pixels[i] = (byte)Math.Clamp((int)MathF.Round(b * 255), 0, 255);
            pixels[i + 1] = (byte)Math.Clamp((int)MathF.Round(g * 255), 0, 255);
            pixels[i + 2] = (byte)Math.Clamp((int)MathF.Round(r * 255), 0, 255);
            pixels[i + 3] = 255;
        }
        return UploadTexture(gfx, pixels);
    }

    /// <summary>
    /// A perspective-correct wooden corridor with regularly spaced ceiling
    /// lamps and wall sconces - deliberately modelled on the Roblox "Doors"
    /// hotel interiors this filter is aimed at.
    ///
    /// An indoor corridor is the right test case because it exercises all four
    /// surfaces at once: the reflection has to streak lights down the floor,
    /// along both walls, and across the ceiling. An outdoor scene only ever
    /// tests the floor.
    /// </summary>
    private static ID3D11Texture2D CreateCorridorScene(GraphicsDevice gfx)
    {
        const int Floor = 0, Ceiling = 1, LeftWall = 2, RightWall = 3;

        var pixels = new byte[Width * Height * 4];
        float aspect = (float)Width / Height;

        for (int py = 0; py < Height; py++)
        {
            for (int px = 0; px < Width; px++)
            {
                // Camera ray through this pixel, looking down +Z.
                float u = ((px + 0.5f) / Width * 2f - 1f) * aspect * 0.55f;
                float v = ((py + 0.5f) / Height * 2f - 1f) * 0.55f;

                // Nearest hit among the four corridor planes.
                float best = float.MaxValue;
                int surface = Floor;

                void Test(float t, int which)
                {
                    if (t > 0.001f && t < best) { best = t; surface = which; }
                }

                if (v > 0.001f) Test(0.5f / v, Floor);
                if (v < -0.001f) Test(-0.5f / v, Ceiling);
                if (u < -0.001f) Test(-0.95f / u, LeftWall);
                if (u > 0.001f) Test(0.95f / u, RightWall);

                float z = best;                 // distance along the corridor
                float hitX = best * u;
                float hitY = best * v;

                // Base wood tones, darker on floor and ceiling than the walls.
                byte r, g, b;
                switch (surface)
                {
                    case Floor: r = 116; g = 62; b = 40; break;
                    case Ceiling: r = 96; g = 52; b = 34; break;
                    default: r = 142; g = 84; b = 56; break;
                }

                // Distance falloff so the far end of the corridor goes dark.
                float attenuation = 1f / (1f + z * 0.30f);

                // Ceiling lamps every 3 units, and wall sconces offset between them.
                bool isLamp = false;
                float zPhase = z - MathF.Floor(z / 3f) * 3f;

                if (surface == Ceiling && MathF.Abs(hitX) < 0.20f && zPhase < 0.45f)
                    isLamp = true;
                if ((surface == LeftWall || surface == RightWall) &&
                    hitY > -0.22f && hitY < -0.02f && zPhase > 1.5f && zPhase < 1.95f)
                    isLamp = true;

                if (isLamp)
                {
                    // Emissive: bright enough to drive both bloom and the
                    // reflection's bright-pass, and barely dimmed by distance.
                    float lampFade = 0.55f + 0.45f * attenuation;
                    r = (byte)Math.Min(255, 255 * lampFade);
                    g = (byte)Math.Min(255, 244 * lampFade);
                    b = (byte)Math.Min(255, 214 * lampFade);
                }
                else
                {
                    r = (byte)(r * attenuation);
                    g = (byte)(g * attenuation);
                    b = (byte)(b * attenuation);
                }

                int i = (py * Width + px) * 4;
                pixels[i + 0] = b;
                pixels[i + 1] = g;
                pixels[i + 2] = r;
                pixels[i + 3] = 255;
            }
        }

        return UploadTexture(gfx, pixels);
    }

    private static ID3D11Texture2D CreatePaddedOutdoorScene(GraphicsDevice gfx)
    {
        using var inner = CreateOutdoorScene(gfx);
        byte[] source = ReadPixels(gfx, inner, 4);
        int width = Width + 8, height = Height + 12;
        var padded = new byte[width * height * 4];
        for (int i = 0; i < padded.Length; i += 4)
        {
            padded[i] = 255;
            padded[i + 2] = 255;
            padded[i + 3] = 255;
        }
        for (int y = 0; y < Height; y++)
            Buffer.BlockCopy(source, y * Width * 4, padded, ((y + 5) * width + 3) * 4, Width * 4);
        return UploadTexture(gfx, padded, width, height);
    }

    private static ID3D11Texture2D UploadTexture(GraphicsDevice gfx, byte[] pixels, int width = 0, int height = 0)
    {
        width = width > 0 ? width : Width;
        height = height > 0 ? height : Height;
        var description = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None
        };

        GCHandle handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            var data = new SubresourceData(handle.AddrOfPinnedObject(), (uint)(width * 4));
            return gfx.Device.CreateTexture2D(description, new[] { data });
        }
        finally
        {
            handle.Free();
        }
    }

    private static string Validate(TestCase test, byte[] original, byte[] pixels, byte[] floats)
    {
        int minimum = 255, maximum = 0, maxDelta = 0, maxChroma = 0, bandChroma = 0;
        double totalDelta = 0;
        float floatMinimum = float.MaxValue, floatMaximum = float.MinValue;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] != 255)
                throw new InvalidOperationException($"Nonopaque display alpha at pixel {i / 4}.");
            int chroma = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) -
                Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2]));
            maxChroma = Math.Max(maxChroma, chroma);
            if (i / 4 / Width >= Height * 0.58f)
                bandChroma = Math.Max(bandChroma, chroma);
            for (int c = 0; c < 3; c++)
            {
                minimum = Math.Min(minimum, pixels[i + c]);
                maximum = Math.Max(maximum, pixels[i + c]);
                int delta = Math.Abs(pixels[i + c] - original[i + c]);
                maxDelta = Math.Max(maxDelta, delta);
                totalDelta += delta;
            }
        }
        for (int i = 0; i < floats.Length; i += 2)
        {
            float value = (float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(floats, i));
            if (!float.IsFinite(value))
                throw new InvalidOperationException($"Nonfinite float output at component {i / 2}.");
            if ((i / 2) % 4 == 3)
            {
                if (Math.Abs(value - 1) > 0.001f)
                    throw new InvalidOperationException("Nonopaque float output alpha.");
                continue;
            }
            floatMinimum = Math.Min(floatMinimum, value);
            floatMaximum = Math.Max(floatMaximum, value);
            if (value < -0.001f || value > 1.001f)
                throw new InvalidOperationException($"Float RGB outside normalized display range: {value:G5}.");
        }
        if (Width * Height > 1 && (maximum == 0 || minimum == 255 || maximum == minimum))
            throw new InvalidOperationException($"Blank/constant output: byte range {minimum}..{maximum}.");
        if (test.Identity && maxDelta > 2)
            throw new InvalidOperationException($"Neutral output differs from source by {maxDelta} levels (allowed 2).");
        if (test.Greyscale && (maxChroma > 2 || bandChroma > 2))
            throw new InvalidOperationException($"Greyscale leaked color: full {maxChroma}, reflection band {bandChroma} levels.");
        return FormattableString.Invariant($"RGB {floatMinimum:F4}..{floatMaximum:F4}; source delta max {maxDelta}, mean {totalDelta / (Width * Height * 3):F3}; chroma {maxChroma}, band {bandChroma}");
    }

    private static byte[] ReadPixels(GraphicsDevice gfx, ID3D11Texture2D texture, int bytesPerPixel)
    {
        var description = texture.Description;
        description.Usage = ResourceUsage.Staging;
        description.BindFlags = BindFlags.None;
        description.CPUAccessFlags = CpuAccessFlags.Read;
        description.MiscFlags = ResourceOptionFlags.None;
        using var staging = gfx.Device.CreateTexture2D(description);
        gfx.Context.CopyResource(staging, texture);
        var mapped = gfx.Context.Map(staging, 0, MapMode.Read);
        try
        {
            int stride = checked((int)description.Width * bytesPerPixel);
            var buffer = new byte[checked(stride * (int)description.Height)];
            for (int y = 0; y < (int)description.Height; y++)
                Marshal.Copy(mapped.DataPointer + y * (int)mapped.RowPitch, buffer, y * stride, stride);
            return buffer;
        }
        finally
        {
            gfx.Context.Unmap(staging, 0);
        }
    }

    private static void SavePng(byte[] buffer, string path)
    {
        var bitmap = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, buffer, Width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}

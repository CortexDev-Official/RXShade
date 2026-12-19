using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using RXShade.Capture;
using RXShade.Graphics;
using RXShade.Interop;
using RXShade.Models;
using Vortice.Mathematics;

namespace CaptureSmoke;

internal static class Program
{
    private const int X = -16000, Y = -16000, Width = 640, Height = 360;

    [STAThread]
    private static int Main()
    {
        Console.WriteLine("Synthetic off-screen WGC integration test. No Roblox, desktop capture, input, or saved preferences.");
        try
        {
            RequireOffDesktop(X, Y, Width, Height);
            if (!CaptureEngine.IsSupported)
            {
                Console.Error.WriteLine("UNAVAILABLE: Windows Graphics Capture is not supported in this session.");
                return 2;
            }

            using var source = CreateWindow("RXShade capture smoke source", false);
            using var graphics = GraphicsDevice.Create();
            using var sourcePresenter = new Presenter(graphics, source.Handle, Width, Height);
            source.Show();
            var clock = Stopwatch.StartNew();
            void Animate()
            {
                AssertWindowOffDesktop(source.Handle);
                float t = (float)clock.Elapsed.TotalSeconds;
                graphics.Context.ClearRenderTargetView(sourcePresenter.BackBuffer!, new Color4(
                    0.35f + 0.25f * MathF.Sin(t * 2.3f),
                    0.4f + 0.3f * MathF.Sin(t * 1.7f + 1.0f),
                    0.4f + 0.3f * MathF.Cos(t * 1.1f), 1.0f));
                sourcePresenter.Present();
            }

            var target = new CaptureTarget
            {
                Handle = source.Handle,
                Title = "Owned synthetic capture source",
                ClassName = "RXShadeRenderSurface",
                ProcessName = "CaptureSmoke"
            };
            int failedPaths = 0;
            foreach (bool composition in new[] { false, true })
            {
                try { RunPath(target, composition, Animate); }
                catch (Exception ex)
                {
                    failedPaths++;
                    Console.Error.WriteLine($"FAIL {(composition ? "composition" : "normal")}: {ex}");
                }
            }
            Console.WriteLine(failedPaths == 0
                ? "PASS: all presets delivered and rendered fresh frames on both isolated output paths."
                : $"FAIL: {failedPaths} output path(s) did not complete. Off-screen DWM delivery may be unavailable; this is not a successful live-capture test.");
            return failedPaths == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL: {ex}");
            return 1;
        }
    }

    private static Win32Window CreateWindow(string title, bool composition)
    {
        RequireOffDesktop(X, Y, Width, Height);
        return new Win32Window(title, X, Y, Width, Height,
            clickThrough: true, topMost: false, toolWindow: true,
            forComposition: composition, layered: false);
    }

    private static void RunPath(CaptureTarget target, bool composition, Action animate)
    {
        string label = composition ? "composition" : "normal";
        using var output = CreateWindow($"RXShade capture smoke {label}", composition);
        using var engine = new RenderEngine();
        var errors = new ConcurrentQueue<string>();
        engine.RenderFailed += message => errors.Enqueue(message);
        engine.TargetClosed += () => errors.Enqueue("Owned source unexpectedly closed.");
        output.Show();
        int outputId = engine.AddOutput(output.Handle, Width, Height,
            aspectFit: false, useComposition: composition, syncInterval: 0);
        try
        {
            PresentPath expectedPath = composition ? PresentPath.Composition : PresentPath.FlipModel;
            if (engine.GetOutputPathKind(outputId) != expectedPath)
                throw new InvalidOperationException($"Expected {expectedPath}; got {engine.GetOutputPath(outputId)}.");

            foreach (FilterPreset preset in Enum.GetValues<FilterPreset>())
            {
                engine.StopCapture();
                engine.Settings.ApplyPreset(preset);
                animate();
                engine.StartCapture(target, captureCursor: false, showCaptureBorder: false);
                long deliveredBefore = engine.DeliveredFrameCount;
                long renderedBefore = engine.RenderedFrameCount;
                var wait = Stopwatch.StartNew();
                while (wait.Elapsed < TimeSpan.FromSeconds(6))
                {
                    ThrowIfFailed(errors);
                    AssertWindowOffDesktop(output.Handle);
                    animate();
                    PumpMessages();
                    if (engine.DeliveredFrameCount - deliveredBefore >= 3 &&
                        engine.RenderedFrameCount - renderedBefore >= 3)
                        break;
                    Thread.Sleep(16);
                }
                ThrowIfFailed(errors);
                long delivered = engine.DeliveredFrameCount - deliveredBefore;
                long rendered = engine.RenderedFrameCount - renderedBefore;
                var stats = engine.GetStats();
                if (delivered < 3 || rendered < 3)
                    throw new InvalidOperationException($"{preset}: fresh delivered={delivered}, rendered={rendered}. Off-screen windows may not receive WGC frames on this DWM/session; no on-screen fallback was attempted.");
                if (stats.OutputCount != 1 || stats.Width != Width || stats.Height != Height)
                    throw new InvalidOperationException($"{preset}: outputs={stats.OutputCount}, dimensions={stats.Width}x{stats.Height}.");
                if ((preset == FilterPreset.Off && stats.PassCount != 0) ||
                    (preset != FilterPreset.Off && stats.PassCount < 2))
                    throw new InvalidOperationException($"{preset}: unexpected pass count {stats.PassCount}.");
                if (engine.GetOutputPathKind(outputId) != expectedPath)
                    throw new InvalidOperationException($"{preset}: output path changed.");
                Console.WriteLine($"PASS {label}/{preset}: delivered +{delivered}, rendered +{rendered}, {stats.PassCount} passes, {stats.Width}x{stats.Height}, exactly one {expectedPath} output.");
            }
        }
        finally
        {
            engine.StopCapture();
        }
    }

    private static void ThrowIfFailed(ConcurrentQueue<string> errors)
    {
        if (errors.TryPeek(out string? error))
            throw new InvalidOperationException($"Render/capture error: {error}");
    }

    private static void RequireOffDesktop(int x, int y, int width, int height)
    {
        int desktopX = GetSystemMetrics(76), desktopY = GetSystemMetrics(77);
        int desktopWidth = GetSystemMetrics(78), desktopHeight = GetSystemMetrics(79);
        if (desktopWidth <= 0 || desktopHeight <= 0)
            throw new InvalidOperationException("Cannot verify virtual desktop bounds; refusing to show test windows.");
        if ((long)x < (long)desktopX + desktopWidth && (long)x + width > desktopX &&
            (long)y < (long)desktopY + desktopHeight && (long)y + height > desktopY)
            throw new InvalidOperationException("Test bounds overlap the virtual desktop; refusing to show test windows.");
    }

    private static void AssertWindowOffDesktop(IntPtr window)
    {
        if (!GetWindowRect(window, out var rect))
            throw new InvalidOperationException("Could not verify owned test window bounds.");
        if (rect.Left != X || rect.Top != Y)
            throw new InvalidOperationException("Owned test window unexpectedly moved.");
        RequireOffDesktop(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    private static void PumpMessages()
    {
        for (int i = 0; i < 64 && PeekMessage(out var message, IntPtr.Zero, 0, 0, 1); i++)
        {
            TranslateMessage(ref message);
            DispatchMessage(ref message);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public IntPtr Window;
        public uint Id;
        public UIntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Rect rectangle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(out Message message, IntPtr window, uint min, uint max, uint remove);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessage(ref Message message);
}

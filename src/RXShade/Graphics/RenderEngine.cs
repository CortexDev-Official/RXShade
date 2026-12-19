using System.Diagnostics;
using RXShade.Capture;
using RXShade.Models;
using SharpGen.Runtime;
using Vortice.Direct3D11;

namespace RXShade.Graphics;

public readonly record struct FrameStats(
    double Fps,
    double DeliveredFps,
    double GpuMilliseconds,
    double CpuMilliseconds,
    int PassCount,
    int Width,
    int Height,
    int OutputCount)
{
    /// <summary>
    /// True when we are rendering essentially every frame the source hands us,
    /// i.e. RXShade is not the thing limiting the framerate.
    /// </summary>
    public bool KeepingUp => DeliveredFps <= 0 || Fps >= DeliveredFps * 0.97;
}

/// <summary>
/// Ties capture, filtering and presentation together.
///
/// The whole render loop runs on the Windows.Graphics.Capture worker thread:
/// a frame arrives, it goes through the shader chain, and the result is
/// blitted into every registered output window. The WPF UI thread is never
/// on the critical path, so dragging a slider cannot drop a frame.
/// </summary>
public sealed class RenderEngine : IDisposable
{
    private sealed class Output : IDisposable
    {
        public required int Id { get; init; }
        public required Presenter Presenter { get; init; }
        public required bool AspectFit { get; init; }

        /// <summary>0 = present every frame. Otherwise the minimum gap between presents.</summary>
        public long MinIntervalTicks { get; init; }

        /// <summary>
        /// Set while the output window is hidden. Presenting to an invisible
        /// swap chain still costs a fullscreen blit and a Present, which is pure
        /// waste when nothing on screen can show the result.
        /// </summary>
        public volatile bool Paused;

        private long _nextPresentTicks;

        /// <summary>
        /// Rate-limits an output. The live thumbnail does not need to run at
        /// full capture rate, and every extra Present is CPU time and a DWM
        /// composite charged against the game.
        /// </summary>
        public bool ShouldPresent(long nowTicks)
        {
            if (MinIntervalTicks <= 0) return true;
            if (nowTicks < _nextPresentTicks) return false;

            _nextPresentTicks = nowTicks + MinIntervalTicks;
            return true;
        }

        public void Dispose() => Presenter.Dispose();
    }

    private readonly object _renderLock = new();
    private readonly Dictionary<int, Output> _outputs = new();
    private readonly Dictionary<IntPtr, ID3D11ShaderResourceView> _srvCache = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private readonly GraphicsDevice _gfx;
    private readonly ShaderLibrary _shaders;
    private readonly FilterPipeline _pipeline;
    private readonly CaptureEngine _capture;

    private int _nextOutputId;
    private int _lastContentWidth;
    private int _lastContentHeight;
    private int _lastPassCount;
    private bool _disposed;
    private bool _faulted;

    // FPS accounting over a sliding ~500 ms window. Both numbers are tracked:
    // rendered tells the user what they see, delivered tells them whether the
    // ceiling is ours or the source's.
    private long _windowStartTicks;
    private long _windowStartDelivered;
    private int _windowFrames;
    private double _fps;
    private double _deliveredFps;
    private double _cpuMilliseconds;

    public FilterSettings Settings { get; } = new();
    public string AdapterDescription => _gfx.AdapterDescription;
    public bool IsCapturing => _capture.IsRunning;

    /// <summary>Frames WGC delivered (before rendering).</summary>
    public long DeliveredFrameCount => _capture.DeliveredFrameCount;

    /// <summary>Frames we fully rendered and presented.</summary>
    public long RenderedFrameCount => Interlocked.Read(ref _renderedFrames);

    private long _renderedFrames;

    /// <summary>Raised when the captured window disappears.</summary>
    public event Action? TargetClosed;

    /// <summary>Raised on an unrecoverable device error; the engine has already stopped.</summary>
    public event Action<string>? RenderFailed;

    public RenderEngine()
    {
        _gfx = GraphicsDevice.Create();
        _shaders = new ShaderLibrary(_gfx);

        // Compile everything up front so the first frame after a filter is
        // switched on does not hitch while d3dcompiler runs.
        _shaders.PrecompileAll();

        _pipeline = new FilterPipeline(_gfx, _shaders);
        _capture = new CaptureEngine(_gfx);
        _capture.FrameArrived += OnFrameArrived;
        _capture.TargetClosed += () => TargetClosed?.Invoke();
    }

    // ---- Capture control ----------------------------------------------

    public void StartCapture(CaptureTarget target, bool captureCursor = false, bool showCaptureBorder = false)
    {
        lock (_renderLock)
        {
            ClearSrvCache();
            _faulted = false;
            _capture.Start(target, captureCursor, showCaptureBorder);
            _windowStartTicks = _clock.ElapsedTicks;
            _windowStartDelivered = _capture.DeliveredFrameCount;
            _windowFrames = 0;
        }
    }

    public void StopCapture()
    {
        _capture.Stop();
        lock (_renderLock)
        {
            ClearSrvCache();
            _fps = 0;
            _windowFrames = 0;
        }
    }

    // ---- Output surfaces ----------------------------------------------

    private enum OutputOpKind { Add, Resize, Remove }

    private readonly record struct OutputOp(
        OutputOpKind Kind, int Id, IntPtr Hwnd, int Width, int Height,
        bool AspectFit, bool UseComposition, int SyncInterval, int MaxFps);

    private readonly List<OutputOp> _pendingOutputs = new();
    private readonly object _pendingLock = new();

    /// <summary>
    /// Registers a window to receive the filtered frame.
    ///
    /// QUEUED, NOT APPLIED HERE. The render thread holds _renderLock for the
    /// whole pipeline, so creating the swap chain synchronously from the UI
    /// thread blocks it - and if that thread is busy presenting, the UI stops
    /// pumping messages and Windows reports AppHangB1 (cross-thread). The
    /// presenter is built on the render thread on the next frame instead.
    /// </summary>
    /// <param name="maxFps">0 for unlimited; otherwise cap this output's present rate.</param>
    public int AddOutput(
        IntPtr hwnd, int width, int height,
        bool aspectFit, bool useComposition, int syncInterval, int maxFps = 0)
    {
        int id = Interlocked.Increment(ref _nextOutputId);

        lock (_pendingLock)
        {
            _pendingOutputs.Add(new OutputOp(
                OutputOpKind.Add, id, hwnd, width, height,
                aspectFit, useComposition, syncInterval, maxFps));
        }

        return id;
    }

    public void ResizeOutput(int id, int width, int height)
    {
        lock (_pendingLock)
        {
            _pendingOutputs.Add(new OutputOp(OutputOpKind.Resize, id, IntPtr.Zero, width, height,
                false, false, 0, 0));
        }
    }

    /// <summary>
    /// Removes an output. Applied synchronously within a bounded wait, because
    /// the caller is usually about to destroy the HWND the swap chain presents
    /// to; deferring this would let the render thread present into a dead
    /// window.
    /// </summary>
    public void RemoveOutput(int id)
    {
        bool locked = false;
        try
        {
            Monitor.TryEnter(_renderLock, TimeSpan.FromSeconds(3), ref locked);

            if (!locked)
            {
                App.Log(new TimeoutException(
                    $"RemoveOutput({id}) timed out waiting for the render thread; presenter left in place."));
                return;
            }

            ApplyPendingOutputsCore();

            if (_outputs.Remove(id, out var output))
                output.Dispose();
        }
        finally
        {
            if (locked) Monitor.Exit(_renderLock);
        }
    }

    /// <summary>
    /// Drains queued add/resize work. The caller must hold _renderLock.
    /// </summary>
    private void ApplyPendingOutputsCore()
    {
        OutputOp[] ops;
        lock (_pendingLock)
        {
            if (_pendingOutputs.Count == 0) return;
            ops = _pendingOutputs.ToArray();
            _pendingOutputs.Clear();
        }

        foreach (var op in ops)
        {
            try
            {
                switch (op.Kind)
                {
                    case OutputOpKind.Add:
                        if (_outputs.ContainsKey(op.Id)) break;

                        var presenter = new Presenter(_gfx, op.Hwnd, op.Width, op.Height, op.UseComposition)
                        {
                            SyncInterval = op.SyncInterval
                        };

                        _outputs[op.Id] = new Output
                        {
                            Id = op.Id,
                            Presenter = presenter,
                            AspectFit = op.AspectFit,
                            MinIntervalTicks = op.MaxFps > 0 ? Stopwatch.Frequency / op.MaxFps : 0
                        };
                        break;

                    case OutputOpKind.Resize:
                        if (_outputs.TryGetValue(op.Id, out var resized))
                            resized.Presenter.Resize(op.Width, op.Height);
                        break;

                    case OutputOpKind.Remove:
                        if (_outputs.Remove(op.Id, out var removed))
                            removed.Dispose();
                        break;
                }
            }
            catch (Exception ex)
            {
                // One bad output must not take the render loop down with it.
                App.Log(ex);
            }
        }
    }

    /// <summary>
    /// Stops presenting to a hidden output, or resumes when it is shown again.
    /// Cheap flag flip; the render loop reads it without taking a lock.
    /// </summary>
    public void SetOutputPaused(int id, bool paused)
    {
        if (id < 0) return;
        WithRenderLock("SetOutputPaused", () =>
        {
            ApplyPendingOutputsCore();
            if (_outputs.TryGetValue(id, out var output)) output.Paused = paused;
            return true;
        }, false);
    }

    /// <summary>Which presentation path an output ended up using.</summary>
    public string GetOutputPath(int id) => WithRenderLock("GetOutputPath", () =>
    {
        ApplyPendingOutputsCore();

        if (!_outputs.TryGetValue(id, out var output)) return "unknown";
        return output.Presenter.Path switch
        {
            PresentPath.Composition => "DirectComposition (hardware layer)",
            PresentPath.FlipModel => "flip model",
            _ => "layered bitblt (SLOW fallback)"
        };
    }, "unknown");

    public bool OutputUsesLegacySwapEffect(int id) => WithRenderLock("OutputUsesLegacySwapEffect", () =>
    {
        ApplyPendingOutputsCore();
        return _outputs.TryGetValue(id, out var output) && output.Presenter.UsesLegacySwapEffect;
    }, false);

    /// <summary>
    /// Which present path an output actually got. Used by the overlay to decide
    /// whether a hardware-composited overlay was available or whether it had to
    /// fall back to the slow layered path.
    /// </summary>
    public PresentPath? GetOutputPathKind(int id) => WithRenderLock<PresentPath?>(
        "GetOutputPathKind",
        () =>
        {
            ApplyPendingOutputsCore();
            return _outputs.TryGetValue(id, out var output) ? output.Presenter.Path : null;
        },
        null);

    /// <summary>
    /// Runs a short read-only query under _renderLock, but never blocks the
    /// caller indefinitely. These are called from the UI thread, and waiting
    /// forever on the render thread is what turns a slow frame into AppHangB1.
    /// </summary>
    private T WithRenderLock<T>(string what, Func<T> body, T fallback)
    {
        bool locked = false;
        try
        {
            Monitor.TryEnter(_renderLock, TimeSpan.FromSeconds(1), ref locked);
            return locked ? body() : fallback;
        }
        catch (Exception ex)
        {
            App.Log(ex);
            return fallback;
        }
        finally
        {
            if (locked) Monitor.Exit(_renderLock);
        }
    }

    // ---- Render loop ---------------------------------------------------

    private void OnFrameArrived(CapturedFrame frame)
    {
        if (_disposed) return;

        lock (_renderLock)
        {
            if (_disposed || _faulted) return;

            // Queued from the UI thread. Must run before the output count check,
            // otherwise a frame arriving before any output exists would leave
            // the queue stuck and the overlay would never get a presenter.
            ApplyPendingOutputsCore();

            if (_outputs.Count == 0) return;

            // Time spent inside the capture callback. If this approaches one
            // refresh interval we are the reason frames are being missed; if it
            // is small and delivery is still low, the limit is upstream of us.
            long callbackStart = Stopwatch.GetTimestamp();

            try
            {
                // WGC hands back pool-sized textures; the pipeline crops to the
                // live content region using the ratio between the two.
                var description = frame.Texture.Description;

                if (frame.ContentWidth != _lastContentWidth || frame.ContentHeight != _lastContentHeight)
                {
                    // Pool was recreated, so the old textures (and the SRVs
                    // keeping them alive) are no longer referenced.
                    ClearSrvCache();
                    _lastContentWidth = frame.ContentWidth;
                    _lastContentHeight = frame.ContentHeight;
                }

                var srv = GetOrCreateSrv(frame.Texture);
                var snapshot = Settings.Snapshot();

                // Wrapped at an hour so the wave phase never loses precision
                // in a long session.
                float time = (float)(_clock.Elapsed.TotalSeconds % 3600.0);

                PipelineOutput output = _pipeline.Process(
                    srv,
                    (int)description.Width, (int)description.Height,
                    frame.CropX, frame.CropY,
                    frame.ContentWidth, frame.ContentHeight,
                    snapshot,
                    time);

                _lastPassCount = output.PassCount;

                long nowTicks = _clock.ElapsedTicks;
                foreach (var target in _outputs.Values)
                {
                    if (target.Paused) continue;
                    if (!target.ShouldPresent(nowTicks)) continue;

                    _pipeline.BlitToPresenter(target.Presenter, output, target.AspectFit);
                    target.Presenter.Present();
                }

                Interlocked.Increment(ref _renderedFrames);

                double elapsedMs = (Stopwatch.GetTimestamp() - callbackStart) * 1000.0 / Stopwatch.Frequency;
                _cpuMilliseconds = _cpuMilliseconds * 0.9 + elapsedMs * 0.1;

                TickFps();
            }
            catch (SharpGenException ex)
            {
                // Typically device-removed (driver reset / GPU hot-swap).
                //
                // We are on a WGC worker thread, inside its FrameArrived
                // callback. Tearing the capture session down from in here can
                // deadlock inside WGC, so instead we latch a fault flag (which
                // makes every subsequent frame a no-op) and let the UI thread
                // perform the actual shutdown.
                _faulted = true;
                RenderFailed?.Invoke($"Direct3D error: {ex.Message}");
            }
        }
    }

    private ID3D11ShaderResourceView GetOrCreateSrv(ID3D11Texture2D texture)
    {
        // The frame pool rotates a small fixed set of textures, so caching by
        // native pointer means we create two SRVs per session instead of one
        // per frame. The cached SRV holds a reference, which also guarantees
        // the pointer cannot be recycled underneath us.
        IntPtr key = texture.NativePointer;
        if (_srvCache.TryGetValue(key, out var cached))
            return cached;

        var srv = _gfx.Device.CreateShaderResourceView(texture);
        _srvCache[key] = srv;
        return srv;
    }

    private void ClearSrvCache()
    {
        foreach (var srv in _srvCache.Values)
            srv.Dispose();
        _srvCache.Clear();
    }

    private void TickFps()
    {
        _windowFrames++;
        long now = _clock.ElapsedTicks;
        double elapsed = (now - _windowStartTicks) / (double)Stopwatch.Frequency;
        if (elapsed < 0.5) return;

        long deliveredNow = _capture.DeliveredFrameCount;

        _fps = _windowFrames / elapsed;
        _deliveredFps = (deliveredNow - _windowStartDelivered) / elapsed;

        _windowFrames = 0;
        _windowStartDelivered = deliveredNow;
        _windowStartTicks = now;
    }

    public FrameStats GetStats()
    {
        lock (_renderLock)
        {
            return new FrameStats(
                _fps,
                _deliveredFps,
                _pipeline.LastGpuMilliseconds,
                _cpuMilliseconds,
                _lastPassCount,
                _lastContentWidth,
                _lastContentHeight,
                _outputs.Count);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _capture.FrameArrived -= OnFrameArrived;
        _capture.Dispose();

        lock (_renderLock)
        {
            ApplyPendingOutputsCore();

            foreach (var output in _outputs.Values)
                output.Dispose();
            _outputs.Clear();

            ClearSrvCache();
            _pipeline.Dispose();
            _shaders.Dispose();
            _gfx.Dispose();
        }
    }
}

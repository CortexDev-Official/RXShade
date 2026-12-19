using System.Windows.Threading;
using RXShade.Capture;
using RXShade.Graphics;
using RXShade.Interop;

namespace RXShade.Views;

/// <summary>
/// Manages the borderless click-through overlay and keeps it glued to the
/// target window.
///
/// INPUT: the overlay is created WS_EX_TRANSPARENT | WS_EX_LAYERED and answers
/// WM_NCHITTEST with HTTRANSPARENT, so the window manager routes every click
/// and keystroke to whatever is underneath. RXShade installs no keyboard or
/// mouse hook and reads no input at all - input simply never reaches it.
/// </summary>
public sealed class OverlayController : IDisposable
{
    // 30 Hz tracking. The overlay only follows window moves and resizes, which
    // a user cannot perform anywhere near this fast; polling harder just burns
    // CPU and DWM time that the game could be using.
    private static readonly TimeSpan TrackInterval = TimeSpan.FromMilliseconds(33);

    private readonly RenderEngine _engine;
    private readonly DispatcherTimer _tracker;

    private Win32Window? _window;
    private CaptureTarget? _target;
    private int _outputId = -1;
    private bool _visible;
    private bool _disposed;

    /// <summary>
    /// True while every filter is off. The overlay then shows an identical copy
    /// of the game, so drawing it is pure cost - and on a high-refresh display
    /// that cost is the difference between 240 fps and ~60. Hidden entirely.
    /// </summary>
    private bool _suppress;

    /// <summary>True when the overlay had to fall back to a WS_EX_LAYERED window.</summary>
    private bool _usingLayered = true;

    /// <summary>Set once the fast path has been checked for input pass-through.</summary>
    private bool _inputChecked = true;

    /// <summary>Raised when the target window disappears while the overlay is up.</summary>
    public event Action? TargetLost;

    public bool IsActive => _window is not null;

    /// <summary>True when DXGI refused a flip-model swap chain on the layered window.</summary>
    public bool UsesLegacySwapEffect { get; private set; }

    /// <summary>Which presentation path the overlay ended up on.</summary>
    public PresentPath Path { get; private set; }

    public OverlayController(RenderEngine engine)
    {
        _engine = engine;
        _tracker = new DispatcherTimer(DispatcherPriority.Render) { Interval = TrackInterval };
        _tracker.Tick += (_, _) => Track();
    }

    /// <summary>
    /// Tells the overlay whether anything is actually being filtered. When it is
    /// not, the window is hidden and stops being composited: the user sees the
    /// real game with no fullscreen duplicate on top of it.
    /// </summary>
    public void SetPassthrough(bool passthrough)
    {
        if (_suppress == passthrough) return;
        _suppress = passthrough;

        if (passthrough)
        {
            SetVisible(false);
            _engine.SetOutputPaused(_outputId, true);
        }
        else
        {
            // A filter was switched on; the next Track tick shows the overlay.
            _engine.SetOutputPaused(_outputId, false);
        }
    }

    public void Start(CaptureTarget target)
    {
        Stop();
        _target = target;

        if (!NativeMethods.TryGetClientRectOnScreen(target.Handle, out var rect) || rect.Width < 2 || rect.Height < 2)
            throw new InvalidOperationException("The target window has no visible client area to cover.");

        CreateOverlay(rect);

        _lastBounds = rect;

        App.Note($"overlay: path={Path}, suppressed={_suppress}");

        if (_suppress)
        {
            // Nothing is being filtered, so there is nothing to show - and
            // nothing to draw for.
            _visible = false;
            _engine.SetOutputPaused(_outputId, true);
        }
        else
        {
            _window!.Show();
            _visible = true;

            // Must be shown before the check: WindowFromPoint ignores hidden
            // windows, so testing while hidden always "passes".
            if (!VerifyInputPasses(rect)) RebuildLayered(rect);
        }

        _tracker.Start();
    }

    /// <summary>
    /// Builds the overlay as a layered click-through window.
    ///
    /// This is the only form Windows reliably passes input through. Two attempts
    /// at a faster non-layered window both ended with the game losing mouse
    /// control, so speed is no longer traded against input: an overlay you
    /// cannot play behind is unusable regardless of framerate.
    /// </summary>
    private void CreateOverlay(NativeMethods.RECT rect)
    {
        CreateLayered(rect);
    }

    private void CreateLayered(NativeMethods.RECT rect)
    {
        _window = new Win32Window(
            "RXShade Overlay",
            rect.Left, rect.Top, rect.Width, rect.Height,
            clickThrough: true, topMost: true, toolWindow: true,
            forComposition: false, layered: true);

        _outputId = _engine.AddOutput(
            _window.Handle, rect.Width, rect.Height,
            aspectFit: false, useComposition: false, syncInterval: 0);

        Path = PresentPath.LayeredBitblt;
        UsesLegacySwapEffect = true;
        _usingLayered = true;
        _inputChecked = true;
    }

    /// <summary>
    /// Confirms the fast overlay does not swallow clicks. Returns false when
    /// Windows reports the overlay itself under the pointer, which means input
    /// would never reach the game.
    /// </summary>
    private bool VerifyInputPasses(NativeMethods.RECT rect)
    {
        if (_usingLayered || _inputChecked || _window is null) return true;

        _inputChecked = true;

        var probe = new NativeMethods.POINT
        {
            X = rect.Left + rect.Width / 2,
            Y = rect.Top + rect.Height / 2
        };

        IntPtr hit = NativeMethods.WindowFromPoint(probe);

        if (hit == _window.Handle)
        {
            App.Note("overlay: input would be blocked by the fast window, switching to layered");
            return false;
        }

        App.Note("overlay: fast path verified, input passes through");
        return true;
    }

    /// <summary>Rebuilds the overlay as a layered window, mid-session.</summary>
    private void RebuildLayered(NativeMethods.RECT rect)
    {
        bool wasVisible = _visible;

        _engine.RemoveOutput(_outputId);
        _outputId = -1;

        _window?.Hide();
        _window?.Dispose();
        _window = null;

        CreateLayered(rect);

        if (wasVisible && !_suppress)
        {
            _window!.Show();
            _visible = true;
            _engine.SetOutputPaused(_outputId, false);
        }
        else
        {
            _visible = false;
            _engine.SetOutputPaused(_outputId, true);
        }
    }

    public void Stop()
    {
        _tracker.Stop();

        if (_outputId >= 0)
        {
            _engine.RemoveOutput(_outputId);
            _outputId = -1;
        }

        _window?.Dispose();
        _window = null;
        _target = null;
        _visible = false;
        _outputId = -1;
    }

    private void Track()
    {
        if (_window is null || _target is null) return;

        if (!_target.IsAlive)
        {
            TargetLost?.Invoke();
            return;
        }

        // Nothing is being filtered, so drawing the overlay would only cost
        // frames. Stay hidden until a filter is switched on.
        if (_suppress)
        {
            SetVisible(false);
            return;
        }

        // Minimised: nothing to cover, and the client rect goes off-screen.
        if (NativeMethods.IsIconic(_target.Handle))
        {
            SetVisible(false);
            return;
        }

        // Only sit on top while the game (or RXShade itself) is the active
        // app. Without this the overlay would cover a browser after Alt-Tab.
        if (!IsTargetOrOwnAppActive())
        {
            SetVisible(false);
            return;
        }

        if (!NativeMethods.TryGetClientRectOnScreen(_target.Handle, out var rect)) return;
        if (rect.Width < 2 || rect.Height < 2)
        {
            SetVisible(false);
            return;
        }

        // ONLY reposition when the target actually moved or resized.
        //
        // Calling SetWindowPos with HWND_TOPMOST every tick makes DWM
        // re-evaluate z-order and recomposite the desktop 60 times a second
        // for no reason. That is pure overhead charged to the whole system -
        // including the game we are sitting on top of.
        if (rect.Left != _lastBounds.Left || rect.Top != _lastBounds.Top ||
            rect.Width != _lastBounds.Width || rect.Height != _lastBounds.Height)
        {
            bool resized = _window.SetBounds(rect.Left, rect.Top, rect.Width, rect.Height, topMost: true);
            _lastBounds = rect;

            if (resized)
                _engine.ResizeOutput(_outputId, rect.Width, rect.Height);
        }

        SetVisible(true);

        // First time the fast overlay becomes visible, prove it does not eat
        // clicks. If it does, rebuild as a layered window immediately.
        if (!VerifyInputPasses(rect)) RebuildLayered(rect);
    }

    private NativeMethods.RECT _lastBounds;

    private bool IsTargetOrOwnAppActive()
    {
        IntPtr foreground = NativeMethods.GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;
        if (_target is not null && foreground == _target.Handle) return true;

        NativeMethods.GetWindowThreadProcessId(foreground, out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    private void SetVisible(bool visible)
    {
        if (_window is null) return;

        // Belt and braces: a suppressed overlay must never be shown, even if a
        // caller asks for it between two settings changes.
        if (visible && _suppress) visible = false;

        if (visible == _visible) return;
        _visible = visible;

        if (visible) _window.Show();
        else _window.Hide();

        // A hidden overlay must not keep blitting fullscreen frames.
        _engine.SetOutputPaused(_outputId, !visible);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}

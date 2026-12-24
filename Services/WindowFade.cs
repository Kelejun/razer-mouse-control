using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace RazerMouseControl;

/// <summary>
/// Time-based (not step-based) opacity animation for a layered top-level window.
/// Windows hosting a system backdrop cannot be faded from XAML, so the whole HWND is faded.
/// </summary>
internal sealed class WindowFade
{
    private const uint LWA_ALPHA = 0x02;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint crKey, byte bAlpha, uint dwFlags);

    private readonly IntPtr _hwnd;
    private readonly DispatcherQueueTimer _timer;
    private readonly Stopwatch _clock = new();
    private double _from;
    private double _to;
    private double _durationMs;
    private Action? _completed;

    public double Alpha { get; private set; }

    public WindowFade(IntPtr hwnd, DispatcherQueue queue, double initialAlpha)
    {
        _hwnd = hwnd;
        _timer = queue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(8);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => Step();
        Apply(initialAlpha);
    }

    public void SetAlpha(double alpha)
    {
        _timer.Stop();
        _completed = null;
        Apply(alpha);
    }

    /// <summary>Fades from the current alpha to <paramref name="alpha"/>; replaces any running fade.</summary>
    public void To(double alpha, double ms, Action? completed = null)
    {
        _timer.Stop();
        _from = Alpha;
        _to = alpha;
        _durationMs = ms;
        _completed = completed;

        if (ms <= 0 || Math.Abs(_from - _to) < 0.5)
        {
            Apply(alpha);
            Finish();
            return;
        }

        _clock.Restart();
        _timer.Start();
    }

    public void Cancel()
    {
        _timer.Stop();
        _completed = null;
    }

    private void Step()
    {
        double t = Math.Clamp(_clock.Elapsed.TotalMilliseconds / _durationMs, 0.0, 1.0);
        double eased = 1.0 - Math.Pow(1.0 - t, 3);
        Apply(_from + (_to - _from) * eased);
        if (t >= 1.0)
        {
            _timer.Stop();
            Finish();
        }
    }

    private void Finish()
    {
        var done = _completed;
        _completed = null;
        done?.Invoke();
    }

    private void Apply(double alpha)
    {
        Alpha = Math.Clamp(alpha, 0, 255);
        SetLayeredWindowAttributes(_hwnd, 0, (byte)Math.Round(Alpha), LWA_ALPHA);
    }
}

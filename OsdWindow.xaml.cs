using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using RazerMouseControl.Models;
using RazerMouseControl.Services;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace RazerMouseControl;

public sealed partial class OsdWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int SW_SHOWNOACTIVATE = 4;
    private const int SW_HIDE = 0;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private readonly LocalizationService _loc;
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly DispatcherTimer _hideTimer;
    private bool _allowClose;

    public OsdWindow(LocalizationService loc)
    {
        _loc = loc;
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }

        // Click-through, non-activating, hidden from Alt+Tab.
        int exStyle = GetWindowLong(_hwnd, GWL_EXSTYLE);
        SetWindowLong(_hwnd, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT);

        _hideTimer = new DispatcherTimer();
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            ShowWindow(_hwnd, SW_HIDE);
        };

        _appWindow.Closing += (_, e) =>
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                ShowWindow(_hwnd, SW_HIDE);
            }
        };

        ShowWindow(_hwnd, SW_HIDE);
    }

    public void ShowDpi(DpiResult dpi, MouseSnapshot snap, int durationSeconds)
    {
        SubtitleText.Text = snap.Device?.ShortName ?? _loc.Get("osd.sensitivity");
        PrimaryText.Text = dpi.Format();
        PrimaryText.Foreground = new SolidColorBrush(Colors.White);

        var footerParts = new List<string>();
        if (snap.Battery >= 0)
            footerParts.Add($"{snap.Battery}%");
        if (snap.PollingRateHz > 0)
            footerParts.Add($"{snap.PollingRateHz} Hz");
        FooterText.Text = string.Join("  ·  ", footerParts);
        FooterText.Visibility = footerParts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        ShowAtBottomCenter(260, 118, durationSeconds);
    }

    public void ShowLowBattery(int batteryPercent, MouseSnapshot snap)
    {
        SubtitleText.Text = _loc.Get("osd.lowBattery");
        PrimaryText.Text = $"{batteryPercent}%";
        PrimaryText.Foreground = new SolidColorBrush(Color.FromArgb(255, 232, 76, 61));
        FooterText.Text = _loc.Get("osd.lowBatteryDetail");
        FooterText.Visibility = Visibility.Visible;

        ShowAtBottomCenter(280, 124, 5);
    }

    private void ShowAtBottomCenter(int logicalWidth, int logicalHeight, int durationSeconds)
    {
        var display = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
        var work = display.WorkArea;
        int x = work.X + (work.Width - logicalWidth) / 2;
        int y = work.Y + work.Height - logicalHeight - 72;

        _appWindow.MoveAndResize(new RectInt32(x, y, logicalWidth, logicalHeight));
        ShowWindow(_hwnd, SW_SHOWNOACTIVATE);

        _hideTimer.Stop();
        _hideTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(durationSeconds, 1, 10));
        _hideTimer.Start();
    }

    public void ForceClose()
    {
        _hideTimer.Stop();
        _allowClose = true;
        Close();
    }
}

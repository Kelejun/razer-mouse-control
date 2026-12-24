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
    private const int SW_SHOWNOACTIVATE = 4;
    private const int SW_HIDE = 0;
    private const byte TargetAlpha = 248;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private readonly LocalizationService _loc;
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly DispatcherTimer _hideTimer;
    private readonly WindowFade _fade;
    private bool _allowClose;
    private bool _shown;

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

        // Click-through, non-activating, layered for smooth fade, hidden from Alt+Tab.
        int exStyle = WindowChromeHelper.GetWindowLong(_hwnd, WindowChromeHelper.GWL_EXSTYLE);
        WindowChromeHelper.SetWindowLong(
            _hwnd,
            WindowChromeHelper.GWL_EXSTYLE,
            exStyle |
            WindowChromeHelper.WS_EX_TOOLWINDOW |
            WindowChromeHelper.WS_EX_NOACTIVATE |
            WindowChromeHelper.WS_EX_TRANSPARENT |
            WindowChromeHelper.WS_EX_LAYERED);

        WindowChromeHelper.ApplyFramelessDarkChrome(_hwnd);
        _fade = new WindowFade(_hwnd, DispatcherQueue, 0);
        Motion.EnableTranslation(RootCard);

        _hideTimer = new DispatcherTimer();
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            StartFadeOut();
        };

        _appWindow.Closing += (_, e) =>
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                HideImmediate();
            }
        };

        ShowWindow(_hwnd, SW_HIDE);
    }

    private void StartFadeOut()
    {
        _shown = false;
        Motion.SlideFade(RootCard, 0f, 10f, 1f, 0f, 220, enter: false);
        _fade.To(0, 220, () =>
        {
            if (!_shown) ShowWindow(_hwnd, SW_HIDE);
        });
    }

    private void HideImmediate()
    {
        _hideTimer.Stop();
        _shown = false;
        _fade.SetAlpha(0);
        ShowWindow(_hwnd, SW_HIDE);
    }

    public void ShowDpi(DpiResult dpi, MouseSnapshot snap, int durationSeconds)
    {
        var green = Color.FromArgb(255, 68, 214, 44);
        var greenTint = Color.FromArgb(36, 68, 214, 44);
        var greenStroke = Color.FromArgb(52, 68, 214, 44);

        AccentBar.Background = Motion.ColorTo(AccentBar.Background, green);
        IconBadge.Background = Motion.ColorTo(IconBadge.Background, greenTint);
        IconBadge.BorderBrush = Motion.ColorTo(IconBadge.BorderBrush, greenStroke);
        OsdIcon.Glyph = "\uE962";
        OsdIcon.Foreground = Motion.ColorTo(OsdIcon.Foreground, green);

        SubtitleText.Text = snap.Device?.ShortName ?? _loc.Get("osd.sensitivity");
        SubtitleText.Foreground = Motion.ColorTo(SubtitleText.Foreground, Color.FromArgb(255, 161, 161, 170));
        PrimaryText.Text = dpi.Format();
        PrimaryText.Foreground = Motion.ColorTo(PrimaryText.Foreground, Color.FromArgb(255, 244, 244, 245));

        FooterText.Text = _loc.Get("osd.sensitivity");
        FooterText.Visibility = Visibility.Visible;

        bool hasBattery = snap.Battery >= 0;
        bool hasPoll = snap.PollingRateHz > 0;
        MetaChipPrimary.Visibility = hasBattery ? Visibility.Visible : Visibility.Collapsed;
        MetaPrimaryText.Text = hasBattery ? $"{snap.Battery}%" : string.Empty;
        MetaChipSecondary.Visibility = hasPoll ? Visibility.Visible : Visibility.Collapsed;
        MetaSecondaryText.Text = hasPoll ? $"{snap.PollingRateHz} Hz" : string.Empty;
        OsdBatteryBar.Visibility = Visibility.Collapsed;
        MetaPanel.Visibility = (hasBattery || hasPoll) ? Visibility.Visible : Visibility.Collapsed;

        ShowAtBottomCenter(326, 92, durationSeconds);
    }

    public void ShowLowBattery(int batteryPercent, MouseSnapshot snap)
    {
        var red = Color.FromArgb(255, 239, 68, 68);
        var redTint = Color.FromArgb(40, 239, 68, 68);
        var redStroke = Color.FromArgb(64, 239, 68, 68);

        AccentBar.Background = Motion.ColorTo(AccentBar.Background, red);
        IconBadge.Background = Motion.ColorTo(IconBadge.Background, redTint);
        IconBadge.BorderBrush = Motion.ColorTo(IconBadge.BorderBrush, redStroke);
        OsdIcon.Glyph = "\uEBA0";
        OsdIcon.Foreground = Motion.ColorTo(OsdIcon.Foreground, red);

        SubtitleText.Text = _loc.Get("osd.lowBattery");
        SubtitleText.Foreground = Motion.ColorTo(SubtitleText.Foreground, Color.FromArgb(255, 248, 113, 113));
        PrimaryText.Text = $"{batteryPercent}%";
        PrimaryText.Foreground = Motion.ColorTo(PrimaryText.Foreground, red);

        FooterText.Text = _loc.Get("osd.lowBatteryDetail");
        FooterText.Visibility = Visibility.Visible;

        MetaChipPrimary.Visibility = Visibility.Collapsed;
        MetaChipSecondary.Visibility = Visibility.Collapsed;
        OsdBatteryBar.Value = Math.Clamp(batteryPercent, 0, 100);
        OsdBatteryBar.Visibility = Visibility.Visible;
        MetaPanel.Visibility = Visibility.Visible;

        ShowAtBottomCenter(342, 98, 5);
    }

    private void ShowAtBottomCenter(int logicalWidth, int logicalHeight, int durationSeconds)
    {
        // Re-triggered while still on screen (e.g. cycling DPI): keep the card in place and just pop the value.
        bool wasVisible = _shown || _fade.Alpha > 1;

        double scale = WindowChromeHelper.GetScaleFactor(_hwnd);
        int physWidth = (int)Math.Round(logicalWidth * scale);
        int physHeight = (int)Math.Round(logicalHeight * scale);
        int bottomMargin = (int)Math.Round(64 * scale);

        var display = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
        var work = display.WorkArea;
        int x = work.X + (work.Width - physWidth) / 2;
        int y = work.Y + work.Height - physHeight - bottomMargin;

        WindowChromeHelper.SetWindowPos(
            _hwnd,
            new IntPtr(-1), // HWND_TOPMOST
            x,
            y,
            physWidth,
            physHeight,
            WindowChromeHelper.SWP_NOACTIVATE);
        if (!wasVisible) _fade.SetAlpha(0);
        ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
        WindowChromeHelper.ReassertNoBorder(_hwnd);

        _shown = true;
        if (wasVisible)
        {
            _fade.To(TargetAlpha, 90);
            Motion.SlideFade(RootCard, 0f, 0f, 1f, 1f, 1, enter: true);
            Motion.Pulse(PrimaryText, 0.9f);
        }
        else
        {
            _fade.To(TargetAlpha, 180);
            Motion.SlideFade(RootCard, 14f, 0f, 0f, 1f, 300, enter: true);
        }

        _hideTimer.Stop();
        _hideTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(durationSeconds, 1, 10));
        _hideTimer.Start();
    }

    public void ForceClose()
    {
        _hideTimer.Stop();
        _fade.Cancel();
        _allowClose = true;
        Close();
    }
}


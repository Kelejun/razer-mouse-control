using System.Drawing;
using System.Runtime.InteropServices;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RazerMouseControl.Models;
using RazerMouseControl.Services;

namespace RazerMouseControl;

public partial class App : Application
{
    private const string MutexName = @"Local\Kelejun.RazerMouseControl.SingleInstance";

    private Mutex? _singleInstanceMutex;
    private DispatcherQueue? _dispatcher;
    private TaskbarIcon? _trayIcon;
    private IntPtr _currentIconHandle;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr h, uint flags, UIntPtr id, string? text);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr h, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);

    private const uint MF_STRING = 0, MF_CHECKED = 8, MF_POPUP = 0x10, MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 2, TPM_BOTTOMALIGN = 0x20, TPM_RETURNCMD = 0x100;

    private MainWindow? _panelWindow;
    private OsdWindow? _osdWindow;
    private bool _isExiting;

    public SettingsService Settings { get; } = new();
    public LocalizationService Loc { get; } = new();
    public MouseMonitorService Monitor { get; }

    public App()
    {
        InitializeComponent();
        Monitor = new MouseMonitorService(Settings);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _singleInstanceMutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            Exit();
            return;
        }

        _dispatcher = DispatcherQueue.GetForCurrentThread();
        var cfg = Settings.Load();
        Loc.ApplyLanguage(cfg.Language);
        Loc.LanguageChanged += OnLanguageChanged;

        _panelWindow = new MainWindow(this);
        _osdWindow = new OsdWindow(Loc);

        InitializeTrayIcon();

        Monitor.SnapshotChanged += OnSnapshotChanged;
        Monitor.DpiChanged += OnDpiChanged;
        Monitor.LowBatteryWarning += OnLowBatteryWarning;
        Monitor.Start();

        UpdateTrayVisual(Monitor.Snapshot);
    }

    private void InitializeTrayIcon()
    {
        _trayIcon = new TaskbarIcon
        {
            ToolTipText = Loc.Get("app.title")
        };

        _trayIcon.LeftClickCommand = new SimpleCommand(TogglePanel);
        _trayIcon.RightClickCommand = new SimpleCommand(ShowTrayMenu);
        _trayIcon.ForceCreate();
    }

    // Native popup menu: Windows positions it so it never overlaps the taskbar or leaves the screen.
    private void ShowTrayMenu()
    {
        _dispatcher?.TryEnqueue(() =>
        {
            var owner = _panelWindow?.Handle ?? IntPtr.Zero;
            if (owner == IntPtr.Zero) return;

            var langs = Loc.GetAvailableLanguages().ToList();
            var sub = CreatePopupMenu();
            bool auto = string.Equals(Loc.ConfiguredLanguage, "auto", StringComparison.OrdinalIgnoreCase);
            AppendMenuW(sub, MF_STRING | (auto ? MF_CHECKED : 0), 100, Loc.Get("tray.menu.langAuto"));
            AppendMenuW(sub, MF_SEPARATOR, 0, null);
            for (int i = 0; i < langs.Count; i++)
            {
                bool on = string.Equals(Loc.ConfiguredLanguage, langs[i].Code, StringComparison.OrdinalIgnoreCase);
                AppendMenuW(sub, MF_STRING | (on ? MF_CHECKED : 0), (UIntPtr)(101 + i), langs[i].DisplayName);
            }

            var menu = CreatePopupMenu();
            AppendMenuW(menu, MF_STRING, 1, Loc.Get("tray.menu.open"));
            AppendMenuW(menu, MF_STRING, 2, Loc.Get("tray.menu.refresh"));
            AppendMenuW(menu, MF_POPUP, (UIntPtr)(ulong)sub, Loc.Get("tray.menu.language"));
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, 3, Loc.Get("tray.menu.exit"));

            GetCursorPos(out var pt);
            SetForegroundWindow(owner);
            int cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, pt.X, pt.Y, owner, IntPtr.Zero);
            PostMessageW(owner, 0, IntPtr.Zero, IntPtr.Zero);
            DestroyMenu(menu);

            switch (cmd)
            {
                case 1: TogglePanel(); break;
                case 2: Monitor.RequestRefresh(); break;
                case 3: ShutdownApp(); break;
                case 100: SetLanguage("auto"); break;
                case >= 101 when cmd - 101 < langs.Count: SetLanguage(langs[cmd - 101].Code); break;
            }
        });
    }

    public void SetLanguage(string code)
    {
        Settings.Current.Language = code;
        Settings.Save();
        Loc.ApplyLanguage(code);
    }

    public void TogglePanel()
    {
        if (_panelWindow == null) return;
        if (_panelWindow.Visible)
        {
            _panelWindow.HidePanel();
        }
        else
        {
            _panelWindow.ShowNearTray();
        }
    }

    private void OnLanguageChanged()
    {
        _dispatcher?.TryEnqueue(() =>
        {
            UpdateTrayVisual(Monitor.Snapshot);
            _panelWindow?.ApplyLocalization();
        });
    }

    private void OnSnapshotChanged(MouseSnapshot snapshot)
    {
        _dispatcher?.TryEnqueue(() =>
        {
            UpdateTrayVisual(snapshot);
            _panelWindow?.UpdateSnapshot(snapshot);
        });
    }

    private void OnDpiChanged(DpiResult dpi, MouseSnapshot snapshot)
    {
        _dispatcher?.TryEnqueue(() =>
        {
            _osdWindow?.ShowDpi(dpi, snapshot, Settings.Current.DpiOsdDurationSeconds);
        });
    }

    private void OnLowBatteryWarning(int battery, MouseSnapshot snapshot)
    {
        _dispatcher?.TryEnqueue(() =>
        {
            _osdWindow?.ShowLowBattery(battery, snapshot);
        });
    }

    private void UpdateTrayVisual(MouseSnapshot snap)
    {
        if (_trayIcon == null || _isExiting) return;

        var newHandle = TrayIconRenderer.CreateBatteryIcon(
            snap.Connected,
            snap.Battery,
            Settings.Current.LowBatteryThreshold);

        if (newHandle != IntPtr.Zero)
        {
            var oldHandle = _currentIconHandle;
            _currentIconHandle = newHandle;
            _trayIcon.UpdateIcon(Icon.FromHandle(newHandle));
            if (oldHandle != IntPtr.Zero)
                TrayIconRenderer.DestroyIcon(oldHandle);
        }

        _trayIcon.ToolTipText = BuildTooltip(snap);
    }

    private string BuildTooltip(MouseSnapshot snap)
    {
        var title = snap.Device?.DisplayName ?? Loc.Get("app.title");
        var lines = new List<string> { title };

        if (!snap.Connected)
        {
            lines.Add(Loc.Get("tray.disconnected"));
        }
        else if (snap.BatteryVerifying)
        {
            lines.Add(snap.Battery >= 0
                ? Loc.Format("tray.batteryVerifying", snap.Battery)
                : Loc.Get("tray.batteryUnknown"));
        }
        else if (snap.Battery >= 0)
        {
            lines.Add(Loc.Format("tray.battery", snap.Battery));
        }
        else
        {
            lines.Add(Loc.Get("tray.batteryUnknown"));
        }

        if (snap.Connected && Settings.Current.DpiMonitoring && Settings.Current.DpiInTooltip)
        {
            lines.Add(Loc.Format("tray.sensitivity", snap.Dpi.Format()));
        }

        if (snap.Connected)
        {
            var hzText = snap.PollingRateHz > 0 ? $"{snap.PollingRateHz} Hz" : "-- Hz";
            lines.Add(Loc.Format("tray.pollingRate", hzText));
        }

        lines.Add(Loc.Get("tray.clickToOpen"));
        return string.Join('\n', lines);
    }

    public void ShutdownApp()
    {
        if (_isExiting) return;
        _isExiting = true;

        Monitor.SnapshotChanged -= OnSnapshotChanged;
        Monitor.DpiChanged -= OnDpiChanged;
        Monitor.LowBatteryWarning -= OnLowBatteryWarning;
        Monitor.Dispose();

        _osdWindow?.ForceClose();
        _panelWindow?.ForceClose();

        if (_trayIcon != null)
        {
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        if (_currentIconHandle != IntPtr.Zero)
        {
            TrayIconRenderer.DestroyIcon(_currentIconHandle);
            _currentIconHandle = IntPtr.Zero;
        }

        _singleInstanceMutex?.Dispose();
        Exit();
    }

    private sealed class SimpleCommand(Action execute) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute();
    }
}

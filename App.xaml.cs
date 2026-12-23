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

    private MenuFlyoutItem? _menuOpen;
    private MenuFlyoutItem? _menuRefresh;
    private MenuFlyoutSubItem? _menuLanguage;
    private MenuFlyoutItem? _menuExit;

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
        var menu = new MenuFlyout();

        _menuOpen = new MenuFlyoutItem { Text = Loc.Get("tray.menu.open") };
        _menuOpen.Click += (_, _) => TogglePanel();

        _menuRefresh = new MenuFlyoutItem { Text = Loc.Get("tray.menu.refresh") };
        _menuRefresh.Click += (_, _) => Monitor.RequestRefresh();

        _menuLanguage = new MenuFlyoutSubItem { Text = Loc.Get("tray.menu.language") };
        RebuildLanguageMenu();

        _menuExit = new MenuFlyoutItem { Text = Loc.Get("tray.menu.exit") };
        _menuExit.Click += (_, _) => ShutdownApp();

        menu.Items.Add(_menuOpen);
        menu.Items.Add(_menuRefresh);
        menu.Items.Add(_menuLanguage);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(_menuExit);

        _trayIcon = new TaskbarIcon
        {
            ToolTipText = Loc.Get("app.title"),
            ContextMenuMode = ContextMenuMode.SecondWindow,
            ContextFlyout = menu
        };

        _trayIcon.LeftClickCommand = new SimpleCommand(TogglePanel);
        _trayIcon.ForceCreate();
    }

    private void RebuildLanguageMenu()
    {
        if (_menuLanguage == null) return;
        _menuLanguage.Text = Loc.Get("tray.menu.language");
        _menuLanguage.Items.Clear();

        var autoItem = new ToggleMenuFlyoutItem
        {
            Text = Loc.Get("tray.menu.langAuto"),
            IsChecked = string.Equals(Loc.ConfiguredLanguage, "auto", StringComparison.OrdinalIgnoreCase)
        };
        autoItem.Click += (_, _) => SetLanguage("auto");
        _menuLanguage.Items.Add(autoItem);
        _menuLanguage.Items.Add(new MenuFlyoutSeparator());

        foreach (var option in Loc.GetAvailableLanguages())
        {
            var code = option.Code;
            var item = new ToggleMenuFlyoutItem
            {
                Text = option.DisplayName,
                IsChecked = string.Equals(Loc.ConfiguredLanguage, code, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += (_, _) => SetLanguage(code);
            _menuLanguage.Items.Add(item);
        }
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
            if (_menuOpen != null) _menuOpen.Text = Loc.Get("tray.menu.open");
            if (_menuRefresh != null) _menuRefresh.Text = Loc.Get("tray.menu.refresh");
            if (_menuExit != null) _menuExit.Text = Loc.Get("tray.menu.exit");
            RebuildLanguageMenu();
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

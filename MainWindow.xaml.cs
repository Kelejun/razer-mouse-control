using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RazerMouseControl.Models;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace RazerMouseControl;

public sealed partial class MainWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;
    private const int PanelWidth = 340;
    private const int PanelHeight = 400;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private readonly App _app;
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly List<Button> _stageButtons = [];
    private readonly List<Button> _pollButtons = [];
    private readonly List<TextBox> _stageInputBoxes = [];

    private int[] _renderedStages = [];
    private int[] _editingBefore = [];
    private bool _suppressPrefEvents;
    private bool _allowClose;

    public new bool Visible { get; private set; }

    public MainWindow(App app)
    {
        _app = app;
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

        int exStyle = GetWindowLong(_hwnd, GWL_EXSTYLE);
        SetWindowLong(_hwnd, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW);

        _appWindow.Closing += (_, e) =>
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                HidePanel();
            }
        };

        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated && Visible)
            {
                HidePanel();
            }
        };

        BuildPollingRateButtons([125, 500, 1000]);
        ApplyLocalization();
        LoadPreferencesIntoUi();
        UpdateSnapshot(_app.Monitor.Snapshot);
        ShowWindow(_hwnd, SW_HIDE);
    }

    public void ShowNearTray()
    {
        var display = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
        var work = display.WorkArea;
        int x = work.X + work.Width - PanelWidth - 12;
        int y = work.Y + work.Height - PanelHeight - 12;

        _appWindow.MoveAndResize(new RectInt32(x, y, PanelWidth, PanelHeight));
        Visible = true;
        ShowWindow(_hwnd, SW_SHOW);
        SetForegroundWindow(_hwnd);
        UpdateSnapshot(_app.Monitor.Snapshot);
    }

    public void HidePanel()
    {
        Visible = false;
        StageEditorPanel.Visibility = Visibility.Collapsed;
        ShowWindow(_hwnd, SW_HIDE);
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    public void ApplyLocalization()
    {
        var loc = _app.Loc;
        var snap = _app.Monitor.Snapshot;

        DeviceTitleText.Text = snap.Device?.ShortName ?? loc.Get("app.title");
        BatteryCaptionText.Text = loc.Get("panel.battery");
        SensitivityCaptionText.Text = loc.Get("panel.sensitivity");
        StagesHeaderText.Text = loc.Get("panel.sensitivity");
        PollingRateCaptionText.Text = loc.Get("panel.pollingRate");
        StageEditorHeaderText.Text = loc.Get("panel.editHeader");
        SaveStagesButton.Content = loc.Get("panel.saveToMouse");
        CancelStagesButton.Content = loc.Get("panel.cancel");
        PrefsHeaderText.Text = loc.Get("panel.settings.title");
        LanguageLabelText.Text = loc.Get("panel.settings.language");
        DpiOsdToggle.Header = loc.Get("panel.settings.dpiOsd");
        LowBatteryOsdToggle.Header = loc.Get("panel.settings.lowBatteryOsd");
        AllowWritesToggle.Header = loc.Get("panel.settings.allowHardwareWrites");
        LowThresholdLabelText.Text = loc.Get("panel.settings.lowBatteryThreshold");

        ToolTipService.SetToolTip(RefreshButton, loc.Get("panel.refresh"));
        ToolTipService.SetToolTip(EditStagesButton, loc.Get("panel.editStages"));
        ToolTipService.SetToolTip(PrefsToggleButton, loc.Get("panel.settings.title"));

        PopulateLanguageCombo();
        UpdateSnapshot(snap);
    }

    private void PopulateLanguageCombo()
    {
        _suppressPrefEvents = true;
        try
        {
            LanguageCombo.Items.Clear();
            var autoItem = new ComboBoxItem
            {
                Content = _app.Loc.Get("tray.menu.langAuto"),
                Tag = "auto"
            };
            LanguageCombo.Items.Add(autoItem);

            ComboBoxItem? selected = string.Equals(_app.Loc.ConfiguredLanguage, "auto", StringComparison.OrdinalIgnoreCase)
                ? autoItem
                : null;

            foreach (var lang in _app.Loc.GetAvailableLanguages())
            {
                var item = new ComboBoxItem { Content = lang.DisplayName, Tag = lang.Code };
                LanguageCombo.Items.Add(item);
                if (string.Equals(_app.Loc.ConfiguredLanguage, lang.Code, StringComparison.OrdinalIgnoreCase))
                    selected = item;
            }

            LanguageCombo.SelectedItem = selected ?? autoItem;
        }
        finally
        {
            _suppressPrefEvents = false;
        }
    }

    private void LoadPreferencesIntoUi()
    {
        _suppressPrefEvents = true;
        try
        {
            var cfg = _app.Settings.Current;
            DpiOsdToggle.IsOn = cfg.DpiOsdEnabled;
            LowBatteryOsdToggle.IsOn = cfg.LowBatteryOsdEnabled;
            AllowWritesToggle.IsOn = cfg.AllowHardwareWrites;
            LowThresholdBox.Value = cfg.LowBatteryThreshold;
        }
        finally
        {
            _suppressPrefEvents = false;
        }
    }

    public void UpdateSnapshot(MouseSnapshot snap)
    {
        var loc = _app.Loc;
        var cfg = _app.Settings.Current;

        DeviceTitleText.Text = snap.Device?.ShortName ?? loc.Get("app.title");

        if (snap.Connected && snap.Battery >= 0)
        {
            BatteryValueText.Text = $"{snap.Battery}%";
            BatteryBar.Value = snap.Battery;
            var barColor = snap.Battery <= cfg.LowBatteryThreshold
                ? Color.FromArgb(255, 232, 76, 61)
                : snap.Battery <= 25
                    ? Color.FromArgb(255, 243, 156, 18)
                    : Color.FromArgb(255, 68, 214, 44);
            BatteryBar.Foreground = new SolidColorBrush(barColor);
        }
        else
        {
            BatteryValueText.Text = "--";
            BatteryBar.Value = 0;
        }

        DpiValueText.Text = snap.Connected && snap.Dpi.IsValid()
            ? snap.Dpi.Format()
            : "-- DPI";

        PollingRateValueText.Text = snap.Connected && snap.PollingRateHz > 0
            ? $"{snap.PollingRateHz} Hz"
            : "-- Hz";

        var values = snap.Stages.Values;
        if (!_renderedStages.SequenceEqual(values))
        {
            RebuildStageButtons(values);
        }

        bool pending = snap.WriteState == HardwareWriteState.Pending;
        bool canWrite = snap.Connected && cfg.AllowHardwareWrites && !pending;
        int activeDpi = snap.Dpi.X == snap.Dpi.Y ? snap.Dpi.X : -1;

        for (int i = 0; i < _stageButtons.Count; i++)
        {
            var btn = _stageButtons[i];
            int dpi = (int)btn.Tag;
            bool selected = snap.Connected && dpi == activeDpi;
            btn.IsEnabled = canWrite;
            btn.Background = new SolidColorBrush(selected
                ? Color.FromArgb(255, 68, 214, 44)
                : Color.FromArgb(40, 255, 255, 255));
            btn.Foreground = new SolidColorBrush(selected
                ? Color.FromArgb(255, 16, 16, 16)
                : Colors.White);
        }

        for (int i = 0; i < _pollButtons.Count; i++)
        {
            var btn = _pollButtons[i];
            int hz = (int)btn.Tag;
            bool selected = snap.Connected && snap.PollingRateHz == hz;
            btn.IsEnabled = canWrite && snap.PollingRateHz > 0;
            btn.Background = new SolidColorBrush(selected
                ? Color.FromArgb(255, 68, 214, 44)
                : Color.FromArgb(40, 255, 255, 255));
            btn.Foreground = new SolidColorBrush(selected
                ? Color.FromArgb(255, 16, 16, 16)
                : Colors.White);
        }

        EditStagesButton.IsEnabled = snap.Connected && snap.Stages.IsHardware && cfg.AllowHardwareWrites && !pending;

        // Status message
        string status = "";
        if (!snap.Connected) status = loc.Get("panel.status.disconnected");
        else if (pending) status = "";
        else if (snap.WriteState == HardwareWriteState.DpiNotConfirmed) status = loc.Get("panel.status.dpiNotConfirmed");
        else if (snap.WriteState == HardwareWriteState.StageNotConfirmed) status = loc.Get("panel.status.stageNotConfirmed");
        else if (snap.WriteState == HardwareWriteState.PollRateNotConfirmed) status = loc.Get("panel.status.pollNotConfirmed");
        else if (values.Length == 0) status = loc.Get("panel.status.noStages");
        else if (cfg.DpiStagesAuto && !snap.Stages.IsHardware) status = loc.Get("panel.status.fallbackStages");
        else if (activeDpi < 0 && snap.Dpi.X > 0 && snap.Dpi.Y > 0) status = loc.Get("panel.status.outsideStages");

        if (snap.Connected && !cfg.AllowHardwareWrites && !pending &&
            snap.WriteState is not (HardwareWriteState.DpiNotConfirmed or HardwareWriteState.StageNotConfirmed or HardwareWriteState.PollRateNotConfirmed))
        {
            if (!string.IsNullOrEmpty(status)) status += "  |  ";
            status += loc.Get("panel.status.readOnly");
        }

        if (snap.Connected && !pending && !snap.Dpi.IsValid() && string.IsNullOrEmpty(status))
            status = loc.Get("panel.status.waitingDpi");

        StatusText.Text = status;
        StatusText.Visibility = string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RebuildStageButtons(int[] values)
    {
        _renderedStages = values.ToArray();
        StageButtonsGrid.Children.Clear();
        StageButtonsGrid.ColumnDefinitions.Clear();
        _stageButtons.Clear();

        for (int i = 0; i < values.Length; i++)
        {
            StageButtonsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int dpi = values[i];
            var btn = new Button
            {
                Content = dpi.ToString(),
                Tag = dpi,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(4, 7, 4, 7),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(0),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            };
            btn.Click += (_, _) => _app.Monitor.RequestDpiChange(dpi);
            Grid.SetColumn(btn, i);
            StageButtonsGrid.Children.Add(btn);
            _stageButtons.Add(btn);
        }
    }

    private void BuildPollingRateButtons(int[] rates)
    {
        PollingRateGrid.Children.Clear();
        _pollButtons.Clear();

        for (int i = 0; i < rates.Length; i++)
        {
            int hz = rates[i];
            var btn = new Button
            {
                Content = $"{hz} Hz",
                Tag = hz,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(4, 7, 4, 7),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(0),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            };
            btn.Click += (_, _) => _app.Monitor.RequestPollingRateChange(hz);
            Grid.SetColumn(btn, i);
            PollingRateGrid.Children.Add(btn);
            _pollButtons.Add(btn);
        }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _app.Monitor.RequestRefresh();

    private void OnPrefsToggleClick(object sender, RoutedEventArgs e)
    {
        PreferencesPanel.Visibility = PreferencesPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void OnEditStagesClick(object sender, RoutedEventArgs e)
    {
        if (StageEditorPanel.Visibility == Visibility.Visible)
        {
            StageEditorPanel.Visibility = Visibility.Collapsed;
            return;
        }

        var snap = _app.Monitor.Snapshot;
        if (!snap.Stages.IsHardware || snap.Stages.Values.Length == 0)
            return;

        _editingBefore = snap.Stages.Values.ToArray();
        _stageInputBoxes.Clear();
        StageEditorInputs.Children.Clear();
        StageEditorErrorText.Visibility = Visibility.Collapsed;

        for (int i = 0; i < _editingBefore.Length; i++)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var label = new TextBlock
            {
                Text = _app.Loc.Format("panel.stage", i + 1),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            var box = new TextBox
            {
                Text = _editingBefore[i].ToString(),
                MaxLength = 5
            };
            Grid.SetColumn(box, 1);
            row.Children.Add(label);
            row.Children.Add(box);
            StageEditorInputs.Children.Add(row);
            _stageInputBoxes.Add(box);
        }

        StageEditorPanel.Visibility = Visibility.Visible;
    }

    private void OnCancelStagesClick(object sender, RoutedEventArgs e)
    {
        StageEditorPanel.Visibility = Visibility.Collapsed;
        StageEditorErrorText.Visibility = Visibility.Collapsed;
    }

    private void OnSaveStagesClick(object sender, RoutedEventArgs e)
    {
        var values = new int[_stageInputBoxes.Count];
        var seen = new HashSet<int>();
        for (int i = 0; i < _stageInputBoxes.Count; i++)
        {
            if (!int.TryParse(_stageInputBoxes[i].Text.Trim(), out int v) ||
                v < 100 || v > 14000 || !seen.Add(v))
            {
                StageEditorErrorText.Text = _app.Loc.Get("panel.editInvalid");
                StageEditorErrorText.Visibility = Visibility.Visible;
                _stageInputBoxes[i].Focus(FocusState.Programmatic);
                return;
            }
            values[i] = v;
        }

        StageEditorPanel.Visibility = Visibility.Collapsed;
        StageEditorErrorText.Visibility = Visibility.Collapsed;
        _app.Monitor.RequestStageEdit(new StageEditRequest(_editingBefore, values));
    }

    private void OnLanguageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressPrefEvents) return;
        if (LanguageCombo.SelectedItem is ComboBoxItem { Tag: string code })
        {
            _app.SetLanguage(code);
        }
    }

    private void OnPreferenceToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressPrefEvents) return;
        var cfg = _app.Settings.Current;
        cfg.DpiOsdEnabled = DpiOsdToggle.IsOn;
        cfg.LowBatteryOsdEnabled = LowBatteryOsdToggle.IsOn;
        cfg.AllowHardwareWrites = AllowWritesToggle.IsOn;
        _app.Settings.Save();
        _app.Monitor.NotifySettingsChanged();
        UpdateSnapshot(_app.Monitor.Snapshot);
    }

    private void OnLowThresholdChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_suppressPrefEvents || double.IsNaN(args.NewValue)) return;
        _app.Settings.Current.LowBatteryThreshold = (int)Math.Clamp(Math.Round(args.NewValue), 1, 100);
        _app.Settings.Save();
        UpdateSnapshot(_app.Monitor.Snapshot);
    }
}

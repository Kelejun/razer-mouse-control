using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using RazerMouseControl.Models;
using RazerMouseControl.Services;
using Windows.Foundation;
using Windows.UI;
using WinRT.Interop;

namespace RazerMouseControl;

public sealed partial class MainWindow : Window
{
    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;

    private const double PanelLogicalWidth = 368;
    private const double MinPanelLogicalHeight = 250;
    private const double ShowFadeMs = 160;
    private const double HideFadeMs = 110;

    private static readonly Color RazerGreen = Color.FromArgb(255, 68, 214, 44);
    private static readonly Color RazerGreenTint = Color.FromArgb(36, 68, 214, 44);
    private static readonly Color RazerGreenStroke = Color.FromArgb(52, 68, 214, 44);
    private static readonly Color WarningAmber = Color.FromArgb(255, 245, 158, 11);
    private static readonly Color DangerRed = Color.FromArgb(255, 239, 68, 68);
    private static readonly Color DangerRedTint = Color.FromArgb(34, 239, 68, 68);
    private static readonly Color DangerRedStroke = Color.FromArgb(72, 239, 68, 68);
    private static readonly Color MutedGray = Color.FromArgb(255, 130, 130, 140);
    private static readonly Color MutedGrayTint = Color.FromArgb(32, 160, 160, 170);
    private static readonly Color CardStrokeDefault = Color.FromArgb(31, 255, 255, 255);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private readonly App _app;
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly WindowFade _fade;
    private readonly List<ToggleButton> _stageButtons = [];
    private readonly List<ToggleButton> _pollButtons = [];
    private readonly List<NumberBox> _stageInputBoxes = [];

    private double _currentLogicalHeight = MinPanelLogicalHeight;
    private double _targetLogicalHeight = MinPanelLogicalHeight;

    private int[] _renderedStages = [];
    private int[] _editingBefore = [];
    private int _activeDpi = -1;
    private int _activeHz = -1;
    private bool _suppressPrefEvents;
    private bool _allowClose;

    public new bool Visible { get; private set; }
    public IntPtr Handle => _hwnd;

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

        // Layered so the whole window (including the acrylic backdrop) can fade in and out.
        int exStyle = WindowChromeHelper.GetWindowLong(_hwnd, WindowChromeHelper.GWL_EXSTYLE);
        WindowChromeHelper.SetWindowLong(
            _hwnd,
            WindowChromeHelper.GWL_EXSTYLE,
            exStyle | WindowChromeHelper.WS_EX_TOOLWINDOW | WindowChromeHelper.WS_EX_LAYERED);
        WindowChromeHelper.ApplyFramelessDarkChrome(_hwnd);
        _fade = new WindowFade(_hwnd, DispatcherQueue, 0);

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
            else if (e.WindowActivationState != WindowActivationState.Deactivated)
            {
                WindowChromeHelper.ReassertNoBorder(_hwnd);
            }
        };

        // Sections that appear/disappear fade and slide instead of popping.
        Motion.EnableTranslation(RootContent);
        Motion.UseImplicitVisibility(StageEditorPanel);
        Motion.UseImplicitVisibility(PreferencesPanel);
        Motion.UseImplicitVisibility(StatusBanner, 6f);
        Motion.UseImplicitVisibility(StageEditorErrorBanner, 6f);

        BuildPollingRateButtons([125, 500, 1000]);
        ApplyLocalization();
        LoadPreferencesIntoUi();
        UpdateSnapshot(_app.Monitor.Snapshot);
        ShowWindow(_hwnd, SW_HIDE);
        RootGrid.Loaded += (_, _) => ButtonMotion.AttachTree(RootGrid);
    }

    private double MeasureTargetLogicalHeight()
    {
        double scale = WindowChromeHelper.GetScaleFactor(_hwnd);
        var display = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
        var work = display.WorkArea;
        double maxLogicalHeight = Math.Max(MinPanelLogicalHeight, (work.Height / scale) - 24);

        RootContent.Measure(new Size(PanelLogicalWidth, double.PositiveInfinity));
        return Math.Clamp(Math.Ceiling(RootContent.DesiredSize.Height) + 2, MinPanelLogicalHeight, maxLogicalHeight);
    }

    private void ApplyWindowBounds(double logicalHeight)
    {
        double scale = WindowChromeHelper.GetScaleFactor(_hwnd);
        var display = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
        var work = display.WorkArea;

        int physWidth = (int)Math.Round(PanelLogicalWidth * scale);
        int physHeight = (int)Math.Round(logicalHeight * scale);
        int margin = (int)Math.Round(12 * scale);

        int x = work.X + work.Width - physWidth - margin;
        int y = work.Y + work.Height - physHeight - margin;

        WindowChromeHelper.SetWindowPos(
            _hwnd,
            IntPtr.Zero,
            x,
            y,
            physWidth,
            physHeight,
            WindowChromeHelper.SWP_NOZORDER | WindowChromeHelper.SWP_NOACTIVATE);
    }

    private void UpdatePanelHeight(bool animate)
    {
        double target = MeasureTargetLogicalHeight();

        if (!animate || !Visible)
        {
            _currentLogicalHeight = target;
            _targetLogicalHeight = target;
            ApplyWindowBounds(target);
            return;
        }

        if (Math.Abs(target - _targetLogicalHeight) <= 2.0)
            return;

        // Snap the window once (per-frame SetWindowPos on an acrylic window stutters),
        // then glide the content on the compositor thread.
        double delta = target - _currentLogicalHeight;
        _currentLogicalHeight = target;
        _targetLogicalHeight = target;
        ApplyWindowBounds(target);

        if (delta > 0)
            Motion.SlideFade(RootContent, (float)delta, 0f, 0.55f, 1f, 280, enter: true);
        else
            Motion.SlideFade(RootContent, 0f, 0f, 0.7f, 1f, 220, enter: true);
    }

    public void ShowNearTray()
    {
        Visible = true;
        UpdateSnapshot(_app.Monitor.Snapshot);
        UpdatePanelHeight(animate: false);

        _fade.SetAlpha(0);
        ShowWindow(_hwnd, SW_SHOW);
        WindowChromeHelper.ReassertNoBorder(_hwnd);
        SetForegroundWindow(_hwnd);

        _fade.To(255, ShowFadeMs);
        Motion.Entrance(RootContent.Children);
    }

    public void HidePanel()
    {
        if (!Visible) return;

        Visible = false;
        StageEditorPanel.Visibility = Visibility.Collapsed;
        StageEditorErrorBanner.Visibility = Visibility.Collapsed;
        UpdateHeaderButtonStates();

        _fade.To(0, HideFadeMs, () =>
        {
            if (!Visible) ShowWindow(_hwnd, SW_HIDE);
        });
    }

    public void ForceClose()
    {
        _fade.Cancel();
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
        DpiOsdLabelText.Text = loc.Get("panel.settings.dpiOsd");
        LowBatteryOsdLabelText.Text = loc.Get("panel.settings.lowBatteryOsd");
        AllowWritesLabelText.Text = loc.Get("panel.settings.allowHardwareWrites");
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

    /// <summary>The header toggles are real ToggleButtons; the system checked-state visuals do the rest.</summary>
    private void UpdateHeaderButtonStates()
    {
        EditStagesButton.IsChecked = StageEditorPanel.Visibility == Visibility.Visible;
        PrefsToggleButton.IsChecked = PreferencesPanel.Visibility == Visibility.Visible;
    }

    private void SetText(TextBlock block, string text)
    {
        if (block.Text == text) return;
        bool hadValue = block.Text.Length > 0 && !block.Text.StartsWith("--");
        block.Text = text;
        if (Visible && hadValue && !text.StartsWith("--")) Motion.Pulse(block, 0.94f);
    }

    public void UpdateSnapshot(MouseSnapshot snap)
    {
        var loc = _app.Loc;
        var cfg = _app.Settings.Current;

        DeviceTitleText.Text = snap.Device?.ShortName ?? loc.Get("app.title");

        bool isLowBattery = snap.Connected && snap.Battery >= 0 && snap.Battery <= cfg.LowBatteryThreshold;
        bool isWarnBattery = snap.Connected && snap.Battery > cfg.LowBatteryThreshold && snap.Battery <= 25;

        Color badgeTint, badgeStroke, badgeInk;
        if (!snap.Connected)
        {
            (badgeTint, badgeStroke, badgeInk) = (MutedGrayTint, CardStrokeDefault, MutedGray);
            ConnectionSubText.Text = loc.Get("panel.status.disconnected");
        }
        else if (isLowBattery)
        {
            (badgeTint, badgeStroke, badgeInk) = (DangerRedTint, DangerRedStroke, DangerRed);
            ConnectionSubText.Text = loc.Get("osd.lowBattery");
        }
        else
        {
            (badgeTint, badgeStroke, badgeInk) = (RazerGreenTint, RazerGreenStroke, RazerGreen);
            ConnectionSubText.Text = snap.PollingRateHz > 0 ? $"{snap.PollingRateHz} Hz" : loc.Get("app.title");
        }
        DeviceBadge.Background = Motion.ColorTo(DeviceBadge.Background, badgeTint);
        DeviceBadge.BorderBrush = Motion.ColorTo(DeviceBadge.BorderBrush, badgeStroke);
        DeviceBadgeIcon.Foreground = Motion.ColorTo(DeviceBadgeIcon.Foreground, badgeInk);
        ConnectionDot.Fill = Motion.ColorTo(ConnectionDot.Fill, badgeInk);

        if (snap.Connected && snap.Battery >= 0)
        {
            SetText(BatteryValueText, $"{snap.Battery}%");
            Motion.ValueTo(BatteryBar, snap.Battery);

            var accentColor = isLowBattery ? DangerRed : isWarnBattery ? WarningAmber : RazerGreen;
            BatteryBar.Foreground = Motion.ColorTo(BatteryBar.Foreground, accentColor);
            BatteryGlyph.Foreground = Motion.ColorTo(BatteryGlyph.Foreground, accentColor);
            BatteryGlyph.Glyph = isLowBattery ? "\uEBA0" : "\uE83F";
            BatteryCard.BorderBrush = Motion.ColorTo(BatteryCard.BorderBrush, isLowBattery ? DangerRedStroke : CardStrokeDefault);
        }
        else
        {
            BatteryValueText.Text = "--";
            Motion.ValueTo(BatteryBar, 0);
            BatteryBar.Foreground = Motion.ColorTo(BatteryBar.Foreground, MutedGray);
            BatteryGlyph.Foreground = Motion.ColorTo(BatteryGlyph.Foreground, MutedGray);
            BatteryGlyph.Glyph = "\uE83F";
            BatteryCard.BorderBrush = Motion.ColorTo(BatteryCard.BorderBrush, CardStrokeDefault);
        }

        SetText(DpiValueText, snap.Connected && snap.Dpi.IsValid() ? snap.Dpi.Format() : "-- DPI");
        SetText(PollingRateValueText, snap.Connected && snap.PollingRateHz > 0 ? $"{snap.PollingRateHz} Hz" : "-- Hz");

        var values = snap.Stages.Values;
        if (!_renderedStages.SequenceEqual(values))
        {
            RebuildStageButtons(values);
        }

        bool pending = snap.WriteState == HardwareWriteState.Pending;
        bool canWrite = snap.Connected && cfg.AllowHardwareWrites && !pending;
        _activeDpi = snap.Connected && snap.Dpi.X == snap.Dpi.Y ? snap.Dpi.X : -1;
        _activeHz = snap.Connected ? snap.PollingRateHz : -1;
        int activeStageIndex = -1;

        for (int i = 0; i < _stageButtons.Count; i++)
        {
            var btn = _stageButtons[i];
            bool selected = (int)btn.Tag == _activeDpi;
            if (selected) activeStageIndex = i;
            btn.IsEnabled = canWrite;
            btn.IsChecked = selected;
        }

        SetText(ActiveStageBadgeText, activeStageIndex >= 0
            ? loc.Format("panel.stage", activeStageIndex + 1)
            : string.Empty);

        foreach (var btn in _pollButtons)
        {
            btn.IsEnabled = canWrite && snap.PollingRateHz > 0;
            btn.IsChecked = (int)btn.Tag == _activeHz;
        }

        EditStagesButton.IsEnabled = snap.Connected && snap.Stages.IsHardware && cfg.AllowHardwareWrites && !pending;
        BusyBar.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;

        string status = "";
        bool isWarning = false;
        if (!snap.Connected)
        {
            status = loc.Get("panel.status.disconnected");
            isWarning = true;
        }
        else if (pending) status = "";
        else if (snap.WriteState == HardwareWriteState.DpiNotConfirmed) { status = loc.Get("panel.status.dpiNotConfirmed"); isWarning = true; }
        else if (snap.WriteState == HardwareWriteState.StageNotConfirmed) { status = loc.Get("panel.status.stageNotConfirmed"); isWarning = true; }
        else if (snap.WriteState == HardwareWriteState.PollRateNotConfirmed) { status = loc.Get("panel.status.pollNotConfirmed"); isWarning = true; }
        else if (values.Length == 0) status = loc.Get("panel.status.noStages");
        else if (cfg.DpiStagesAuto && !snap.Stages.IsHardware) status = loc.Get("panel.status.fallbackStages");
        else if (_activeDpi < 0 && snap.Dpi.X > 0 && snap.Dpi.Y > 0) status = loc.Get("panel.status.outsideStages");

        if (snap.Connected && !cfg.AllowHardwareWrites && !pending &&
            snap.WriteState is not (HardwareWriteState.DpiNotConfirmed or HardwareWriteState.StageNotConfirmed or HardwareWriteState.PollRateNotConfirmed))
        {
            if (!string.IsNullOrEmpty(status)) status += "  ·  ";
            status += loc.Get("panel.status.readOnly");
        }

        if (snap.Connected && !pending && !snap.Dpi.IsValid() && string.IsNullOrEmpty(status))
            status = loc.Get("panel.status.waitingDpi");

        if (!string.IsNullOrEmpty(status))
        {
            StatusBanner.Message = status;
            StatusBanner.Severity = isWarning ? InfoBarSeverity.Warning : InfoBarSeverity.Informational;
        }
        StatusBanner.Visibility = string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;

        UpdateHeaderButtonStates();
        if (Visible)
        {
            UpdatePanelHeight(animate: true);
        }
    }

    private ToggleButton CreateSegmentButton(string content, int tag)
    {
        var btn = new ToggleButton
        {
            Content = content,
            Tag = tag,
            Style = (Style)Application.Current.Resources["SegmentToggleButtonStyle"]
        };
        ButtonMotion.Attach(btn);
        return btn;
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
            var btn = CreateSegmentButton(dpi.ToString(), dpi);
            btn.Click += (_, _) =>
            {
                _app.Monitor.RequestDpiChange(dpi);
                // Selection only follows confirmed hardware state, never the optimistic click.
                btn.IsChecked = dpi == _activeDpi;
            };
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
            var btn = CreateSegmentButton($"{hz} Hz", hz);
            btn.Click += (_, _) =>
            {
                _app.Monitor.RequestPollingRateChange(hz);
                btn.IsChecked = hz == _activeHz;
            };
            Grid.SetColumn(btn, i);
            PollingRateGrid.Children.Add(btn);
            _pollButtons.Add(btn);
        }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        Motion.Spin(RefreshIcon);
        _app.Monitor.RequestRefresh();
    }

    private void OnPrefsToggleClick(object sender, RoutedEventArgs e)
    {
        PreferencesPanel.Visibility = PreferencesPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        UpdateHeaderButtonStates();
        if (Visible) UpdatePanelHeight(animate: true);
    }

    private void OnEditStagesClick(object sender, RoutedEventArgs e)
    {
        if (StageEditorPanel.Visibility == Visibility.Visible)
        {
            StageEditorPanel.Visibility = Visibility.Collapsed;
            UpdateHeaderButtonStates();
            if (Visible) UpdatePanelHeight(animate: true);
            return;
        }

        var snap = _app.Monitor.Snapshot;
        if (!snap.Stages.IsHardware || snap.Stages.Values.Length == 0)
        {
            UpdateHeaderButtonStates();
            return;
        }

        _editingBefore = snap.Stages.Values.ToArray();
        _stageInputBoxes.Clear();
        StageEditorInputs.Children.Clear();
        StageEditorErrorBanner.Visibility = Visibility.Collapsed;

        for (int i = 0; i < _editingBefore.Length; i++)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var label = new TextBlock
            {
                Text = _app.Loc.Format("panel.stage", i + 1),
                FontSize = 12,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextSecondaryBrush"],
                VerticalAlignment = VerticalAlignment.Center
            };
            var box = new NumberBox
            {
                Value = _editingBefore[i],
                Minimum = 100,
                Maximum = 14000,
                SmallChange = 50,
                LargeChange = 400,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(7)
            };
            Grid.SetColumn(box, 1);
            row.Children.Add(label);
            row.Children.Add(box);
            StageEditorInputs.Children.Add(row);
            _stageInputBoxes.Add(box);
        }

        StageEditorPanel.Visibility = Visibility.Visible;
        Motion.Entrance(StageEditorInputs.Children, 8f, 40);
        UpdateHeaderButtonStates();
        if (Visible) UpdatePanelHeight(animate: true);
    }

    private void OnCancelStagesClick(object sender, RoutedEventArgs e)
    {
        StageEditorPanel.Visibility = Visibility.Collapsed;
        StageEditorErrorBanner.Visibility = Visibility.Collapsed;
        UpdateHeaderButtonStates();
        if (Visible) UpdatePanelHeight(animate: true);
    }

    private void OnSaveStagesClick(object sender, RoutedEventArgs e)
    {
        var values = new int[_stageInputBoxes.Count];
        var seen = new HashSet<int>();
        for (int i = 0; i < _stageInputBoxes.Count; i++)
        {
            double raw = _stageInputBoxes[i].Value;
            int v = double.IsNaN(raw) ? -1 : (int)Math.Round(raw);
            if (v < 100 || v > 14000 || !seen.Add(v))
            {
                StageEditorErrorBanner.Message = _app.Loc.Get("panel.editInvalid");
                StageEditorErrorBanner.Visibility = Visibility.Visible;
                _stageInputBoxes[i].Focus(FocusState.Programmatic);
                Motion.Pulse(_stageInputBoxes[i], 0.96f);
                if (Visible) UpdatePanelHeight(animate: true);
                return;
            }
            values[i] = v;
        }

        StageEditorPanel.Visibility = Visibility.Collapsed;
        StageEditorErrorBanner.Visibility = Visibility.Collapsed;
        UpdateHeaderButtonStates();
        UpdatePanelHeight(animate: true);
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

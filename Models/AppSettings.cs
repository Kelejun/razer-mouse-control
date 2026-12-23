namespace RazerMouseControl.Models;

public sealed class AppSettings
{
    public string Language { get; set; } = "auto";
    public int RefreshIntervalSeconds { get; set; } = 300;
    public int ReconnectIntervalSeconds { get; set; } = 3;
    public int LowBatteryThreshold { get; set; } = 15;
    public bool DpiMonitoring { get; set; } = true;
    public int DpiPollIntervalMs { get; set; } = 200;
    public bool AdaptiveDpi { get; set; } = true;
    public bool DpiOsdEnabled { get; set; } = true;
    public int DpiOsdDurationSeconds { get; set; } = 3;
    public bool LowBatteryOsdEnabled { get; set; } = true;
    public bool AllowHardwareWrites { get; set; } = true;
    public bool DpiStagesAuto { get; set; } = true;
    public int[] FallbackDpiStages { get; set; } = [400, 800, 1600, 3200, 6400];
    public bool DpiInTooltip { get; set; } = true;
}

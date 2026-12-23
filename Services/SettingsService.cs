using System.Text.Json;
using RazerMouseControl.Models;

namespace RazerMouseControl.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _settingsPath;

    public AppSettings Current { get; private set; } = new();

    public SettingsService()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "RazerMouseControl");
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null)
                {
                    Normalize(loaded);
                    Current = loaded;
                    return Current;
                }
            }
        }
        catch
        {
            // Fall back to safe defaults when settings file is unreadable.
        }

        Current = new AppSettings();
        Normalize(Current);
        return Current;
    }

    public void Save(AppSettings? updated = null)
    {
        if (updated != null)
            Current = updated;

        Normalize(Current);
        try
        {
            var json = JsonSerializer.Serialize(Current, JsonOptions);
            File.WriteAllText(_settingsPath, json);
        }
        catch
        {
            // Best-effort persistence.
        }
    }

    private static void Normalize(AppSettings s)
    {
        s.Language = string.IsNullOrWhiteSpace(s.Language) ? "auto" : s.Language.Trim();
        s.RefreshIntervalSeconds = Math.Clamp(s.RefreshIntervalSeconds, 15, 3600);
        s.ReconnectIntervalSeconds = Math.Clamp(s.ReconnectIntervalSeconds, 1, 30);
        s.LowBatteryThreshold = Math.Clamp(s.LowBatteryThreshold, 1, 100);
        s.DpiPollIntervalMs = Math.Clamp(s.DpiPollIntervalMs, 50, 5000);
        s.DpiOsdDurationSeconds = Math.Clamp(s.DpiOsdDurationSeconds, 1, 10);

        if (s.FallbackDpiStages == null || s.FallbackDpiStages.Length == 0)
        {
            s.FallbackDpiStages = [400, 800, 1600, 3200, 6400];
        }
        else
        {
            var clean = s.FallbackDpiStages
                .Where(v => v >= 100 && v <= 14000)
                .Distinct()
                .Take(5)
                .ToArray();
            s.FallbackDpiStages = clean.Length > 0 ? clean : [400, 800, 1600, 3200, 6400];
        }
    }
}

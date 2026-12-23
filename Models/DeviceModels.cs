namespace RazerMouseControl.Models;

public sealed record RazerDeviceProfile(
    ushort VendorId,
    ushort ProductId,
    string DisplayName,
    string ShortName,
    int MinDpi = 100,
    int MaxDpi = 14000,
    int[]? SupportedPollingRates = null,
    byte[]? ProbeTransactionIds = null)
{
    public string PathFragment => $"vid_{VendorId:x4}&pid_{ProductId:x4}";
    public int[] PollingRates => SupportedPollingRates ?? [125, 500, 1000];
    public byte[] TransactionIds => ProbeTransactionIds ?? [0x1F, 0x3F, 0xFF];
}

public static class KnownRazerDevices
{
    /// <summary>
    /// Extensible device registry. Add new VID/PID entries here to support additional Razer mice.
    /// </summary>
    public static readonly IReadOnlyList<RazerDeviceProfile> All =
    [
        new RazerDeviceProfile(
            VendorId: 0x1532,
            ProductId: 0x009C,
            DisplayName: "Razer DeathAdder V2 X HyperSpeed",
            ShortName: "DeathAdder V2 X",
            MinDpi: 100,
            MaxDpi: 14000,
            SupportedPollingRates: [125, 500, 1000],
            ProbeTransactionIds: [0x1F, 0x3F, 0xFF])
    ];

    public static RazerDeviceProfile? MatchPath(string? devicePath)
    {
        if (string.IsNullOrEmpty(devicePath))
            return null;

        var lowered = devicePath.ToLowerInvariant();
        foreach (var profile in All)
        {
            if (lowered.Contains(profile.PathFragment, StringComparison.Ordinal))
                return profile;
        }
        return null;
    }
}

public readonly record struct DpiResult(int X, int Y)
{
    public static readonly DpiResult Empty = new(-1, -1);

    public bool IsValid(int minDpi = 100, int maxDpi = 14000) =>
        X >= minDpi && X <= maxDpi && Y >= minDpi && Y <= maxDpi;

    public string Format() =>
        X > 0 && Y > 0
            ? (X == Y ? $"{X} DPI" : $"{X} × {Y} DPI")
            : "-- DPI";
}

public sealed record StageSnapshot(
    int[] Values,
    int ActiveIndex,
    bool IsHardware,
    byte FirstIndex,
    byte[][] RecordTails)
{
    public static readonly StageSnapshot Empty = new([], 0, false, 0, []);
}

public sealed record StageEditRequest(int[] Before, int[] After);

public enum HardwareWriteState
{
    Idle = 0,
    Pending = 1,
    Succeeded = 2,
    DpiNotConfirmed = 3,
    StageNotConfirmed = 4,
    PollRateNotConfirmed = 5
}

public sealed record MouseSnapshot(
    bool Connected,
    RazerDeviceProfile? Device,
    int Battery,
    bool BatteryVerifying,
    DpiResult Dpi,
    int PollingRateHz,
    StageSnapshot Stages,
    HardwareWriteState WriteState);

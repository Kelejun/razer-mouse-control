using RazerMouseControl.Models;

namespace RazerMouseControl.Services;

/// <summary>
/// Owns the single serialized background worker that talks to the mouse over HID.
/// Raises thread-safe snapshot updates and OSD notification events.
/// </summary>
public sealed class MouseMonitorService : IDisposable
{
    private readonly RazerHidService _hid = new();
    private readonly SettingsService _settings;
    private readonly AutoResetEvent _wake = new(false);
    private CancellationTokenSource? _cts;
    private Task? _worker;

    private int _requestedDpi;
    private int _requestedPollRate;
    private StageEditRequest? _requestedStageEdit;
    private int _refreshRequested = 1;
    private int _metadataRefreshRequested = 1;

    private MouseSnapshot _snapshot = new(false, null, -1, false, DpiResult.Empty, 0, StageSnapshot.Empty, HardwareWriteState.Idle);
    private readonly object _snapshotLock = new();

    public MouseSnapshot Snapshot
    {
        get { lock (_snapshotLock) return _snapshot; }
    }

    public event Action<MouseSnapshot>? SnapshotChanged;
    public event Action<DpiResult, MouseSnapshot>? DpiChanged;
    public event Action<int, MouseSnapshot>? LowBatteryWarning;

    public MouseMonitorService(SettingsService settings)
    {
        _settings = settings;
    }

    public void Start()
    {
        if (_worker != null)
            return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _worker = Task.Run(() => WorkerLoop(token), token);
    }

    public void RequestRefresh()
    {
        Interlocked.Exchange(ref _refreshRequested, 1);
        Interlocked.Exchange(ref _metadataRefreshRequested, 1);
        _wake.Set();
    }

    public void RequestDpiChange(int dpi)
    {
        if (!_settings.Current.AllowHardwareWrites)
            return;
        Interlocked.Exchange(ref _requestedDpi, dpi);
        _wake.Set();
    }

    public void RequestPollingRateChange(int hz)
    {
        if (!_settings.Current.AllowHardwareWrites)
            return;
        Interlocked.Exchange(ref _requestedPollRate, hz);
        _wake.Set();
    }

    public void RequestStageEdit(StageEditRequest edit)
    {
        if (!_settings.Current.AllowHardwareWrites)
            return;
        Interlocked.Exchange(ref _requestedStageEdit, edit);
        _wake.Set();
    }

    public void NotifySettingsChanged()
    {
        Interlocked.Exchange(ref _metadataRefreshRequested, 1);
        _wake.Set();
    }

    private void WorkerLoop(CancellationToken ct)
    {
        bool connected = false;
        int battery = -1;
        bool batteryVerifying = false;
        int lastValidBattery = -1;
        bool lowBatteryWarned = false;
        DpiResult dpi = DpiResult.Empty;
        DpiResult lastObservedDpi = DpiResult.Empty;
        int pollRate = 0;
        StageSnapshot stages = BuildFallbackStages();
        HardwareWriteState writeState = HardwareWriteState.Idle;

        DateTime nextBatteryPoll = DateTime.MinValue;
        DateTime nextDpiPoll = DateTime.MinValue;
        DateTime lastDpiChangeUtc = DateTime.UtcNow;

        while (!ct.IsCancellationRequested)
        {
            var cfg = _settings.Current;
            var now = DateTime.UtcNow;
            bool dirty = false;

            bool forceRefresh = Interlocked.Exchange(ref _refreshRequested, 0) == 1;
            bool forceMeta = Interlocked.Exchange(ref _metadataRefreshRequested, 0) == 1;
            if (forceRefresh)
            {
                writeState = HardwareWriteState.Idle;
                nextBatteryPoll = DateTime.MinValue;
                nextDpiPoll = DateTime.MinValue;
            }

            // 1. Handle serialized hardware write requests first.
            if (connected && cfg.AllowHardwareWrites)
            {
                int reqDpi = Interlocked.Exchange(ref _requestedDpi, 0);
                if (reqDpi > 0)
                {
                    writeState = HardwareWriteState.Pending;
                    Publish(connected, battery, batteryVerifying, dpi, pollRate, stages, writeState);
                    var actual = _hid.WriteAndVerifyDpi(reqDpi, ct, out bool verified);
                    var previousDpi = dpi;
                    if (actual.IsValid())
                    {
                        dpi = actual;
                        lastObservedDpi = actual;
                        lastDpiChangeUtc = DateTime.UtcNow;
                    }
                    writeState = verified ? HardwareWriteState.Idle : HardwareWriteState.DpiNotConfirmed;
                    if (actual.IsValid() && actual != previousDpi && cfg.DpiOsdEnabled)
                    {
                        var snap = Publish(connected, battery, batteryVerifying, dpi, pollRate, stages, writeState);
                        dirty = false;
                        DpiChanged?.Invoke(actual, snap);
                    }
                    else
                    {
                        dirty = true;
                    }
                }

                int reqPoll = Interlocked.Exchange(ref _requestedPollRate, 0);
                if (reqPoll > 0)
                {
                    writeState = HardwareWriteState.Pending;
                    Publish(connected, battery, batteryVerifying, dpi, pollRate, stages, writeState);
                    int actual = _hid.WriteAndVerifyPollingRate(reqPoll, ct, out bool verified);
                    if (actual > 0)
                        pollRate = actual;
                    writeState = verified ? HardwareWriteState.Idle : HardwareWriteState.PollRateNotConfirmed;
                    dirty = true;
                }

                var reqEdit = Interlocked.Exchange(ref _requestedStageEdit, null);
                if (reqEdit != null)
                {
                    writeState = HardwareWriteState.Pending;
                    Publish(connected, battery, batteryVerifying, dpi, pollRate, stages, writeState);
                    var actual = _hid.WriteStageTable(reqEdit, ct, out bool verified);
                    if (actual.IsHardware)
                        stages = actual;
                    writeState = verified ? HardwareWriteState.Idle : HardwareWriteState.StageNotConfirmed;
                    dirty = true;
                }
            }

            // 2. Battery & connection check.
            if (now >= nextBatteryPoll)
            {
                int read = _hid.ReadBattery(ct, out bool disconnectConfirmed);
                if (read >= 0)
                {
                    bool wasDisconnected = !connected;
                    connected = true;
                    batteryVerifying = false;
                    battery = read;
                    lastValidBattery = read;
                    dirty = true;
                    nextBatteryPoll = now.AddSeconds(cfg.RefreshIntervalSeconds);

                    if (wasDisconnected)
                    {
                        forceMeta = true;
                        lastObservedDpi = DpiResult.Empty;
                    }
                    else if (!forceMeta)
                    {
                        int rate = _hid.ReadPollingRate(ct);
                        if (rate > 0 && rate != pollRate)
                            pollRate = rate;
                    }

                    if (battery <= cfg.LowBatteryThreshold)
                    {
                        if (!lowBatteryWarned && cfg.LowBatteryOsdEnabled)
                        {
                            lowBatteryWarned = true;
                            var snap = Publish(connected, battery, batteryVerifying, dpi, pollRate, stages, writeState);
                            dirty = false;
                            LowBatteryWarning?.Invoke(battery, snap);
                        }
                    }
                    else if (battery >= cfg.LowBatteryThreshold + 5)
                    {
                        lowBatteryWarned = false;
                    }
                }
                else
                {
                    if (disconnectConfirmed || !connected)
                    {
                        if (connected) dirty = true;
                        connected = false;
                        batteryVerifying = false;
                        battery = -1;
                        dpi = DpiResult.Empty;
                        pollRate = 0;
                        lastObservedDpi = DpiResult.Empty;
                        nextBatteryPoll = now.AddSeconds(cfg.ReconnectIntervalSeconds);
                    }
                    else if (lastValidBattery >= 0)
                    {
                        batteryVerifying = true;
                        dirty = true;
                        nextBatteryPoll = now.AddSeconds(Math.Min(5, cfg.ReconnectIntervalSeconds));
                    }
                }
            }

            // 3. Stage table & polling rate metadata refresh (read-only).
            if (connected && forceMeta)
            {
                int rate = _hid.ReadPollingRate(ct);
                if (rate != pollRate)
                {
                    pollRate = rate;
                    dirty = true;
                }

                if (cfg.DpiStagesAuto)
                {
                    var hwStages = _hid.ReadStageTable(ct);
                    stages = hwStages.IsHardware ? hwStages : BuildFallbackStages();
                }
                else
                {
                    stages = BuildFallbackStages();
                }
                dirty = true;
            }

            // 4. DPI polling (adaptive interval).
            if (connected && cfg.DpiMonitoring && now >= nextDpiPoll)
            {
                var sample = _hid.ReadDpi(ct);
                if (sample.IsValid())
                {
                    bool changed = lastObservedDpi.IsValid() && sample != lastObservedDpi;
                    bool firstRead = dpi != sample;
                    dpi = sample;
                    lastObservedDpi = sample;
                    if (changed)
                    {
                        lastDpiChangeUtc = DateTime.UtcNow;
                        var snap = Publish(connected, battery, batteryVerifying, dpi, pollRate, stages, writeState);
                        dirty = false;
                        if (cfg.DpiOsdEnabled)
                            DpiChanged?.Invoke(sample, snap);
                    }
                    else if (firstRead)
                    {
                        dirty = true;
                    }
                }

                int interval = cfg.DpiPollIntervalMs;
                if (cfg.AdaptiveDpi && (DateTime.UtcNow - lastDpiChangeUtc).TotalSeconds >= 60)
                    interval = Math.Max(interval, 350);
                nextDpiPoll = DateTime.UtcNow.AddMilliseconds(interval);
            }

            if (dirty)
            {
                Publish(connected, battery, batteryVerifying, dpi, pollRate, stages, writeState);
            }

            // Compute shortest sleep duration.
            var waitUntil = nextBatteryPoll;
            if (connected && cfg.DpiMonitoring && nextDpiPoll < waitUntil)
                waitUntil = nextDpiPoll;
            var delayMs = (int)Math.Clamp((waitUntil - DateTime.UtcNow).TotalMilliseconds, 50, 2000);
            WaitHandle.WaitAny([_wake, ct.WaitHandle], delayMs);
        }

        _hid.Close();
    }

    private StageSnapshot BuildFallbackStages()
    {
        var values = _settings.Current.FallbackDpiStages ?? [400, 800, 1600, 3200, 6400];
        return new StageSnapshot(values, 0, false, 0, []);
    }

    private MouseSnapshot Publish(
        bool connected,
        int battery,
        bool batteryVerifying,
        DpiResult dpi,
        int pollRate,
        StageSnapshot stages,
        HardwareWriteState writeState)
    {
        var snap = new MouseSnapshot(
            connected,
            connected ? _hid.ActiveProfile : null,
            battery,
            batteryVerifying,
            dpi,
            pollRate,
            stages,
            writeState);

        lock (_snapshotLock)
            _snapshot = snap;

        SnapshotChanged?.Invoke(snap);
        return snap;
    }

    public void Dispose()
    {
        if (_cts != null)
        {
            _cts.Cancel();
            _wake.Set();
            try { _worker?.Wait(2000); } catch { }
            _cts.Dispose();
            _cts = null;
        }
        _worker = null;
        _wake.Dispose();
        _hid.Dispose();
    }
}

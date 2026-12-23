using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RazerMouseControl.Models;

namespace RazerMouseControl.Services;

/// <summary>
/// Direct Windows HID feature-report driver for supported Razer wireless mice.
/// Ported from the verified v0.9.7.2 protocol layer (OpenRazer-compatible).
/// All methods are designed to be called exclusively by the serialized worker thread.
/// </summary>
public sealed class RazerHidService : IDisposable
{
    private SafeFileHandle? _deviceHandle;
    private ushort _reportLength;
    private byte _batteryTransactionId = 0x1F;
    private byte _dpiTransactionId = 0x1F;
    private int _batteryFailures;
    private bool _loggedTransactionMismatch;

    public RazerDeviceProfile? ActiveProfile { get; private set; }
    public string? ActiveDevicePath { get; private set; }
    public bool IsOpen => _deviceHandle is { IsInvalid: false, IsClosed: false };

    private static byte CalculateCrc(byte[] report)
    {
        byte crc = 0;
        for (int i = 3; i <= 88; i++)
            crc ^= report[i];
        return crc;
    }

    private bool QueryReport(
        SafeFileHandle device,
        ushort reportLength,
        byte transactionId,
        byte commandClass,
        byte commandId,
        byte dataSize,
        out byte[] response,
        CancellationToken ct,
        int attempts = 4,
        int responseDelayMs = 80,
        byte[]? arguments = null)
    {
        response = [];
        if (device.IsInvalid || device.IsClosed ||
            reportLength < 91 || reportLength > 4096 ||
            dataSize > 80 || attempts <= 0 || ct.IsCancellationRequested)
            return false;

        var report = new byte[reportLength];
        report[0] = 0x00;
        report[1] = 0x00;
        report[2] = transactionId;
        report[6] = dataSize;
        report[7] = commandClass;
        report[8] = commandId;
        if (arguments != null)
        {
            var copyLen = Math.Min(arguments.Length, Math.Min((int)dataSize, 80));
            Array.Copy(arguments, 0, report, 9, copyLen);
        }

        report[89] = CalculateCrc(report);

        if (!HidNative.HidD_SetFeature(device, report, reportLength))
            return false;

        for (int attempt = 0; attempt < attempts; attempt++)
        {
            if (ct.WaitHandle.WaitOne(responseDelayMs))
                return false;

            Array.Clear(report, 0, reportLength);
            if (!HidNative.HidD_GetFeature(device, report, reportLength))
                continue;

            // Status 0x02 = successful response; enforce single-packet protocol-0.
            if (report[1] != 0x02)
                continue;
            if (report[0] != 0 || report[3] != 0 || report[4] != 0 || report[5] != 0 ||
                report[7] != commandClass || report[8] != commandId ||
                report[6] < dataSize || report[6] > 80)
                continue;
            if (report[89] != CalculateCrc(report))
                continue;

            if (report[2] != transactionId && !_loggedTransactionMismatch)
            {
                _loggedTransactionMismatch = true;
                System.Diagnostics.Debug.WriteLine(
                    $"HID transaction echo mismatch: requested={transactionId:X2} received={report[2]:X2}");
            }

            response = report;
            return true;
        }

        return false;
    }

    private int QueryBattery(SafeFileHandle device, ushort reportLength, byte transactionId, CancellationToken ct)
    {
        if (!QueryReport(device, reportLength, transactionId, 0x07, 0x80, 0x02, out var response, ct, 4, 80))
            return -1;
        return (response[10] * 100 + 127) / 255;
    }

    private DpiResult QueryDpi(SafeFileHandle device, ushort reportLength, byte transactionId, CancellationToken ct)
    {
        if (!QueryReport(device, reportLength, transactionId, 0x04, 0x85, 0x07, out var response, ct, 4, 20))
            return DpiResult.Empty;

        int x = (response[10] << 8) | response[11];
        int y = (response[12] << 8) | response[13];
        var result = new DpiResult(x, y);
        var min = ActiveProfile?.MinDpi ?? 100;
        var max = ActiveProfile?.MaxDpi ?? 14000;
        return result.IsValid(min, max) ? result : DpiResult.Empty;
    }

    private static SafeFileHandle OpenDevice(string path)
    {
        var handle = HidNative.CreateFile(
            path,
            HidNative.GENERIC_READ | HidNative.GENERIC_WRITE,
            HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
            IntPtr.Zero,
            HidNative.OPEN_EXISTING,
            0,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            handle.Dispose();
            handle = HidNative.CreateFile(
                path,
                0,
                HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
                IntPtr.Zero,
                HidNative.OPEN_EXISTING,
                0,
                IntPtr.Zero);
        }

        return handle;
    }

    public bool FindAndOpen(CancellationToken ct, out int initialBattery)
    {
        initialBattery = -1;
        Close();

        HidNative.HidD_GetHidGuid(out var hidGuid);
        var devices = HidNative.SetupDiGetClassDevs(
            ref hidGuid,
            null,
            IntPtr.Zero,
            HidNative.DIGCF_PRESENT | HidNative.DIGCF_DEVICEINTERFACE);

        if (devices == HidNative.InvalidHandleValue)
            return false;

        try
        {
            for (uint index = 0; ; index++)
            {
                if (ct.IsCancellationRequested)
                    break;

                var interfaceData = new HidNative.SP_DEVICE_INTERFACE_DATA
                {
                    cbSize = (uint)Marshal.SizeOf<HidNative.SP_DEVICE_INTERFACE_DATA>()
                };

                if (!HidNative.SetupDiEnumDeviceInterfaces(devices, IntPtr.Zero, ref hidGuid, index, ref interfaceData))
                    break;

                HidNative.SetupDiGetDeviceInterfaceDetail(devices, ref interfaceData, IntPtr.Zero, 0, out uint requiredSize, IntPtr.Zero);
                if (requiredSize == 0)
                    continue;

                IntPtr detailBuffer = Marshal.AllocHGlobal((int)requiredSize);
                try
                {
                    // cbSize is 8 on 64-bit Windows, 6 on 32-bit Windows (Unicode)
                    int cbSize = IntPtr.Size == 8 ? 8 : 6;
                    Marshal.WriteInt32(detailBuffer, cbSize);

                    if (!HidNative.SetupDiGetDeviceInterfaceDetail(devices, ref interfaceData, detailBuffer, requiredSize, out _, IntPtr.Zero))
                        continue;

                    string? path = Marshal.PtrToStringUni(detailBuffer + 4);
                    var profile = KnownRazerDevices.MatchPath(path);
                    if (profile == null || path == null)
                        continue;

                    var handle = OpenDevice(path);
                    if (handle.IsInvalid)
                    {
                        handle.Dispose();
                        continue;
                    }

                    bool keepHandle = false;
                    try
                    {
                        var attrs = new HidNative.HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HidNative.HIDD_ATTRIBUTES>() };
                        if (!HidNative.HidD_GetAttributes(handle, ref attrs) ||
                            attrs.VendorID != profile.VendorId ||
                            attrs.ProductID != profile.ProductId)
                            continue;

                        if (!HidNative.HidD_GetPreparsedData(handle, out var preparsed))
                            continue;

                        HidNative.HIDP_CAPS caps;
                        int capsStatus;
                        try
                        {
                            capsStatus = HidNative.HidP_GetCaps(preparsed, out caps);
                        }
                        finally
                        {
                            HidNative.HidD_FreePreparsedData(preparsed);
                        }

                        if (capsStatus != HidNative.HIDP_STATUS_SUCCESS || caps.FeatureReportByteLength < 91)
                            continue;

                        foreach (var txId in profile.TransactionIds)
                        {
                            var battery = QueryBattery(handle, caps.FeatureReportByteLength, txId, ct);
                            if (battery >= 0)
                            {
                                _deviceHandle = handle;
                                _reportLength = caps.FeatureReportByteLength;
                                _batteryTransactionId = txId;
                                _dpiTransactionId = txId;
                                _batteryFailures = 0;
                                ActiveProfile = profile;
                                ActiveDevicePath = path;
                                initialBattery = battery;
                                keepHandle = true;
                                return true;
                            }
                        }
                    }
                    finally
                    {
                        if (!keepHandle)
                            handle.Dispose();
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuffer);
                }
            }
        }
        finally
        {
            HidNative.SetupDiDestroyDeviceInfoList(devices);
        }

        return false;
    }

    public int ReadBattery(CancellationToken ct, out bool disconnectConfirmed)
    {
        disconnectConfirmed = false;
        if (_deviceHandle is { IsInvalid: false, IsClosed: false })
        {
            int battery = QueryBattery(_deviceHandle, _reportLength, _batteryTransactionId, ct);
            if (battery >= 0)
            {
                _batteryFailures = 0;
                return battery;
            }

            if (++_batteryFailures % 5 != 0)
                return -1;

            disconnectConfirmed = true;
            Close();
        }

        if (FindAndOpen(ct, out int initial))
            return initial;

        return -1;
    }

    public DpiResult ReadDpi(CancellationToken ct)
    {
        if (_deviceHandle is not { IsInvalid: false, IsClosed: false })
            return DpiResult.Empty;
        return QueryDpi(_deviceHandle, _reportLength, _dpiTransactionId, ct);
    }

    public StageSnapshot ReadStageTable(CancellationToken ct)
    {
        if (_deviceHandle is not { IsInvalid: false, IsClosed: false })
            return StageSnapshot.Empty;

        byte[] args = new byte[38];
        args[0] = 1;
        if (!QueryReport(_deviceHandle, _reportLength, 0x1F, 0x04, 0x86, 0x26, out var response, ct, 2, 30, args))
            return StageSnapshot.Empty;

        int count = response[11];
        int active = response[10];
        if (response[9] != 1 || count < 1 || count > 5 || active > count || response[6] < 3 + count * 7)
            return StageSnapshot.Empty;

        byte firstIndex = response[12];
        if (firstIndex != 0 && firstIndex != 1)
            return StageSnapshot.Empty;

        var min = ActiveProfile?.MinDpi ?? 100;
        var max = ActiveProfile?.MaxDpi ?? 14000;
        var values = new int[count];
        var tails = new byte[count][];
        var seen = new HashSet<int>();

        for (int i = 0; i < count; i++)
        {
            int offset = 12 + i * 7;
            int x = (response[offset + 1] << 8) | response[offset + 2];
            int y = (response[offset + 3] << 8) | response[offset + 4];
            if (response[offset] != firstIndex + i || x != y || x < min || x > max || !seen.Add(x))
                return StageSnapshot.Empty;

            values[i] = x;
            tails[i] = [response[offset + 5], response[offset + 6]];
        }

        return new StageSnapshot(values, active, true, firstIndex, tails);
    }

    public StageSnapshot WriteStageTable(StageEditRequest edit, CancellationToken ct, out bool verified)
    {
        verified = false;
        if (_deviceHandle is not { IsInvalid: false, IsClosed: false } ||
            edit.Before.Length == 0 || edit.Before.Length != edit.After.Length || edit.After.Length > 5)
            return StageSnapshot.Empty;

        var min = ActiveProfile?.MinDpi ?? 100;
        var max = ActiveProfile?.MaxDpi ?? 14000;
        var unique = new HashSet<int>();
        foreach (var dpi in edit.After)
        {
            if (dpi < min || dpi > max || !unique.Add(dpi))
                return StageSnapshot.Empty;
        }

        var before = ReadStageTable(ct);
        if (!before.IsHardware || !before.Values.SequenceEqual(edit.Before) || before.ActiveIndex < 1)
            return before;
        if (before.Values.SequenceEqual(edit.After))
        {
            verified = true;
            return before;
        }

        byte[] args = new byte[38];
        args[0] = 1;
        args[1] = (byte)before.ActiveIndex;
        args[2] = (byte)edit.After.Length;
        for (int i = 0; i < edit.After.Length; i++)
        {
            int dpi = edit.After[i];
            int offset = 3 + i * 7;
            args[offset] = (byte)(before.FirstIndex + i);
            args[offset + 1] = args[offset + 3] = (byte)(dpi >> 8);
            args[offset + 2] = args[offset + 4] = (byte)(dpi & 0xFF);
            args[offset + 5] = before.RecordTails[i][0];
            args[offset + 6] = before.RecordTails[i][1];
        }

        QueryReport(_deviceHandle, _reportLength, 0x1F, 0x04, 0x06, 0x26, out _, ct, 3, 50, args);
        if (ct.WaitHandle.WaitOne(80))
            return StageSnapshot.Empty;

        var actual = ReadStageTable(ct);
        verified = actual.IsHardware &&
                   actual.Values.SequenceEqual(edit.After) &&
                   actual.ActiveIndex == before.ActiveIndex;
        return actual;
    }

    private static byte EncodePollRate(int hz) => hz switch
    {
        125 => 8,
        500 => 2,
        1000 => 1,
        _ => 0
    };

    private static int DecodePollRate(byte code) => code switch
    {
        8 => 125,
        2 => 500,
        1 => 1000,
        _ => 0
    };

    public int ReadPollingRate(CancellationToken ct)
    {
        if (_deviceHandle is not { IsInvalid: false, IsClosed: false })
            return 0;
        if (!QueryReport(_deviceHandle, _reportLength, 0x1F, 0x00, 0x85, 0x01, out var response, ct, 2, 30) ||
            response[6] != 1)
            return 0;
        return DecodePollRate(response[9]);
    }

    public int WriteAndVerifyPollingRate(int hz, CancellationToken ct, out bool verified)
    {
        verified = false;
        byte arg = EncodePollRate(hz);
        if (arg == 0 || _deviceHandle is not { IsInvalid: false, IsClosed: false })
            return 0;

        int before = ReadPollingRate(ct);
        if (before == 0 || ct.IsCancellationRequested)
            return before;
        if (before == hz)
        {
            verified = true;
            return before;
        }

        QueryReport(_deviceHandle, _reportLength, 0x1F, 0x00, 0x05, 0x01, out _, ct, 3, 40, [arg]);
        int actual = 0;
        for (int i = 0; i < 3 && !ct.IsCancellationRequested; i++)
        {
            if (ct.WaitHandle.WaitOne(50))
                break;
            int sample = ReadPollingRate(ct);
            if (sample > 0)
                actual = sample;
            if (sample == hz)
            {
                verified = true;
                break;
            }
        }
        return actual;
    }

    public DpiResult WriteAndVerifyDpi(int dpi, CancellationToken ct, out bool verified)
    {
        verified = false;
        var min = ActiveProfile?.MinDpi ?? 100;
        var max = ActiveProfile?.MaxDpi ?? 14000;
        if (dpi < min || dpi > max || _deviceHandle is not { IsInvalid: false, IsClosed: false })
            return DpiResult.Empty;

        byte[] args =
        [
            0,
            (byte)(dpi >> 8), (byte)(dpi & 0xFF),
            (byte)(dpi >> 8), (byte)(dpi & 0xFF),
            0, 0
        ];

        // Single SET request, then independent verified readback.
        QueryReport(_deviceHandle, _reportLength, _dpiTransactionId, 0x04, 0x05, 0x07, out _, ct, 6, 60, args);
        DpiResult actual = DpiResult.Empty;
        DpiResult previous = DpiResult.Empty;
        for (int i = 0; i < 5 && !ct.IsCancellationRequested; i++)
        {
            if (ct.WaitHandle.WaitOne(60))
                break;
            var sample = QueryDpi(_deviceHandle, _reportLength, _dpiTransactionId, ct);
            if (!sample.IsValid(min, max))
            {
                previous = DpiResult.Empty;
                continue;
            }
            if (previous.IsValid(min, max) && previous == sample)
            {
                actual = sample;
                if (sample.X == dpi && sample.Y == dpi)
                {
                    verified = true;
                    break;
                }
            }
            else
            {
                actual = DpiResult.Empty;
            }
            previous = sample;
        }
        return actual;
    }

    public void Close()
    {
        _deviceHandle?.Dispose();
        _deviceHandle = null;
        _reportLength = 0;
        _batteryTransactionId = 0x1F;
        _dpiTransactionId = 0x1F;
        ActiveProfile = null;
        ActiveDevicePath = null;
    }

    public void Dispose() => Close();
}

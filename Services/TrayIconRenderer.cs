using System.Runtime.InteropServices;

namespace RazerMouseControl.Services;

/// <summary>
/// Generates lightweight 32x32 ARGB system tray icons using pure Win32 GDI32 (no System.Drawing dependency).
/// Renders a crisp battery-level bar with color coding, or a muted disconnected glyph.
/// </summary>
internal static class TrayIconRenderer
{
    private const int Size = 32;

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint cPlanes, uint cBitsPerPel, IntPtr lpvBits);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyIcon(IntPtr hIcon);

    public static IntPtr CreateBatteryIcon(bool connected, int batteryPercent, int lowThreshold = 15)
    {
        var pixels = new uint[Size * Size];

        // Choose accent fill color (ARGB)
        uint fillColor;
        if (!connected || batteryPercent < 0)
            fillColor = 0xFF888888; // Gray disconnected
        else if (batteryPercent <= lowThreshold)
            fillColor = 0xFFE84C3D; // Red low battery
        else if (batteryPercent <= 25)
            fillColor = 0xFFF39C12; // Orange warning
        else
            fillColor = 0xFF44D62C; // Razer green

        const uint borderColor = 0xFFF0F0F0;
        const uint bgColor = 0xCC1E1E1E;

        // Draw vertical battery body (x: 6..25, y: 5..29) + top cap (x: 11..20, y: 2..5)
        FillRect(pixels, 11, 2, 20, 4, borderColor);
        FillRect(pixels, 6, 5, 25, 29, borderColor);
        FillRect(pixels, 8, 7, 23, 27, bgColor);

        if (connected && batteryPercent >= 0)
        {
            int clamped = Math.Clamp(batteryPercent, 0, 100);
            int maxFillH = 19; // y: 8..26
            int fillH = Math.Max(clamped > 0 ? 2 : 0, (clamped * maxFillH + 50) / 100);
            if (fillH > 0)
            {
                FillRect(pixels, 9, 27 - fillH, 22, 26, fillColor);
            }
        }
        else
        {
            // Draw subtle diagonal slash for disconnected state.
            for (int i = 0; i < 16; i++)
            {
                SetPx(pixels, 9 + i, 25 - i, 0xFFE84C3D);
                SetPx(pixels, 9 + i, 24 - i, 0xFFE84C3D);
            }
        }

        // Convert top-down pixel array into HICON.
        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = Size,
                biHeight = -Size, // top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            }
        };

        IntPtr hColor = CreateDIBSection(IntPtr.Zero, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (hColor == IntPtr.Zero)
            return IntPtr.Zero;

        int[] raw = new int[pixels.Length];
        for (int i = 0; i < pixels.Length; i++)
            raw[i] = unchecked((int)pixels[i]);
        Marshal.Copy(raw, 0, bits, raw.Length);

        IntPtr hMask = CreateBitmap(Size, Size, 1, 1, IntPtr.Zero);
        var info = new ICONINFO
        {
            fIcon = true,
            hbmMask = hMask,
            hbmColor = hColor
        };

        IntPtr hIcon = CreateIconIndirect(ref info);
        DeleteObject(hColor);
        if (hMask != IntPtr.Zero)
            DeleteObject(hMask);

        return hIcon;
    }

    private static void FillRect(uint[] pixels, int x0, int y0, int x1, int y1, uint color)
    {
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                SetPx(pixels, x, y, color);
    }

    private static void SetPx(uint[] pixels, int x, int y, uint color)
    {
        if ((uint)x < Size && (uint)y < Size)
            pixels[y * Size + x] = color;
    }
}

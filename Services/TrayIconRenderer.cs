using System.Runtime.InteropServices;

namespace RazerMouseControl.Services;

/// <summary>
/// Generates lightweight 32x32 ARGB system tray icons using pure Win32 GDI32 (no System.Drawing dependency).
/// Renders a clean, minimalist anti-aliased horizontal battery glyph with color coding.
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

        bool hasLevel = connected && batteryPercent >= 0;
        uint fillColor;
        if (!hasLevel)
            fillColor = 0xFF8E8E93; // Muted gray disconnected
        else if (batteryPercent <= lowThreshold)
            fillColor = 0xFFEF4444; // Red low battery
        else if (batteryPercent <= 25)
            fillColor = 0xFFF59E0B; // Amber warning
        else
            fillColor = 0xFF44D62C; // Razer green

        uint borderColor = hasLevel ? 0xFFE4E4E7 : 0xFF9CA3AF;
        const uint bgColor = 0xCC18181B;

        // Clean horizontal battery geometry (centered on 32x32 canvas, crisp at 16x16).
        const float bodyCx = 14.5f, bodyCy = 16f, bodyHw = 12f, bodyHh = 8f, bodyR = 3.5f;
        const float stroke = 1.8f;

        // Terminal nub on the right side.
        const float nubCx = 28.4f, nubCy = 16f, nubHw = 1.4f, nubHh = 3.4f, nubR = 1.2f;

        // Inner fill bar bounds.
        float innerLeft = bodyCx - bodyHw + 3.4f;
        float innerRightMax = bodyCx + bodyHw - 3.4f;
        float innerHalfH = bodyHh - 3.4f;
        float fillFrac = hasLevel ? Math.Clamp(batteryPercent, 0, 100) / 100f : 0f;
        float fillW = hasLevel && batteryPercent > 0
            ? MathF.Max(2.2f, (innerRightMax - innerLeft) * fillFrac)
            : 0f;
        float fillHw = fillW * 0.5f;
        float fillCx = innerLeft + fillHw;

        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                float px = x + 0.5f;
                float py = y + 0.5f;

                uint dst = 0;

                // Battery body (dark translucent fill + crisp light border)
                float dBody = SdRoundedBox(px - bodyCx, py - bodyCy, bodyHw, bodyHh, bodyR);
                float covBody = Math.Clamp(0.5f - dBody, 0f, 1f);
                if (covBody > 0f)
                {
                    float covInner = Math.Clamp(0.5f - (dBody + stroke), 0f, 1f);
                    dst = AlphaOver(dst, borderColor, covBody);
                    if (covInner > 0f)
                        dst = AlphaOver(dst, bgColor, covInner);
                }

                // Terminal nub
                float dNub = SdRoundedBox(px - nubCx, py - nubCy, nubHw, nubHh, nubR);
                float covNub = Math.Clamp(0.5f - dNub, 0f, 1f);
                if (covNub > 0f)
                    dst = AlphaOver(dst, borderColor, covNub);

                // Solid level fill bar
                if (fillW > 0f)
                {
                    float dFill = SdRoundedBox(px - fillCx, py - bodyCy, fillHw, innerHalfH, MathF.Min(1.6f, fillHw));
                    float covFill = Math.Clamp(0.5f - dFill, 0f, 1f);
                    if (covFill > 0f)
                        dst = AlphaOver(dst, fillColor, covFill);
                }

                // Clean anti-aliased diagonal slash when disconnected
                if (!hasLevel)
                {
                    float dSlash = SdSegment(px, py, 6.5f, 25.5f, 22.5f, 6.5f) - 1.1f;
                    float covSlash = Math.Clamp(0.5f - dSlash, 0f, 1f);
                    if (covSlash > 0f)
                        dst = AlphaOver(dst, 0xFFEF4444, covSlash);
                }

                pixels[y * Size + x] = dst;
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

    private static float SdRoundedBox(float px, float py, float hw, float hh, float r)
    {
        float qx = MathF.Abs(px) - hw + r;
        float qy = MathF.Abs(py) - hh + r;
        float ox = MathF.Max(qx, 0f);
        float oy = MathF.Max(qy, 0f);
        return MathF.Sqrt(ox * ox + oy * oy) + MathF.Min(MathF.Max(qx, qy), 0f) - r;
    }

    private static float SdSegment(float px, float py, float ax, float ay, float bx, float by)
    {
        float pax = px - ax, pay = py - ay;
        float bax = bx - ax, bay = by - ay;
        float h = Math.Clamp((pax * bax + pay * bay) / (bax * bax + bay * bay), 0f, 1f);
        float dx = pax - bax * h, dy = pay - bay * h;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private static uint AlphaOver(uint dst, uint src, float coverage)
    {
        float sa = ((src >> 24) & 0xFF) / 255f * coverage;
        float da = ((dst >> 24) & 0xFF) / 255f;
        float outA = sa + da * (1f - sa);
        if (outA <= 0.001f) return 0;

        float Ch(uint c, int shift) => ((c >> shift) & 0xFF) / 255f;
        uint Mix(int shift) => (uint)Math.Clamp(
            MathF.Round(((Ch(src, shift) * sa + Ch(dst, shift) * da * (1f - sa)) / outA) * 255f),
            0f, 255f);

        return ((uint)Math.Clamp(MathF.Round(outA * 255f), 0f, 255f) << 24)
               | (Mix(16) << 16) | (Mix(8) << 8) | Mix(0);
    }
}

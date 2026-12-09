using System;
using System.Runtime.InteropServices;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Native;

internal static class Win32Interop
{
    public const uint WDA_NONE = 0x00000000;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    public const int SRCCOPY = 0x00CC0020;
    public const int CAPTUREBLT = 0x40000000;

    public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    public const int DWMSBT_NONE = 1;
    public const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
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
    public struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    internal static extern IntPtr GetThreadDpiAwarenessContext();

    [DllImport("combase.dll")]
    internal static extern int RoInitialize(uint initType);

    [DllImport("combase.dll")]
    internal static extern void RoUninitialize();

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    internal const int DWMWA_CLOAK = 13;
    internal const int DWMWA_CLOAKED = 14;

    internal static bool IsWindowCaptureHidden(IntPtr hwnd) => hwnd != IntPtr.Zero && IsWindow(hwnd) &&
        (!IsWindowVisible(hwnd) || (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int flags, sizeof(int)) == 0 && flags != 0));

    internal static int SetWindowCloaked(IntPtr hwnd, bool cloaked)
    {
        int value = cloaked ? 1 : 0;
        return DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, ref value, sizeof(int));
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetClientRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);

    [DllImport("user32.dll")]
    internal static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    internal static extern int DwmGetWindowBounds(IntPtr hwnd, int attr, out RECT rect, int size);

    [StructLayout(LayoutKind.Sequential)]
    internal struct WINDOWPOS
    {
        public IntPtr Hwnd, InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    [DllImport("dwmapi.dll")]
    internal static extern int DwmFlush();

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GdiFlush();

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromPoint(POINT point, uint flags);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int index);

    public static IntPtr MonitorAt(int x, int y) =>
        MonitorFromPoint(new POINT { X = x, Y = y }, 2);

    // The destination is pre-cleared by the caller. Only copy the intersection with
    // the virtual desktop, which can include negative origins.
    public static bool CopyDesktopRegion(IntPtr destination, IntPtr screenDc, int x, int y, int width, int height)
    {
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77);
        int right = left + GetSystemMetrics(78), bottom = top + GetSystemMetrics(79);
        int sx = Math.Max(left, x), sy = Math.Max(top, y);
        int ex = Math.Min(right, x + width), ey = Math.Min(bottom, y + height);
        if (ex <= sx || ey <= sy) return false;
        return BitBlt(destination, sx - x, sy - y, ex - sx, ey - sy, screenDc, sx, sy, SRCCOPY);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct MONITORINFOEX
    {
        public int Size;
        public RECT Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Device;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);

    // DEVMODEW is a fixed-size 220-byte Windows SDK structure; only the
    // display fields needed for reporting are exposed here.
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DisplayMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(172)] public uint Width;
        [FieldOffset(176)] public uint Height;
        [FieldOffset(184)] public uint Frequency;
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string device, int mode, ref DisplayMode data);

    // DWM_TIMING_INFO is packed to one byte (292 bytes in the Windows SDK).
    // Only the documented rate and cumulative counters are read.
    [StructLayout(LayoutKind.Explicit, Size = 292)]
    internal struct DwmTimingSample
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public uint RefreshNumerator;
        [FieldOffset(8)] public uint RefreshDenominator;
        [FieldOffset(20)] public uint ComposeNumerator;
        [FieldOffset(24)] public uint ComposeDenominator;
        [FieldOffset(36)] public ulong Refresh;
        [FieldOffset(56)] public ulong Frame;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, ref DwmTimingSample timing);

    internal static bool TryGetDwmTiming(out DwmTimingSample timing)
    {
        timing = new DwmTimingSample { Size = (uint)Marshal.SizeOf<DwmTimingSample>() };
        return DwmGetCompositionTimingInfo(IntPtr.Zero, ref timing) >= 0;
    }

    internal static string DescribeDisplayModes()
    {
        var modes = new List<string>();
        bool ok = EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
            (IntPtr monitor, IntPtr dc, ref RECT rect, IntPtr data) =>
            {
                if (TryGetMonitorInfo(monitor, out var info))
                {
                    var mode = new DisplayMode { Size = (ushort)Marshal.SizeOf<DisplayMode>() };
                    bool read = EnumDisplaySettings(info.Device, -1, ref mode);
                    var rate = read && mode.Frequency > 1 ? $"{mode.Frequency}Hz" : "unknown/default Hz";
                    modes.Add($"{info.Device}: {info.Monitor.Right - info.Monitor.Left}x{info.Monitor.Bottom - info.Monitor.Top} @ {rate}");
                }
                return true;
            }, IntPtr.Zero);
        return ok && modes.Count > 0 ? string.Join("; ", modes) : "Display modes unavailable";
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, ref RECT rect, IntPtr data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    internal static Flow.Launcher.Plugin.LiquidGlassPro.Core.PixelRegion[] GetDisplayRegions()
    {
        var regions = new List<Flow.Launcher.Plugin.LiquidGlassPro.Core.PixelRegion>();
        bool ok = EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
            (IntPtr monitor, IntPtr dc, ref RECT rect, IntPtr data) =>
            {
                if (TryGetMonitorInfo(monitor, out var info))
                {
                    var r = info.Monitor;
                    regions.Add(new(r.Left, r.Top, r.Right, r.Bottom));
                }
                else return false;
                return true;
            }, IntPtr.Zero);
        return ok ? regions.Distinct().ToArray() : Array.Empty<Flow.Launcher.Plugin.LiquidGlassPro.Core.PixelRegion>();
    }

    internal static bool TryGetMonitorInfo(IntPtr monitor, out MONITORINFOEX info)
    {
        info = new MONITORINFOEX { Size = Marshal.SizeOf<MONITORINFOEX>(), Device = string.Empty };
        return monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    internal static bool IsLayered(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && (GetWindowLong(hwnd, -20) & 0x00080000) != 0;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hdc, int x, int y);

    internal static bool TryReadDesktopPixel(int x, int y, bool includeLayered, out uint color)
    {
        color = uint.MaxValue;
        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return false;
        IntPtr dc = IntPtr.Zero, bitmap = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            dc = CreateCompatibleDC(screen);
            if (dc == IntPtr.Zero) return false;
            bitmap = CreateCompatibleBitmap(screen, 1, 1);
            if (bitmap == IntPtr.Zero) return false;
            previous = SelectObject(dc, bitmap);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1)) return false;
            if (!BitBlt(dc, 0, 0, 1, 1, screen, x, y, SRCCOPY | (includeLayered ? CAPTUREBLT : 0))) return false;
            color = GetPixel(dc, 0, 0);
            return color != uint.MaxValue;
        }
        finally
        {
            if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(dc, previous);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (dc != IntPtr.Zero) DeleteDC(dc);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint dwAffinity);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BitBlt(
        IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight,
        IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateDIBSection(
        IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy { public int State, Flags; public uint GradientColor; public int AnimationId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionAttributeData { public int Attribute; public IntPtr Data; public nuint Size; }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool SetCompositionAttribute(IntPtr hwnd, ref CompositionAttributeData data);

    // WCA_EXCLUDED_FROM_DDA is documented for Windows 10 1709 and later.
    // The setter itself is a compatibility API; only the real pixel probe
    // determines whether this HWND and output support the requested behavior.
    internal static unsafe bool TrySetDdaExclusion(IntPtr hwnd, bool enabled)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || !NativeLibrary.TryLoad("user32.dll", out var library)) return false;
        try
        {
            if (!NativeLibrary.TryGetExport(library, "SetWindowCompositionAttribute", out var address)) return false;
            var call = Marshal.GetDelegateForFunctionPointer<SetCompositionAttribute>(address);
            int value = enabled ? 1 : 0;
            var data = new CompositionAttributeData { Attribute = 24, Data = (IntPtr)(&value), Size = (nuint)sizeof(int) };
            return call(hwnd, ref data);
        }
        finally { NativeLibrary.Free(library); }
    }

    // The exported function is documented, but WCA_ACCENT_POLICY and its accent
    // values are not a supported public contract. Resolve dynamically and fail closed.
    internal static unsafe bool TrySetAccent(IntPtr hwnd, int state, uint abgr)
    {
        if (hwnd == IntPtr.Zero || !NativeLibrary.TryLoad("user32.dll", out var library)) return false;
        try
        {
            if (!NativeLibrary.TryGetExport(library, "SetWindowCompositionAttribute", out var address)) return false;
            var call = Marshal.GetDelegateForFunctionPointer<SetCompositionAttribute>(address);
            var policy = new AccentPolicy { State = state, Flags = state == 4 ? 2 : 0, GradientColor = abgr };
            var data = new CompositionAttributeData { Attribute = 19, Data = (IntPtr)(&policy), Size = (nuint)sizeof(AccentPolicy) };
            return call(hwnd, ref data);
        }
        finally { NativeLibrary.Free(library); }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    internal static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}

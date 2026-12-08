using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Flow.Launcher.Plugin.LiquidGlassPro.Native;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// A one-time capture of a single monitor, only while the launcher HWND is
// genuinely hidden. Pixels stay in memory and are never logged or saved.
internal sealed class DesktopSnapshot
{
    internal PixelRegion Bounds { get; }
    internal byte[] Pixels { get; }
    internal int Stride => (Bounds.Right - Bounds.Left) * 4;
    internal long CapturedAt { get; } = Stopwatch.GetTimestamp();
    internal double AgeSeconds => Stopwatch.GetElapsedTime(CapturedAt).TotalSeconds;
    internal string Trigger { get; }

    private DesktopSnapshot(PixelRegion bounds, byte[] pixels, string trigger)
    {
        Bounds = bounds; Pixels = pixels; Trigger = trigger;
    }

    internal static DesktopSnapshot? TryCapture(IntPtr hwnd, IntPtr monitor, string trigger, out string detail)
    {
        detail = "Snapshot unavailable: HWND is visible or display is unknown.";
        if (hwnd == IntPtr.Zero || Win32Interop.IsWindowVisible(hwnd) ||
            !Win32Interop.TryGetMonitorInfo(monitor, out var info)) return null;
        var bounds = new PixelRegion(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        // Bound memory use, including unusual virtual-monitor resolutions.
        if (width <= 0 || height <= 0 || (long)width * height > 34_000_000)
        {
            detail = "Snapshot display size exceeds the supported memory budget.";
            return null;
        }

        // Wait for composition to finish hiding the launcher. Never toggle its
        // visibility or steal focus to obtain a capture.
        if (Win32Interop.DwmFlush() < 0) { detail = "DWM composition sync failed."; return null; }
        if (Win32Interop.IsWindowVisible(hwnd)) return null;

        IntPtr screen = Win32Interop.GetDC(IntPtr.Zero), dc = IntPtr.Zero;
        IntPtr bitmap = IntPtr.Zero, old = IntPtr.Zero;
        if (screen == IntPtr.Zero) { detail = "GetDC failed."; return null; }
        try
        {
            dc = Win32Interop.CreateCompatibleDC(screen);
            if (dc == IntPtr.Zero) { detail = "CreateCompatibleDC failed."; return null; }
            var bmi = new Win32Interop.BITMAPINFO();
            bmi.bmiHeader.biSize = (uint)Marshal.SizeOf<Win32Interop.BITMAPINFOHEADER>();
            bmi.bmiHeader.biWidth = width; bmi.bmiHeader.biHeight = -height;
            bmi.bmiHeader.biPlanes = 1; bmi.bmiHeader.biBitCount = 32;
            bitmap = Win32Interop.CreateDIBSection(dc, ref bmi, 0, out var bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) { detail = "CreateDIBSection failed."; return null; }
            old = Win32Interop.SelectObject(dc, bitmap);
            if (old == IntPtr.Zero || old == new IntPtr(-1)) { detail = "SelectObject failed."; return null; }
            if (Win32Interop.IsWindowVisible(hwnd)) return null;
            bool ok = Win32Interop.BitBlt(dc, 0, 0, width, height, screen, bounds.Left, bounds.Top,
                Win32Interop.SRCCOPY | Win32Interop.CAPTUREBLT);
            if (!ok) ok = Win32Interop.BitBlt(dc, 0, 0, width, height, screen, bounds.Left, bounds.Top, Win32Interop.SRCCOPY);
            if (!ok || Win32Interop.IsWindowVisible(hwnd)) { detail = "Desktop snapshot BitBlt failed or launcher became visible."; return null; }

            Win32Interop.GdiFlush();
            var pixels = new byte[checked(width * height * 4)];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            detail = $"Captured {info.Device} ({width}x{height}) while hidden; trigger: {trigger}.";
            return new DesktopSnapshot(bounds, pixels, trigger);
        }
        finally
        {
            if (old != IntPtr.Zero && old != new IntPtr(-1)) Win32Interop.SelectObject(dc, old);
            if (bitmap != IntPtr.Zero) Win32Interop.DeleteObject(bitmap);
            if (dc != IntPtr.Zero) Win32Interop.DeleteDC(dc);
            Win32Interop.ReleaseDC(IntPtr.Zero, screen);
        }
    }
}

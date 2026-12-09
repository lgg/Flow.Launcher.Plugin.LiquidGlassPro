using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Flow.Launcher.Plugin.LiquidGlassPro.Native;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// An immutable pixel region from a hidden desktop or composed window capture.
// Pixel buffers stay in memory; the visible launcher is never sampled.
internal sealed class DesktopSnapshot
{
    private static long _nextFrameId;
    internal long FrameId { get; } = System.Threading.Interlocked.Increment(ref _nextFrameId);
    internal PixelRegion Bounds { get; }
    internal byte[] Pixels { get; }
    private readonly RetainedResource<ID3D11Texture2D>? _gpu;
    internal ID3D11Texture2D? GpuTexture => _gpu?.OwnerValue;
    internal RetainedResource<ID3D11Texture2D>.Lease? AcquireGpuLease() => _gpu?.Acquire();
    internal IntPtr GpuDevice { get; }
    internal long GpuRevision { get; }
    internal bool IsGpu => GpuDevice != IntPtr.Zero;
    internal void ReleaseGpu() => _gpu?.ReleaseOwner();
    internal int Stride => (Bounds.Right - Bounds.Left) * 4;
    internal long CapturedAt { get; } = Stopwatch.GetTimestamp();
    internal long SourcePresentAt { get; }
    internal double AgeSeconds => Stopwatch.GetElapsedTime(CapturedAt).TotalSeconds;
    internal string Trigger { get; }
    internal IntPtr SourceWindow { get; }
    internal int SourceCount { get; }
    internal bool IsPartial { get; }
    internal bool IsDda { get; }
    internal bool IsDirectRoi { get; }
    internal bool IsDdaModern { get; }
    internal bool IsMonitorWgc { get; }
    internal bool WgcEvents { get; }
    internal bool WgcModern { get; }
    internal bool IsLive => IsDda || IsMonitorWgc || SourceWindow != IntPtr.Zero;
    internal string Backend => IsDda ? (IsDdaModern ? "DuplicateOutput1 / " : "DuplicateOutput / ") + (IsDirectRoi ? "DXGI Desktop Duplication (experimental WCA; direct ROI)" : "DXGI Desktop Duplication (experimental WCA; GPU-direct)") : IsMonitorWgc ? $"Windows Graphics Capture (monitor; GPU-direct; {(WgcEvents ? "events" : "poll")}; {(WgcModern ? "26100 options" : "legacy options")})" : SourceWindow == IntPtr.Zero ? "Pre-show desktop snapshot" :
        $"Windows Graphics Capture ({SourceCount} background window{(SourceCount == 1 ? "" : "s")}{(IsPartial ? "; partial" : "")}; {(IsGpu ? "GPU-direct" : "CPU transfer")}; {(WgcEvents ? "events" : "poll")}; {(WgcModern ? "26100 options" : "legacy options")})";

    internal DesktopSnapshot(PixelRegion bounds, byte[] pixels, string trigger, IntPtr sourceWindow = default, int sourceCount = 1, bool isPartial = false, ID3D11Texture2D? gpuTexture = null, IntPtr gpuDevice = default, long gpuRevision = 0, Action<ID3D11Texture2D>? recycle = null, bool isDda = false, long sourcePresentAt = 0, bool isMonitorWgc = false, bool isDirectRoi = false, bool isDdaModern = false, bool wgcEvents = false, bool wgcModern = false)
    {
        Bounds = bounds; Pixels = pixels; Trigger = trigger; SourcePresentAt = sourcePresentAt; SourceWindow = sourceWindow;
        WgcEvents = wgcEvents; WgcModern = wgcModern; IsDda = isDda; IsDdaModern = isDda && isDdaModern; IsDirectRoi = isDda && isDirectRoi; IsMonitorWgc = isMonitorWgc; SourceCount = isMonitorWgc ? 1 : sourceWindow == IntPtr.Zero ? 0 : sourceCount; IsPartial = isPartial;
        if (gpuTexture != null) _gpu = new(gpuTexture, recycle ?? (texture => texture.Dispose()));
        GpuDevice = gpuDevice; GpuRevision = gpuRevision;
    }

    internal static DesktopSnapshot? TryCapture(IntPtr hwnd, IntPtr monitor, string trigger, out string detail, PixelRegion? requested = null)
    {
        detail = "Snapshot unavailable: HWND is neither hidden nor DWM-cloaked, or display is unknown.";
        if (hwnd == IntPtr.Zero || !Win32Interop.TryGetMonitorInfo(monitor, out var info)) return null;
        var display = new PixelRegion(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
        var bounds = requested.HasValue ? RenderingPolicy.Intersect(display, requested.Value) : display;
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        // Bound memory use, including unusual virtual-monitor resolutions.
        if (width <= 0 || height <= 0 || (long)width * height > 34_000_000)
        {
            detail = "Snapshot display size exceeds the supported memory budget.";
            return null;
        }

        // Wait for DWM to finish hiding/cloaking the launcher before reading pixels.
        if (Win32Interop.DwmFlush() < 0) { detail = "DWM composition sync failed."; return null; }
        if (!Win32Interop.IsWindowCaptureHidden(hwnd)) return null;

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
            if (!Win32Interop.IsWindowCaptureHidden(hwnd)) return null;
            bool ok = Win32Interop.BitBlt(dc, 0, 0, width, height, screen, bounds.Left, bounds.Top,
                Win32Interop.SRCCOPY | Win32Interop.CAPTUREBLT);
            if (!ok) ok = Win32Interop.BitBlt(dc, 0, 0, width, height, screen, bounds.Left, bounds.Top, Win32Interop.SRCCOPY);
            if (!ok || !Win32Interop.IsWindowCaptureHidden(hwnd)) { detail = "Desktop snapshot BitBlt failed or launcher became visible."; return null; }

            if (!Win32Interop.GdiFlush() || !Win32Interop.IsWindowCaptureHidden(hwnd))
            { detail = "GDI sync failed or launcher became visible."; return null; }
            var pixels = new byte[checked(width * height * 4)];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            // BitBlt does not define the alpha bytes of a 32-bit desktop DIB.
            // Normalize them so identical RGB captures compare identically.
            var words = MemoryMarshal.Cast<byte, uint>(pixels.AsSpan());
            for (int i = 0; i < words.Length; i++) words[i] |= 0xFF000000u;
            detail = $"Captured {info.Device} ({width}x{height}) while hidden/cloaked; trigger: {trigger}.";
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

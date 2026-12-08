using System;
using System.Threading;
using System.Threading.Tasks;
using Flow.Launcher.Plugin.LiquidGlassPro.Native;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal sealed record BackgroundCaptureResult(DesktopSnapshot? Snapshot, bool Unchanged, string Detail);

// Single-flight desktop capture. The dispatcher owns the HWND and cloak lease;
// the worker only reads pixels. A result is published by the dispatcher after
// validating the current visibility, monitor, and request generation.
internal sealed class BackgroundCaptureService
{
    private int _busy;
    internal bool IsBusy => Volatile.Read(ref _busy) != 0;

    internal Task<BackgroundCaptureResult>? TryCaptureAsync(IntPtr hwnd, IntPtr monitor,
        PixelRegion region, string reason, DesktopSnapshot? previous)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return null;
        IntPtr dpiContext = Win32Interop.GetThreadDpiAwarenessContext();
        return Task.Run(() =>
        {
            IntPtr oldContext = IntPtr.Zero;
            try
            {
                if (dpiContext != IntPtr.Zero) oldContext = Win32Interop.SetThreadDpiAwarenessContext(dpiContext);
                var snapshot = DesktopSnapshot.TryCapture(hwnd, monitor, reason, out string detail, region);
                if (snapshot != null && previous != null && snapshot.Bounds == previous.Bounds &&
                    snapshot.Pixels.AsSpan().SequenceEqual(previous.Pixels))
                    return new BackgroundCaptureResult(snapshot, true, detail + " Pixels unchanged.");
                return new BackgroundCaptureResult(snapshot, false, detail);
            }
            catch (Exception ex) { return new BackgroundCaptureResult(null, false, $"Capture worker failed: {ex.Message}"); }
            finally
            {
                if (oldContext != IntPtr.Zero) Win32Interop.SetThreadDpiAwarenessContext(oldContext);
                Volatile.Write(ref _busy, 0);
            }
        });
    }
}

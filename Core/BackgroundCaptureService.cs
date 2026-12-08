using System;
using System.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Vortice.Direct3D11;
using Flow.Launcher.Plugin.LiquidGlassPro.Native;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal sealed record BackgroundCaptureResult(DesktopSnapshot? Snapshot, bool Unchanged, string Detail, double ElapsedMs = 0);

internal sealed class BackgroundCaptureService
{
    private readonly object _gate = new();
    private readonly WindowGraphicsCapture _capture = new();
    private int _busy, _stopRequested = 1;
    private long _epoch;
    internal bool IsBusy => Volatile.Read(ref _busy) != 0;

    internal Task<BackgroundCaptureResult>? TryCaptureAsync(IntPtr hwnd, PixelRegion required,
        PixelRegion region, string reason, DesktopSnapshot? previous, DesktopSnapshot? opening, bool keepSession, ID3D11Device? renderDevice)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) { renderDevice?.Dispose(); return null; }
        Volatile.Write(ref _stopRequested, 0);
        long epoch = Volatile.Read(ref _epoch);
        IntPtr dpiContext = Win32Interop.GetThreadDpiAwarenessContext();
        return Task.Run(() =>
        {
            lock (_gate)
            {
                IntPtr oldContext = IntPtr.Zero;
                bool initialized = false;
                var clock = Stopwatch.StartNew();
                try
                {
                    if (epoch != Volatile.Read(ref _epoch))
                        return new BackgroundCaptureResult(null, false, "Capture canceled.");
                    int hr = Win32Interop.RoInitialize(1); // RO_INIT_MULTITHREADED
                    Marshal.ThrowExceptionForHR(hr);
                    initialized = true;
                    if (dpiContext != IntPtr.Zero) oldContext = Win32Interop.SetThreadDpiAwarenessContext(dpiContext);
                    var snapshot = _capture.TryCapture(hwnd, required, region, reason, opening, previous, renderDevice, out string detail);
                    if (ReferenceEquals(snapshot, previous) && snapshot != null)
                        return new BackgroundCaptureResult(snapshot, true, detail, clock.Elapsed.TotalMilliseconds);
                    if (snapshot != null && previous != null && !snapshot.IsGpu && !previous.IsGpu && snapshot.SourceWindow == previous.SourceWindow &&
                        snapshot.Bounds == previous.Bounds && snapshot.SourceCount == previous.SourceCount && snapshot.IsPartial == previous.IsPartial &&
                        snapshot.Pixels.AsSpan().SequenceEqual(previous.Pixels))
                        return new BackgroundCaptureResult(snapshot, true, detail + " Pixels unchanged.", clock.Elapsed.TotalMilliseconds);
                    return new BackgroundCaptureResult(snapshot, false, detail, clock.Elapsed.TotalMilliseconds);
                }
                catch (Exception ex)
                {
                    _capture.Close();
                    return new BackgroundCaptureResult(null, false, $"Capture worker failed: {ex.Message} (0x{ex.HResult:X8}).");
                }
                finally
                {
                    renderDevice?.Dispose();
                    if (!keepSession || epoch != Volatile.Read(ref _epoch)) _capture.Close();
                    if (oldContext != IntPtr.Zero) Win32Interop.SetThreadDpiAwarenessContext(oldContext);
                    if (initialized) Win32Interop.RoUninitialize();
                    Volatile.Write(ref _busy, 0);
                }
            }
        });
    }

    internal void Stop()
    {
        if (Interlocked.Exchange(ref _stopRequested, 1) != 0) return;
        long epoch = Interlocked.Increment(ref _epoch);
        _ = Task.Run(() =>
        {
            lock (_gate)
            {
                if (epoch != Volatile.Read(ref _epoch) || Volatile.Read(ref _stopRequested) == 0) return;
                int hr = Win32Interop.RoInitialize(1);
                try { _capture.Close(); }
                finally { if (hr >= 0) Win32Interop.RoUninitialize(); }
            }
        });
    }
}

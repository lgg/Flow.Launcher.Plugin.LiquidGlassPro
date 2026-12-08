using System;
using System.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Vortice.Direct3D11;
using Flow.Launcher.Plugin.LiquidGlassPro.Native;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal sealed record BackgroundCaptureResult(DesktopSnapshot? Snapshot, bool Unchanged, string Detail, double ElapsedMs = 0, bool DdaFailed = false);

internal sealed class BackgroundCaptureService : IDisposable
{
    private readonly CaptureWorker _worker = new();
    private readonly object _gate = new();
    private readonly WindowGraphicsCapture _capture;
    private readonly DdaDesktopCapture _dda;
    private readonly DiagnosticJournal _journal;
    private bool? _lastMode;
    internal BackgroundCaptureService(DiagnosticJournal journal)
    {
        _journal = journal; _capture = new WindowGraphicsCapture(journal); _dda = new DdaDesktopCapture(journal);
    }
    private int _busy, _stopRequested = 1, _disposed;
    private long _epoch;
    internal bool IsBusy => Volatile.Read(ref _busy) != 0;

    internal Task<BackgroundCaptureResult>? TryCaptureAsync(IntPtr hwnd, PixelRegion required,
        PixelRegion region, string reason, DesktopSnapshot? previous, DesktopSnapshot? opening, bool keepSession, ID3D11Device? renderDevice, bool useDda = false, PixelRegion[]? verifiedOutputs = null, PixelRegion[]? physicalOutputs = null)
    {
        if (Volatile.Read(ref _disposed) != 0 || Interlocked.CompareExchange(ref _busy, 1, 0) != 0) { renderDevice?.Dispose(); return null; }
        Volatile.Write(ref _stopRequested, 0);
        long epoch = Volatile.Read(ref _epoch);
        IntPtr dpiContext = Win32Interop.GetThreadDpiAwarenessContext();
        long queued = Stopwatch.GetTimestamp();
        return _worker.Submit(() =>
        {
            lock (_gate)
            {
                IntPtr oldContext = IntPtr.Zero;
                bool initialized = false;
                var clock = Stopwatch.StartNew();
                double queueMs = Stopwatch.GetElapsedTime(queued).TotalMilliseconds;
                if (queueMs > 50) _journal.Write("WORKER", $"Capture scheduling delay {queueMs:F1}ms; epoch={epoch}");
                try
                {
                    if (epoch != Volatile.Read(ref _epoch))
                        return new BackgroundCaptureResult(null, false, "Capture canceled.");
                    int hr = Win32Interop.RoInitialize(1); // RO_INIT_MULTITHREADED
                    Marshal.ThrowExceptionForHR(hr);
                    initialized = true;
                    if (dpiContext != IntPtr.Zero) oldContext = Win32Interop.SetThreadDpiAwarenessContext(dpiContext);
                    DesktopSnapshot? snapshot;
                    string detail;
                    if (_lastMode != useDda)
                    {
                        _journal.Write("WORKER", $"Capture mode {(_lastMode == null ? "none" : _lastMode.Value ? "DXGI" : "WGC")} -> {(useDda ? "DXGI" : "WGC")}; epoch={epoch}; reason={reason}; region={region}");
                        _lastMode = useDda;
                    }
                    if (useDda)
                    {
                        _capture.Close();
                        if (renderDevice == null) return new BackgroundCaptureResult(null, false, "DXGI renderer device unavailable.", clock.Elapsed.TotalMilliseconds, true);
                        snapshot = _dda.TryCapture(renderDevice, required, region, verifiedOutputs ?? Array.Empty<PixelRegion>(), physicalOutputs ?? Array.Empty<PixelRegion>(), previous, out detail, out bool failed);
                        if (failed) return new BackgroundCaptureResult(null, false, detail, clock.Elapsed.TotalMilliseconds, true);
                    }
                    else
                    {
                        _dda.Close();
                        snapshot = _capture.TryCapture(hwnd, required, region, reason, opening, previous, renderDevice,
                            () => epoch != Volatile.Read(ref _epoch), out detail);
                    }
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
                    _journal.Write("WORKER", $"Capture exception: {ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}");
                    _capture.Close(); _dda.Close();
                    return new BackgroundCaptureResult(null, false, $"Capture worker failed: {ex.Message} (0x{ex.HResult:X8}).", clock.Elapsed.TotalMilliseconds, useDda);
                }
                finally
                {
                    try
                    {
                        renderDevice?.Dispose();
                        if (!keepSession || epoch != Volatile.Read(ref _epoch)) { _capture.Close(); _dda.Close(); }
                    }
                    catch (Exception ex) { _journal.Write("WORKER", $"Capture cleanup failed: {ex.Message} (0x{ex.HResult:X8})."); }
                    finally
                    {
                        if (oldContext != IntPtr.Zero) Win32Interop.SetThreadDpiAwarenessContext(oldContext);
                        if (initialized) Win32Interop.RoUninitialize();
                        Volatile.Write(ref _busy, 0);
                    }
                }
            }
        });
    }

    internal void Stop()
    {
        if (Interlocked.Exchange(ref _stopRequested, 1) != 0) return;
        long epoch = Interlocked.Increment(ref _epoch);
        _journal.Write("WORKER", $"Stop requested; epoch={epoch}; busy={IsBusy}");
        _ = _worker.Submit(() =>
        {
            lock (_gate)
            {
                if (epoch != Volatile.Read(ref _epoch) || Volatile.Read(ref _stopRequested) == 0) return false;
                int hr = Win32Interop.RoInitialize(1);
                try { _capture.Close(); _dda.Close(); _lastMode = null; _journal.Write("WORKER", $"Capture sessions stopped; epoch={epoch}"); }
                finally { if (hr >= 0) Win32Interop.RoUninitialize(); }
                return true;
            }
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Stop();
        _worker.Dispose();
    }
}

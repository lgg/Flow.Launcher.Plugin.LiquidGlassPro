using System;
using System.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Vortice.Direct3D11;
using Flow.Launcher.Plugin.LiquidGlassPro.Native;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal sealed record BackgroundCaptureResult(DesktopSnapshot? Snapshot, bool Unchanged, string Detail, double ElapsedMs = 0, bool DdaFailed = false);

internal sealed record DdaStreamRequest(long Generation, PixelRegion Required, PixelRegion Region,
    PixelRegion[] Verified, PixelRegion[] Physical, int Fps, long RefreshRevision = 0);
internal sealed record DdaStreamPacket(long Generation, BackgroundCaptureResult Result);

internal sealed class BackgroundCaptureService : IDisposable
{
    private readonly CaptureWorker _worker = new();
    private readonly object _gate = new();
    private readonly WindowGraphicsCapture _capture;
    private readonly DdaDesktopCapture _dda;
    private readonly DiagnosticJournal _journal;
    private bool? _lastMode;
    private readonly object _streamGate = new();
    private DdaStreamRequest? _streamRequest;
    private readonly LatestFrameMailbox<DdaStreamPacket> _streamMailbox = new();
    private static void ReleasePacket(DdaStreamPacket packet) => packet.Result.Snapshot?.ReleaseGpu();
    private long _streamSamples, _streamProduced, _streamDropped;
    internal long DdaDesktopFrames => _dda.DesktopFrames;
    internal long DdaAccumulatedFrames => _dda.AccumulatedFrames;
    internal long DdaTimeouts => _dda.Timeouts;
    internal long DdaPointerOnly => _dda.PointerOnly;
    internal long DdaRelevantFrames => _dda.RelevantFrames;
    internal long StreamSamples => Interlocked.Read(ref _streamSamples);
    internal long StreamProduced => Interlocked.Read(ref _streamProduced);
    internal long StreamDropped => Interlocked.Read(ref _streamDropped);
    internal bool DdaStreamActive { get { lock (_streamGate) return _streamRequest != null; } }

    internal bool UpdateDdaStream(DdaStreamRequest request)
    {
        lock (_streamGate)
        {
            if (_streamRequest == null) return false;
            _streamRequest = request;
            return true;
        }
    }

    internal DdaStreamPacket? TakeDdaPacket()
    {
        lock (_streamGate)
        {
            return _streamMailbox.Take();
        }
    }

    private void PublishDdaPacket(long epoch, DdaStreamPacket packet)
    {
        lock (_streamGate)
        {
            if (epoch != Volatile.Read(ref _epoch) || _streamRequest is not { } latest || latest.Generation != packet.Generation ||
                (packet.Result.Snapshot is { } snapshot && !snapshot.Bounds.Contains(latest.Required)))
            { packet.Result.Snapshot?.ReleaseGpu(); return; }
            if (_streamMailbox.Publish(packet, ReleasePacket))
                Interlocked.Increment(ref _streamDropped);
        }
    }

    private bool TryPublishDdaFailure(long epoch, DdaStreamRequest request, BackgroundCaptureResult failure)
    {
        lock (_streamGate)
        {
            if (epoch != Volatile.Read(ref _epoch) || _streamRequest == null) return true;
            if (_streamRequest.Generation != request.Generation || _streamRequest.Required != request.Required ||
                _streamRequest.Region != request.Region || _streamRequest.RefreshRevision != request.RefreshRevision)
                return false;
            if (_streamMailbox.Publish(new(request.Generation, failure), ReleasePacket))
                Interlocked.Increment(ref _streamDropped);
            _streamRequest = null;
            return true;
        }
    }

    // One long-lived job owns the duplication sessions. The UI only updates
    // geometry/settings and consumes the latest completed immutable texture.
    internal bool StartDdaStream(DdaStreamRequest request, ID3D11Device device)
    {
        if (Volatile.Read(ref _disposed) != 0 || Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        { device.Dispose(); return false; }
        Volatile.Write(ref _stopRequested, 0);
        long epoch = Volatile.Read(ref _epoch);
        lock (_streamGate) _streamRequest = request;
        long queued = Stopwatch.GetTimestamp();
        _ = _worker.Submit(() =>
        {
            long generation = request.Generation;
            bool initialized = false;
            try
            {
                if (epoch != Volatile.Read(ref _epoch)) return false;
                Marshal.ThrowExceptionForHR(Win32Interop.RoInitialize(1));
                initialized = true;
                using var waiter = new CaptureDeadlineWaiter();
                _capture.Close();
                _lastMode = true;
                _dda.InvalidateComposition();
                _journal.Write("DDA-STREAM", $"Started epoch={epoch}; scheduling={Stopwatch.GetElapsedTime(queued).TotalMilliseconds:F1}ms; high-resolution timer={waiter.HighResolution}");
                long pendingSince = Environment.TickCount64;
                long lastRefreshRevision = request.RefreshRevision;
                PixelRegion lastRequired = request.Required, lastRegion = request.Region;
                double next = 0, lastProducedMs = double.NegativeInfinity;
                var clock = Stopwatch.StartNew();
                while (epoch == Volatile.Read(ref _epoch))
                {
                    DdaStreamRequest? current;
                    lock (_streamGate) current = _streamRequest;
                    if (current == null) break;
                    if (current.Generation != generation)
                    {
                        generation = current.Generation;
                        _dda.InvalidateComposition();
                        pendingSince = Environment.TickCount64;
                    }
                    if (current.RefreshRevision != lastRefreshRevision)
                    {
                        lastRefreshRevision = current.RefreshRevision;
                        _dda.InvalidateComposition();
                        pendingSince = Environment.TickCount64;
                    }
                    if (current.Required != lastRequired || current.Region != lastRegion)
                    {
                        lastRequired = current.Required; lastRegion = current.Region;
                        pendingSince = Environment.TickCount64;
                    }
                    double now = clock.Elapsed.TotalMilliseconds;
                    if (now < next)
                    {
                        waiter.Wait(next - now);
                        continue;
                    }
                    double interval = RenderingPolicy.BackgroundCaptureInterval(current.Fps, 0);
                    next = RenderingPolicy.NextCaptureDeadline(next, now, interval);
                    var started = Stopwatch.GetTimestamp();
                    var snapshot = _dda.TryCapture(device, current.Required, current.Region, current.Verified,
                        current.Physical, null, out string detail, out bool failed, skipUnchanged: true);
                    double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    Interlocked.Increment(ref _streamSamples);
                    if (snapshot != null)
                    {
                        pendingSince = Environment.TickCount64;
                        lastProducedMs = clock.Elapsed.TotalMilliseconds;
                        Interlocked.Increment(ref _streamProduced);
                        PublishDdaPacket(epoch, new(current.Generation, new(snapshot, false, detail, elapsed)));
                    }
                    else if (_dda.LastCaptureUnchanged)
                    {
                        pendingSince = Environment.TickCount64;
                        double after = clock.Elapsed.TotalMilliseconds;
                        next = RenderingPolicy.NextEmptyDdaPoll(next, after, interval, after - lastProducedMs);
                    }
                    else if (failed || Environment.TickCount64 - pendingSince >= 750)
                    {
                        if (TryPublishDdaFailure(epoch, current, new(null, false, detail, elapsed, true))) break;
                        _dda.InvalidateComposition();
                        pendingSince = Environment.TickCount64;
                    }
                    else if (elapsed > 50)
                        _journal.Write("DDA-STREAM", $"Slow capture {elapsed:F1}ms; {detail}");
                    // Absolute deadlines avoid accumulating timer rounding drift.
                }
                return true;
            }
            catch (Exception ex)
            {
                PublishDdaPacket(epoch, new(generation, new(null, false, $"DXGI stream failed: {ex.Message} (0x{ex.HResult:X8}).", 0, true)));
                return false;
            }
            finally
            {
                try { _dda.Close(); }
                catch (Exception ex) { _journal.Write("DDA-STREAM", $"Cleanup failed: {ex.Message}"); }
                finally
                {
                    device.Dispose();
                    if (initialized) Win32Interop.RoUninitialize();
                    lock (_streamGate)
                    {
                        if (epoch == Volatile.Read(ref _epoch)) _streamRequest = null;
                    }
                    _journal.Write("DDA-STREAM", $"Stopped epoch={epoch}");
                    Volatile.Write(ref _busy, 0);
                }
            }
        });
        return true;
    }
    internal BackgroundCaptureService(DiagnosticJournal journal)
    {
        _journal = journal; _capture = new WindowGraphicsCapture(journal); _dda = new DdaDesktopCapture(journal);
    }
    private int _busy, _stopRequested = 1, _disposed;
    private long _epoch;
    internal bool IsBusy => Volatile.Read(ref _busy) != 0;

    internal Task<BackgroundCaptureResult>? TryCaptureAsync(IntPtr hwnd, PixelRegion required,
        PixelRegion region, string reason, DesktopSnapshot? previous, DesktopSnapshot? opening, bool keepSession, ID3D11Device? renderDevice)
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
                    if (_lastMode != false)
                    {
                        _journal.Write("WORKER", $"Capture mode {(_lastMode == null ? "none" : "DXGI")} -> WGC; epoch={epoch}; reason={reason}; region={region}");
                        _lastMode = false;
                    }
                    _dda.Close();
                    snapshot = _capture.TryCapture(hwnd, required, region, reason, opening, previous, renderDevice,
                        () => epoch != Volatile.Read(ref _epoch), out detail);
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
                    return new BackgroundCaptureResult(null, false, $"Capture worker failed: {ex.Message} (0x{ex.HResult:X8}).", clock.Elapsed.TotalMilliseconds);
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
        lock (_streamGate)
        {
            _streamRequest = null;
            _streamMailbox.Clear(ReleasePacket);
        }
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

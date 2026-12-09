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
    PixelRegion[] Verified, PixelRegion[] Physical, int Fps, long RefreshRevision = 0, bool FrameWait = false, bool Compact = true, bool SinglePoll = false, bool PresentationAligned = false, bool DirectRoi = false, bool ModernRequired = false);
internal sealed record DdaStreamPacket(long Generation, BackgroundCaptureResult Result, DdaStreamRequest? Request = null);

internal sealed class BackgroundCaptureService : IDisposable
{
    private readonly CaptureWorker _worker = new();
    private readonly object _gate = new();
    private readonly WindowGraphicsCapture _capture;
    private readonly DdaDesktopCapture _dda;
    private readonly DiagnosticJournal _journal;
    private readonly GpuAccessGate _gpuAccess;
    private bool? _lastMode;
    private readonly object _streamGate = new();
    private DdaStreamRequest? _streamRequest;
    private readonly LatestFrameMailbox<DdaStreamPacket> _streamMailbox = new();
    private static void ReleasePacket(DdaStreamPacket packet) => packet.Result.Snapshot?.ReleaseGpu();
    private long _lastPresentationPulseQpc;
    private bool PendingPacket { get { lock (_streamGate) return _streamMailbox.HasItem; } }
    internal void NotePresentationPulse(long timestamp) => Interlocked.Exchange(ref _lastPresentationPulseQpc, timestamp);
    private long _streamSamples, _streamProduced, _streamDropped, _streamRejected, _recomposeRevision, _ddaCallStarted, _ddaRecoveries;
    internal long StreamRejected => Interlocked.Read(ref _streamRejected);
    internal long DdaRecoveries => Interlocked.Read(ref _ddaRecoveries);
    internal long DdaWarmAllocations => _dda.WarmAllocations;
    internal long DdaWarmHits => _dda.WarmHits;
    internal long DdaWarmFrames => _dda.WarmFrames;
    internal long DdaRetainedAllocations => _dda.RetainedAllocations;
    internal long DdaCompositionCacheHits => _dda.CompositionCacheHits;
    internal string DdaStage => _dda.Stage;
    internal double DdaCallAgeMs { get { long started = Interlocked.Read(ref _ddaCallStarted); return started == 0 ? 0 : Math.Max(0, Environment.TickCount64 - started); } }
    private void BeginDdaCall() => Interlocked.Exchange(ref _ddaCallStarted, Math.Max(1, Environment.TickCount64));
    private void EndDdaCall() => Interlocked.Exchange(ref _ddaCallStarted, 0);
    internal string DdaInputSample => _dda.InputSample;
    internal long DdaDesktopFrames => _dda.DesktopFrames;
    internal (long Copies, long Bytes) DdaCaptureWork => _dda.CaptureWork;
    internal long DirectRoiFrames => _dda.DirectRoiFrames;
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

    private static bool SameCapturePolicy(DdaStreamRequest a, DdaStreamRequest b) =>
        a.RefreshRevision == b.RefreshRevision && a.FrameWait == b.FrameWait && a.Compact == b.Compact &&
        a.SinglePoll == b.SinglePoll && a.PresentationAligned == b.PresentationAligned && a.DirectRoi == b.DirectRoi && a.ModernRequired == b.ModernRequired && a.Fps == b.Fps &&
        a.Verified.AsSpan().SequenceEqual(b.Verified) && a.Physical.AsSpan().SequenceEqual(b.Physical);

    internal DdaStreamPacket? TakeDdaPacket()
    {
        DdaStreamPacket? packet;
        lock (_streamGate)
        {
            packet = _streamMailbox.Take();
            if (!(packet?.Result.Snapshot is { } snapshot && _streamRequest is { } latest &&
                (!RenderingPolicy.CanAcceptDdaPacket(packet.Generation, latest.Generation, snapshot.Bounds, latest.Required) ||
                 (packet.Request is { } origin && !SameCapturePolicy(origin, latest)))))
                return packet;
            Interlocked.Increment(ref _streamRejected); Interlocked.Increment(ref _recomposeRevision);
        }
        // Texture recycling can dispose native resources. Never do so under the stream state lock.
        ReleasePacket(packet!);
        return null;
    }

    private bool PublishDdaPacket(long epoch, DdaStreamPacket packet)
    {
        DdaStreamPacket? replaced;
        bool accepted;
        lock (_streamGate)
        {
            accepted = epoch == Volatile.Read(ref _epoch) && _streamRequest is { } latest && latest.Generation == packet.Generation &&
                (packet.Request is not { } origin || SameCapturePolicy(origin, latest)) &&
                (packet.Result.Snapshot is not { } snapshot || RenderingPolicy.CanAcceptDdaPacket(packet.Generation, latest.Generation, snapshot.Bounds, latest.Required));
            if (accepted)
            {
                replaced = _streamMailbox.Exchange(packet);
                if (replaced != null) Interlocked.Increment(ref _streamDropped);
            }
            else
            {
                replaced = packet; Interlocked.Increment(ref _streamRejected);
            }
        }
        if (replaced != null) ReleasePacket(replaced);
        return accepted;
    }

    private bool TryPublishDdaFailure(long epoch, DdaStreamRequest request, BackgroundCaptureResult failure)
    {
        DdaStreamPacket? replaced;
        lock (_streamGate)
        {
            if (epoch != Volatile.Read(ref _epoch) || _streamRequest == null) return true;
            if (_streamRequest.Generation != request.Generation || _streamRequest.Required != request.Required ||
                _streamRequest.Region != request.Region || !SameCapturePolicy(_streamRequest, request))
                return false;
            replaced = _streamMailbox.Exchange(new(request.Generation, failure));
            if (replaced != null) Interlocked.Increment(ref _streamDropped);
            _streamRequest = null;
        }
        if (replaced != null) ReleasePacket(replaced);
        return true;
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
                using (var access = _gpuAccess.EnterWorker()) _capture.Close();
                _lastMode = true;
                _dda.InvalidateComposition();
                _journal.Write("DDA-STREAM", $"Started epoch={epoch}; scheduling={Stopwatch.GetElapsedTime(queued).TotalMilliseconds:F1}ms; high-resolution timer={waiter.HighResolution}");
                long pendingSince = Environment.TickCount64;
                long lastRefreshRevision = request.RefreshRevision;
                PixelRegion lastRequired = request.Required, lastRegion = request.Region;
                double next = 0, retryAt = double.PositiveInfinity, lastProducedMs = double.NegativeInfinity;
                long nextPublication = 0;
                long lastRecompose = Interlocked.Read(ref _recomposeRevision);
                long stableSince = Environment.TickCount64, lastWarmup = stableSince - 75;
                bool idlePolling = false;
                bool lastFrameWait = request.FrameWait, lastCompact = request.Compact, lastSinglePoll = request.SinglePoll, lastAligned = request.PresentationAligned, lastRoi = request.DirectRoi;
                double captureLead = 2;
                int lastFps = request.Fps;
                int recoveries = 0; bool hadFrame = false, warmupAllowed = true;
                var clock = Stopwatch.StartNew();
                while (epoch == Volatile.Read(ref _epoch))
                {
                    DdaStreamRequest? current;
                    lock (_streamGate) current = _streamRequest;
                    if (current == null) break;
                    if (current.Generation != generation)
                    {
                        generation = current.Generation;
                        nextPublication = 0;
                        _dda.InvalidateComposition();
                        pendingSince = stableSince = Environment.TickCount64;
                        if (idlePolling) { next = clock.Elapsed.TotalMilliseconds; idlePolling = false; }
                        retryAt = double.PositiveInfinity;
                    }
                    if (current.RefreshRevision != lastRefreshRevision)
                    {
                        lastRefreshRevision = current.RefreshRevision;
                        nextPublication = 0;
                        _dda.InvalidateComposition();
                        pendingSince = stableSince = Environment.TickCount64;
                        if (idlePolling) { next = clock.Elapsed.TotalMilliseconds; idlePolling = false; }
                        retryAt = double.PositiveInfinity;
                    }
                    if (current.Required != lastRequired || current.Region != lastRegion)
                    {
                        lastRequired = current.Required; lastRegion = current.Region;
                        nextPublication = 0;
                        pendingSince = stableSince = Environment.TickCount64;
                        if (idlePolling) { next = clock.Elapsed.TotalMilliseconds; idlePolling = false; }
                        retryAt = double.PositiveInfinity;
                    }
                    if (current.FrameWait != lastFrameWait || current.Compact != lastCompact || current.SinglePoll != lastSinglePoll || current.PresentationAligned != lastAligned || current.DirectRoi != lastRoi || current.Fps != lastFps)
                    {
                        lastFrameWait = current.FrameWait; lastCompact = current.Compact; lastSinglePoll = current.SinglePoll; lastAligned = current.PresentationAligned; lastRoi = current.DirectRoi; lastFps = current.Fps;
                        nextPublication = 0; next = clock.Elapsed.TotalMilliseconds;
                        retryAt = double.PositiveInfinity; idlePolling = false;
                        stableSince = pendingSince = Environment.TickCount64;
                    }
                    long recompose = Interlocked.Read(ref _recomposeRevision);
                    if (recompose != lastRecompose)
                    {
                        lastRecompose = recompose; _dda.InvalidateComposition();
                        if (idlePolling) { next = clock.Elapsed.TotalMilliseconds; idlePolling = false; }
                    }
                    double now = clock.Elapsed.TotalMilliseconds;
                    double due = Math.Min(next, retryAt);
                    if (now < due) { waiter.Wait(due - now); continue; }
                    double interval = RenderingPolicy.AdaptiveDdaInterval(current.Fps, now - lastProducedMs,
                        Environment.TickCount64 - stableSince, !hadFrame || !_dda.LastCaptureUnchanged);
                    idlePolling = interval > RenderingPolicy.BackgroundCaptureInterval(current.Fps, 0);
                    int frameWait = RenderingPolicy.DdaFrameWaitMs(current.FrameWait, current.Fps, Environment.TickCount64 - stableSince, idlePolling);
                    long uiPulse = Interlocked.Read(ref _lastPresentationPulseQpc);
                    if (hadFrame && uiPulse > 0 && RenderingPolicy.DeferSupersededCapture(PendingPacket,
                        Stopwatch.GetElapsedTime(uiPulse).TotalMilliseconds, interval))
                    {
                        next = now + interval; retryAt = double.PositiveInfinity;
                        waiter.Wait(interval);
                        continue;
                    }
                    bool regularPoll = now >= next;
                    if (regularPoll) next = RenderingPolicy.NextCaptureDeadline(next, now, interval);
                    retryAt = double.PositiveInfinity;
                    long started;
                    DesktopSnapshot? snapshot; string detail; bool failed;
                    {
                        if (epoch != Volatile.Read(ref _epoch)) break;
                        started = Stopwatch.GetTimestamp();
                        BeginDdaCall();
                        try { snapshot = _dda.TryCapture(device, current.Required, current.Region, current.Verified,
                            current.Physical, null, out detail, out failed, skipUnchanged: true, primaryWaitMs: frameWait,
                            publishNotBefore: frameWait == 0 ? 0 : nextPublication - Stopwatch.Frequency / 1000,
                            targetFps: current.Fps, adaptive: current.Compact, directRoi: current.DirectRoi, modernRequired: current.ModernRequired); }
                        finally { EndDdaCall(); }
                    }
                    double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    if (frameWait > 0) next = RenderingPolicy.NextFrameDrivenDeadline(now, clock.Elapsed.TotalMilliseconds, current.Fps);
                    if (current.PresentationAligned && regularPoll && !idlePolling)
                    {
                        captureLead = Math.Clamp(.85*captureLead + .15*(elapsed + .5), .5, 4);
                        long pulse = Interlocked.Read(ref _lastPresentationPulseQpc);
                        if (pulse > 0) next = RenderingPolicy.AlignCaptureDeadline(next, clock.Elapsed.TotalMilliseconds,
                            Stopwatch.GetElapsedTime(pulse).TotalMilliseconds, interval, captureLead);
                    }
                    Interlocked.Increment(ref _streamSamples);
                    if (epoch != Volatile.Read(ref _epoch)) { snapshot?.ReleaseGpu(); break; }
                    bool timedOut = ! _dda.LastCaptureUnchanged && snapshot == null && Environment.TickCount64 - pendingSince >= 750;
                    if (elapsed >= RenderingPolicy.DdaStallWarningMs)
                        _journal.Write("DDA-STALL", $"Native capture returned after {elapsed:F1}ms; epoch={epoch}; {detail}");
                    if (RenderingPolicy.ShouldRecoverDda(hadFrame, failed || timedOut, elapsed, recoveries))
                    {
                        snapshot?.ReleaseGpu(); recoveries++; Interlocked.Increment(ref _ddaRecoveries);
                        _journal.Write("DDA-RECOVERY", $"Reopening duplication on capture worker; elapsed={elapsed:F1}ms; failed={failed}; timeout={timedOut}");
                        using var access = _gpuAccess.EnterWorker();
                        BeginDdaCall();
                        try { _dda.Close(preservePrepared: true); }
                        finally { EndDdaCall(); }
                        pendingSince = Environment.TickCount64; next = clock.Elapsed.TotalMilliseconds; retryAt = double.PositiveInfinity; nextPublication = 0;
                        continue;
                    }
                    if (elapsed >= RenderingPolicy.DdaRecoveryMs && recoveries > 0)
                    {
                        snapshot?.ReleaseGpu();
                        if (TryPublishDdaFailure(epoch, current, new(null, false, $"Repeated DXGI stall: {elapsed:F1}ms; {detail}", elapsed, true))) break;
                        _dda.InvalidateComposition(); pendingSince = Environment.TickCount64; continue;
                    }
                    if (snapshot != null)
                    {
                        pendingSince = Environment.TickCount64;
                        lastProducedMs = clock.Elapsed.TotalMilliseconds;
                        if (frameWait > 0) nextPublication = RenderingPolicy.NextDdaPublication(nextPublication, Stopwatch.GetTimestamp(), Stopwatch.Frequency, current.Fps);
                        else nextPublication = 0;
                        if (idlePolling) { next = Math.Min(next, lastProducedMs + RenderingPolicy.BackgroundCaptureInterval(current.Fps, 0)); idlePolling = false; }
                        Interlocked.Increment(ref _streamProduced);
                        hadFrame = true;
                        if (!PublishDdaPacket(epoch, new(current.Generation, new(snapshot, false, detail, elapsed), current)))
                            _dda.InvalidateComposition();
                    }
                    else if (_dda.LastCaptureUnchanged)
                    {
                        pendingSince = Environment.TickCount64;
                        double after = clock.Elapsed.TotalMilliseconds;
                        retryAt = RenderingPolicy.DdaRetryDeadline(next, after, interval, after - lastProducedMs,
                            frameWait == 0 && regularPoll && Environment.TickCount64 - stableSince >= 100, current.SinglePoll);
                    }
                    else if (failed || Environment.TickCount64 - pendingSince >= 750)
                    {
                        if (TryPublishDdaFailure(epoch, current, new(null, false, detail, elapsed, true))) break;
                        _dda.InvalidateComposition();
                        pendingSince = Environment.TickCount64;
                    }
                    else if (elapsed > 50)
                        _journal.Write("DDA-STREAM", $"Slow capture {elapsed:F1}ms; {detail}");
                    // Warm one eligible inactive output per pass, without
                    // publishing its pixels or blocking on a frame timeout.
                    long wall = Environment.TickCount64;
                    if (warmupAllowed && hadFrame && wall - stableSince >= 50 && wall - lastWarmup >= 75 && epoch == Volatile.Read(ref _epoch))
                    {
                        lastWarmup = wall;
                        BeginDdaCall();
                        long warmStart = Stopwatch.GetTimestamp();
                        try { _dda.PrepareNextOutput(device, current.Physical, current.Verified, current.Required); }
                        finally { EndDdaCall(); }
                        double warmElapsed = Stopwatch.GetElapsedTime(warmStart).TotalMilliseconds;
                        if (warmElapsed >= RenderingPolicy.DdaStallWarningMs)
                        {
                            warmupAllowed = false;
                            _journal.Write("DDA-WARMUP", $"Further optional warmup disabled for this stream after {warmElapsed:F1}ms");
                        }
                    }
                    // Absolute nominal deadlines remain independent of retries.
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
                try { using var access = _gpuAccess.EnterWorker(); BeginDdaCall(); _dda.Close(preservePrepared: Volatile.Read(ref _disposed) == 0); }
                catch (Exception ex) { _journal.Write("DDA-STREAM", $"Cleanup failed: {ex.Message}"); }

                finally
                {
                    EndDdaCall();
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
    internal BackgroundCaptureService(DiagnosticJournal journal, GpuAccessGate? gpuAccess = null)
    {
        _gpuAccess = gpuAccess ?? new GpuAccessGate();
        _journal = journal; _capture = new WindowGraphicsCapture(journal, _gpuAccess); _dda = new DdaDesktopCapture(journal, _gpuAccess);
    }
    private int _busy, _stopRequested = 1, _disposed;
    private long _epoch;
    internal bool WgcFramePending => _capture.FramePending;
    internal long WgcArrivals => _capture.Arrivals;
    internal long WgcFrames => _capture.Frames;
    internal string WgcModernDiagnostics => _capture.ModernDiagnostics;
    internal string WgcCacheDiagnostics => _capture.CacheDiagnostics;
    internal (long Copies, long Bytes) WgcCopyWork => _capture.CopyWork;
    internal bool IsBusy => Volatile.Read(ref _busy) != 0;

    internal Task<BackgroundCaptureResult>? TryCaptureAsync(IntPtr hwnd, PixelRegion required,
        PixelRegion region, string reason, DesktopSnapshot? previous, DesktopSnapshot? opening, bool keepSession, ID3D11Device? renderDevice,
        IntPtr monitorWgc = default, bool eventDriven = false, bool modern = false, int fps = 60)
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
                        _dda.Close();
                        _lastMode = false;
                    }
                    _capture.BeginRequest(eventDriven, modern, fps);
                    bool Canceled() => epoch != Volatile.Read(ref _epoch);
                    bool monitorHandled = false;
                    snapshot = null; detail = "";
                    if (monitorWgc != IntPtr.Zero)
                        monitorHandled = _capture.TryCaptureMonitor(hwnd, monitorWgc, required, region, reason, previous, renderDevice, Canceled, out snapshot, out detail);
                    if (!monitorHandled && !Canceled())
                    {
                        string monitorDetail = detail;
                        snapshot = _capture.TryCapture(hwnd, required, region, reason, opening, previous, renderDevice, Canceled, out detail);
                        if (monitorWgc != IntPtr.Zero) detail = monitorDetail + " | WGC window fallback: " + detail;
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

    internal void DiscardPreparedOutputs()
    {
        if (Volatile.Read(ref _disposed) == 0)
            _ = _worker.Submit(() => { using var access = _gpuAccess.EnterWorker(); _dda.DiscardPrepared(); return true; });
    }

    internal void Stop()
    {
        if (Interlocked.Exchange(ref _stopRequested, 1) != 0) return;
        long epoch = Interlocked.Increment(ref _epoch);
        DdaStreamPacket? pending;
        lock (_streamGate)
        {
            _streamRequest = null;
            pending = _streamMailbox.Take();
        }
        if (pending != null) ReleasePacket(pending);
        _journal.Write("WORKER", $"Stop requested; epoch={epoch}; busy={IsBusy}");
        _ = _worker.Submit(() =>
        {
            lock (_gate)
            {
                if (epoch != Volatile.Read(ref _epoch) || Volatile.Read(ref _stopRequested) == 0) return false;
                using var access = _gpuAccess.EnterWorker();
                int hr = Win32Interop.RoInitialize(1);
                try { _capture.Close(); _dda.Close(preservePrepared: Volatile.Read(ref _disposed) == 0); _lastMode = null; _journal.Write("WORKER", $"Capture sessions stopped; epoch={epoch}"); }
                finally { if (hr >= 0) Win32Interop.RoUninitialize(); }
                return true;
            }
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Stop();
        _ = _worker.Submit(() => { using var access = _gpuAccess.EnterWorker(); _dda.Close(); return true; });
        _worker.Dispose();
    }
}

using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Threading;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// A high-resolution clock posts at most one outstanding dispatcher request.
// Rendering and all D3DImage operations remain on the owning WPF thread.
internal sealed class PresentationPulse : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Action _tick;
    private readonly DiagnosticJournal _journal;
    private int _rate, _stopped, _queued, _yieldToCompositor;
    private long _requests, _coalesced;
    private double _queueSum, _queueMax, _callbackSum, _callbackMax;
    private int _queueCount, _callbackCount;
    private readonly FrameIntervalStats _queueLatency = new(), _callbackLatency = new();

    // Called on the dispatcher, just like the timing accumulators.
    internal double? LastQueueP95Ms { get; private set; }
    internal double? LastCallbackP95Ms { get; private set; }
    internal double? LastQueueMaxMs { get; private set; }
    internal double? LastCallbackMaxMs { get; private set; }
    internal string TakeTimingSample()
    {
        var queue = _queueLatency.Take(); var callback = _callbackLatency.Take();
        LastQueueP95Ms = queue.Count > 0 ? queue.P95 : null;
        LastCallbackP95Ms = callback.Count > 0 ? callback.P95 : null;
        LastQueueMaxMs = _queueCount > 0 ? _queueMax : null;
        LastCallbackMaxMs = _callbackCount > 0 ? _callbackMax : null;
        string result = $"queue avg={(_queueCount == 0 ? 0 : _queueSum / _queueCount):F2}ms; queue max={_queueMax:F2}ms; full tick avg={(_callbackCount == 0 ? 0 : _callbackSum / _callbackCount):F2}ms; full tick max={_callbackMax:F2}ms; queue latency {FrameIntervalStats.Format(queue)}; callback latency {FrameIntervalStats.Format(callback)}";
        _queueSum = _queueMax = _callbackSum = _callbackMax = 0;
        _queueCount = _callbackCount = 0;
        return result;
    }
    private long _lastTickError = long.MinValue, _lastSlowTick = long.MinValue;
    internal long Requests => Interlocked.Read(ref _requests);
    internal long Coalesced => Interlocked.Read(ref _coalesced);

    internal PresentationPulse(Dispatcher dispatcher, Action tick, int rate, DiagnosticJournal journal)
    {
        _dispatcher = dispatcher; _tick = tick; _journal = journal;
        SetRate(rate);
        new Thread(Run) { IsBackground = true, Name = "LiquidGlassPro presentation clock" }.Start();
    }

    internal void SetRate(int rate) => Volatile.Write(ref _rate, Math.Clamp(rate, 1, 120));

    internal void SetYieldToCompositor(bool enabled) => Volatile.Write(ref _yieldToCompositor, enabled ? 1 : 0);

    private void Run()
    {
        try
        {
            using var waiter = new CaptureDeadlineWaiter();
            _journal.Write("PULSE", $"Started; high-resolution timer={waiter.HighResolution}");
            var clock = Stopwatch.StartNew();
            double next = 0;
            int lastRate = 0;
            while (Volatile.Read(ref _stopped) == 0 && !_dispatcher.HasShutdownStarted)
            {
                double now = clock.Elapsed.TotalMilliseconds;
                int rate = Volatile.Read(ref _rate);
                if (rate != lastRate) { next = now; lastRate = rate; }
                if (now < next) { waiter.Wait(next - now); continue; }
                next = RenderingPolicy.NextCaptureDeadline(next, now, 1000.0 / rate);
                Interlocked.Increment(ref _requests);
                if (Interlocked.CompareExchange(ref _queued, 1, 0) != 0)
                { Interlocked.Increment(ref _coalesced); continue; }
                try
                {
                    long queuedAt = Stopwatch.GetTimestamp();
                    _dispatcher.BeginInvoke(Volatile.Read(ref _yieldToCompositor) != 0 ? DispatcherPriority.Input : DispatcherPriority.Render, new Action(() =>
                    {
                        long started = Stopwatch.GetTimestamp();
                        double delay = Stopwatch.GetElapsedTime(queuedAt, started).TotalMilliseconds;
                        _queueLatency.Add(delay);
                        _queueCount++; _queueSum += delay; _queueMax = Math.Max(_queueMax, delay);
                        try { if (Volatile.Read(ref _stopped) == 0) _tick(); }
                        catch (Exception ex)
                        {
                            long now = Environment.TickCount64;
                            if (_lastTickError == long.MinValue || now - _lastTickError >= 1000)
                            {
                                _lastTickError = now;
                                _journal.Write("PULSE", $"UI update failed: {ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}");
                            }
                        }
                        finally
                        {
                            double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                            _callbackLatency.Add(elapsed);
                            _callbackCount++; _callbackSum += elapsed; _callbackMax = Math.Max(_callbackMax, elapsed);
                            long wall = Environment.TickCount64;
                            if ((delay >= 50 || elapsed >= 33) && (_lastSlowTick == long.MinValue || wall - _lastSlowTick >= 500))
                            { _lastSlowTick = wall; _journal.Write("UI-SLOW", $"dispatcher queue={delay:F1}ms; callback={elapsed:F1}ms; rate={Volatile.Read(ref _rate)}"); }
                            Volatile.Write(ref _queued, 0);
                        }
                    }));
                }
                catch (InvalidOperationException) { Volatile.Write(ref _queued, 0); break; }
            }
        }
        catch (Exception ex) { _journal.Write("PULSE", $"Clock failed: {ex.GetType().Name} 0x{ex.HResult:X8}"); }
        finally { Volatile.Write(ref _stopped, 1); _journal.Write("PULSE", "Stopped."); }
    }

    internal bool IsStopped => Volatile.Read(ref _stopped) != 0;
    public void Dispose() => Volatile.Write(ref _stopped, 1);
}

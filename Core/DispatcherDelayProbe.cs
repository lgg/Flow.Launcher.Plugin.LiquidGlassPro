using System.Diagnostics;
using System.Windows.Threading;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// Opt-in profiler. Only durations/priorities are recorded, not delegates,
// window text or query contents. Nested dispatcher frames are handled.
internal sealed class DispatcherDelayProbe : IDisposable
{
    private readonly DispatcherHooks _hooks;
    private readonly DiagnosticJournal _journal;
    private readonly object _gate = new();
    private readonly Dictionary<DispatcherOperation, (long Started, double QueueMs, long Id)> _running = new();
    private readonly Dictionary<DispatcherOperation, long> _posted = new();
    private long _sequence, _lastReport;
    private int _suppressed;
    private double _maxQueue, _maxWall;
    private bool _disposed;
    internal DispatcherDelayProbe(Dispatcher dispatcher, DiagnosticJournal journal)
    {
        _journal = journal; _hooks = dispatcher.Hooks;
        _hooks.OperationPosted += Posted;
        _hooks.OperationStarted += Started;
        _hooks.OperationCompleted += Completed;
        _hooks.OperationAborted += Aborted;
    }
    private void Posted(object? sender, DispatcherHookEventArgs e)
    {
        lock (_gate) if (!_disposed && _posted.Count < 1024) _posted[e.Operation] = Stopwatch.GetTimestamp();
    }
    private void Started(object? sender, DispatcherHookEventArgs e)
    {
        lock (_gate)
        {
            if (_disposed) return;
            long now = Stopwatch.GetTimestamp();
            double queue = _posted.Remove(e.Operation, out var posted) ? Stopwatch.GetElapsedTime(posted, now).TotalMilliseconds : -1;
            if (_running.Count < 256) _running[e.Operation] = (now, queue, ++_sequence);
        }
    }
    private void Completed(object? sender, DispatcherHookEventArgs e)
    {
        (long Started, double QueueMs, long Id) sample;
        lock (_gate) if (_disposed || !_running.Remove(e.Operation, out sample)) return;
        double ms = Stopwatch.GetElapsedTime(sample.Started).TotalMilliseconds;
        if (ms < 33 && sample.QueueMs < 33) return;
        long now = Environment.TickCount64;
        _maxQueue = Math.Max(_maxQueue, sample.QueueMs); _maxWall = Math.Max(_maxWall, ms);
        if (now - _lastReport < 250 && ms < 100) { _suppressed++; return; }
        _journal.Write("DISPATCHER-OP", $"id={sample.Id}; priority={e.Operation.Priority}; queue={sample.QueueMs:F2}ms; wall={ms:F2}ms; coalesced={_suppressed}; max queue/wall={_maxQueue:F2}/{_maxWall:F2}ms");
        _lastReport = now; _suppressed = 0; _maxQueue = _maxWall = 0;
    }
    private void Aborted(object? sender, DispatcherHookEventArgs e)
    { lock (_gate) { _running.Remove(e.Operation); _posted.Remove(e.Operation); } }
    public void Dispose()
    {
        lock (_gate) { if (_disposed) return; _disposed = true; _running.Clear(); _posted.Clear(); }
        _hooks.OperationPosted -= Posted;
        _hooks.OperationStarted -= Started;
        _hooks.OperationCompleted -= Completed;
        _hooks.OperationAborted -= Aborted;
    }
}

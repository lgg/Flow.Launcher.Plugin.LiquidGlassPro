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
    private readonly Dictionary<DispatcherOperation, long> _running = new();
    private bool _disposed;
    internal DispatcherDelayProbe(Dispatcher dispatcher, DiagnosticJournal journal)
    {
        _journal = journal; _hooks = dispatcher.Hooks;
        _hooks.OperationStarted += Started;
        _hooks.OperationCompleted += Completed;
        _hooks.OperationAborted += Aborted;
    }
    private void Started(object? sender, DispatcherHookEventArgs e)
    {
        lock (_gate) if (!_disposed && _running.Count < 256) _running[e.Operation] = Stopwatch.GetTimestamp();
    }
    private void Completed(object? sender, DispatcherHookEventArgs e)
    {
        long start;
        lock (_gate) if (_disposed || !_running.Remove(e.Operation, out start)) return;
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (ms >= 33) _journal.Write("DISPATCHER-OP", $"priority={e.Operation.Priority}; wall={ms:F2}ms");
    }
    private void Aborted(object? sender, DispatcherHookEventArgs e)
    { lock (_gate) _running.Remove(e.Operation); }
    public void Dispose()
    {
        lock (_gate) { if (_disposed) return; _disposed = true; _running.Clear(); }
        _hooks.OperationStarted -= Started;
        _hooks.OperationCompleted -= Completed;
        _hooks.OperationAborted -= Aborted;
    }
}

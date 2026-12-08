using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// A dedicated serial worker avoids scheduling every capture and teardown on
// the shared thread pool. Queue ownership is confined to this instance.
internal sealed class CaptureWorker : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;
    private readonly object _gate = new();
    private bool _disposed;

    internal CaptureWorker()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "LiquidGlassPro capture" };
        _thread.Start();
    }

    private void Run()
    {
        try { foreach (var action in _queue.GetConsumingEnumerable()) action(); }
        finally { _queue.Dispose(); }
    }

    internal Task<T> Submit<T>(Func<T> work)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_disposed) return Task.FromException<T>(new ObjectDisposedException(nameof(CaptureWorker)));
            _queue.Add(() =>
            {
                try { result.TrySetResult(work()); }
                catch (Exception ex) { result.TrySetException(ex); }
            });
        }
        return result.Task;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _queue.CompleteAdding();
        }
    }
}

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// Serializes native calls on the shared renderer device. Workers may wait;
// the dispatcher must never wait for a capture or optical worker.
internal sealed class GpuAccessGate
{
    private readonly object _gate = new();
    internal Lease EnterWorker() { Monitor.Enter(_gate); return new Lease(_gate); }
    internal Lease TryEnterUi() => Monitor.TryEnter(_gate) ? new Lease(_gate) : default;
    internal readonly struct Lease : IDisposable
    {
        private readonly object? _owner;
        internal Lease(object owner) => _owner = owner;
        internal bool Acquired => _owner != null;
        public void Dispose() { if (_owner != null) Monitor.Exit(_owner); }
    }
}

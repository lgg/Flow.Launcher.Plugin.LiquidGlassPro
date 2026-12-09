namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal sealed class RetainedResource<T> where T : class
{
    private readonly object _gate = new();
    private readonly Action<T> _release;
    private T? _value;
    private bool _ownerReleased;
    private int _readers;
    internal RetainedResource(T value, Action<T> release) { _value = value; _release = release; }
    internal T? OwnerValue { get { lock (_gate) return _ownerReleased ? null : _value; } }
    internal Lease? Acquire()
    {
        lock (_gate)
        {
            if (_ownerReleased || _value == null) return null;
            _readers++;
            return new Lease(this, _value);
        }
    }
    internal void ReleaseOwner() => Release(true);
    private void Release(bool owner)
    {
        T? value = null;
        lock (_gate)
        {
            if (owner)
            {
                if (_ownerReleased) return;
                _ownerReleased = true;
            }
            else _readers--;
            if (_ownerReleased && _readers == 0) { value = _value; _value = null; }
        }
        if (value != null) _release(value);
    }
    internal sealed class Lease : IDisposable
    {
        private RetainedResource<T>? _owner;
        internal T Value { get; }
        internal Lease(RetainedResource<T> owner, T value) { _owner = owner; Value = value; }
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release(false);
    }
}

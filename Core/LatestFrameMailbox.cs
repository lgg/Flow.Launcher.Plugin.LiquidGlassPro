namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// A one-slot ownership transfer. All operations are called under the
// stream's state lock, including generation checks and cancellation.
internal sealed class LatestFrameMailbox<T> where T : class
{
    private T? _item;
    internal bool HasItem => _item != null;
    internal T? Exchange(T item)
    {
        var old = _item;
        _item = item;
        return old;
    }

    internal bool Publish(T item, Action<T> release)
    {
        var old = Exchange(item);
        if (old == null) return false;
        release(old);
        return true;
    }

    internal T? Take()
    {
        var item = _item;
        _item = null;
        return item;
    }

    internal void Clear(Action<T> release)
    {
        if (Take() is { } item) release(item);
    }
}

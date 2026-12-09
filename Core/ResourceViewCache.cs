namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// A view owns a native reference to its texture, so its native identity cannot
// be recycled while the cache contains the view. Confined to one renderer
// thread/device. Snapshot ownership and frame validity remain separate.
internal sealed class ResourceViewCache<T> : IDisposable where T : class, IDisposable
{
    private readonly int _limit;
    private readonly long _budget;
    private readonly List<(IntPtr Key, long Pixels, T Value)> _items = new();
    private long _pixels;
    internal long Hits { get; private set; }
    internal long Misses { get; private set; }
    internal ResourceViewCache(int limit, long budget) { _limit = limit; _budget = budget; }
    internal T Get(IntPtr key, long pixels, Func<T> create)
    {
        int index = _items.FindIndex(item => item.Key == key);
        if (index >= 0)
        {
            var item = _items[index]; _items.RemoveAt(index); _items.Add(item); Hits++; return item.Value;
        }
        Misses++;
        // A single oversized view is retained until the next use. Never return
        // an already disposed object, and never cache more than one such view.
        while (_items.Count > 0 && (_items.Count >= _limit || _pixels + pixels > _budget))
        {
            var old = _items[0]; _items.RemoveAt(0); _pixels -= old.Pixels; old.Value.Dispose();
        }
        T result = create();
        _items.Add((key, pixels, result)); _pixels += pixels;
        return result;
    }
    public void Dispose()
    {
        foreach (var item in _items) item.Value.Dispose();
        _items.Clear(); _pixels = 0;
    }
}

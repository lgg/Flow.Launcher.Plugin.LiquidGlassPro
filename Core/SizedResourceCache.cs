namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// Device-local, exact-size resource reuse with explicit ownership transfer.
internal sealed class SizedResourceCache<T> : IDisposable where T : class, IDisposable
{
    private readonly int _limit;
    private readonly long _pixelBudget;
    private readonly List<(int Width, int Height, T Resource)> _items = new();
    private long _pixels;

    internal SizedResourceCache(int limit, long pixelBudget) { _limit = limit; _pixelBudget = pixelBudget; }
    internal int Count => _items.Count;
    internal T? Take(int width, int height)
    {
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            var item = _items[i];
            if (item.Width != width || item.Height != height) continue;
            _items.RemoveAt(i); _pixels -= (long)width * height;
            return item.Resource;
        }
        return null;
    }
    internal void Store(int width, int height, T resource)
    {
        long pixels = (long)width * height;
        if (width <= 0 || height <= 0 || pixels > _pixelBudget || _limit <= 0) { resource.Dispose(); return; }
        while (_items.Count > 0 && (_items.Count >= _limit || _pixels + pixels > _pixelBudget))
        {
            var old = _items[0]; _items.RemoveAt(0); _pixels -= (long)old.Width * old.Height; old.Resource.Dispose();
        }
        _items.Add((width, height, resource)); _pixels += pixels;
    }
    public void Dispose()
    {
        foreach (var item in _items) item.Resource.Dispose();
        _items.Clear(); _pixels = 0;
    }
}

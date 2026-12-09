namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// Fixed-size rolling sample: no per-frame allocation or sorting on the hot path.
// Caller confines this instance to its owning thread.
internal sealed class FrameIntervalStats
{
    private readonly double[] _values = new double[256];
    private int _count, _next, _over33, _over50;
    private bool _truncated;
    internal void Add(double ms)
    {
        if (!double.IsFinite(ms) || ms < 0) return;
        if (_count == _values.Length)
        {
            _truncated = true;
            if (_values[_next] > 1000.0 / 30) _over33--;
            if (_values[_next] > 50) _over50--;
        }
        _values[_next] = ms; _next = (_next + 1) % _values.Length;
        _count = Math.Min(_count + 1, _values.Length);
        if (ms > 1000.0 / 30) _over33++;
        if (ms > 50) _over50++;
    }
    internal (int Count, double P50, double P95, double P99, int Over33, int Over50) Take() => Take(out _);
    internal (int Count, double P50, double P95, double P99, int Over33, int Over50) Take(out double[] sorted) => Take(out sorted, out _);
    internal (int Count, double P50, double P95, double P99, int Over33, int Over50) Take(out double[] sorted, out bool truncated)
    {
        truncated = _truncated;
        _truncated = false;
        sorted = _values.AsSpan(0, _count).ToArray();
        Array.Sort(sorted);
        var samples = sorted;
        double P(double p) => samples.Length == 0 ? 0 : samples[Math.Clamp((int)Math.Ceiling(p * samples.Length) - 1, 0, samples.Length - 1)];
        var result = (_count, P(.5), P(.95), P(.99), _over33, _over50);
        _count = _next = _over33 = _over50 = 0;
        return result;
    }
    internal string Describe()
    {
        return Format(Take());
    }

    internal static string Format((int Count, double P50, double P95, double P99, int Over33, int Over50) s) =>
        $"n={s.Count}; p50/p95/p99={s.P50:F2}/{s.P95:F2}/{s.P99:F2}ms; >33ms={s.Over33}; >50ms={s.Over50}";
}

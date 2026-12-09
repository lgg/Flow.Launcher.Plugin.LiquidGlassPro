namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal sealed class PerformanceBenchmark
{
    internal readonly record struct Mode(string Name, bool Wait, bool Crop, bool Direct, bool Clock, bool Async);
    internal static readonly Mode[] Modes =
    {
        new("baseline", false, false, false, false, false),
        new("crop", false, true, false, false, false),
        new("direct", false, false, true, false, false),
        new("crop+direct", false, true, true, false, false),
        new("wait+crop+direct", true, true, true, false, false),
        new("clock+crop+direct", false, true, true, true, false),
        new("async+crop+direct", false, true, true, false, true)
    };
    private readonly List<double> _p95 = new(), _p99 = new();
    private double _seconds, _accepted, _optical;
    private int _intervals, _over33, _over50;
    private bool _fallback;
    internal void MarkFallback() => _fallback = true;
    internal int Index { get; private set; }
    internal double StartedAt { get; private set; }
    internal Mode Current => Modes[Index];
    internal PerformanceBenchmark(double now) => StartedAt = now;
    internal bool Add(double now, double seconds, int optical, int accepted, (int Count, double P50, double P95, double P99, int Over33, int Over50) intervals)
    {
        if (now - StartedAt - seconds * 1000 < 5000) return false;
        _seconds += seconds; _optical += optical; _accepted += accepted;
        if (intervals.Count > 0)
        {
            _p95.Add(intervals.P95); _p99.Add(intervals.P99);
            _intervals += intervals.Count; _over33 += intervals.Over33; _over50 += intervals.Over50;
        }
        return _seconds >= 20;
    }
    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        values.Sort(); int n = values.Count; return (values[(n - 1) / 2] + values[n / 2]) / 2;
    }
    internal string Summary() => $"{Current.Name}: seconds={_seconds:F1}; optical={_optical / Math.Max(.001, _seconds):F1}/s; accepted={_accepted / Math.Max(.001, _seconds):F1}/s; median-window p95/p99={Median(_p95):F2}/{Median(_p99):F2}ms; intervals={_intervals}; >33ms={_over33}; >50ms={_over50}; async fallback={_fallback}";
    internal bool Advance(double now)
    {
        if (Index + 1 >= Modes.Length) return false;
        Index++; StartedAt = now; _seconds = _accepted = _optical = 0;
        _intervals = _over33 = _over50 = 0; _fallback = false; _p95.Clear(); _p99.Clear(); return true;
    }
}

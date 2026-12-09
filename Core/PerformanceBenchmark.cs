namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal sealed class PerformanceBenchmark
{
    internal readonly record struct Mode(string Name, bool Wait, bool Crop, bool Direct, bool Clock, bool Async, BackgroundSourceMode Source = BackgroundSourceMode.Auto, bool SinglePoll = false, bool? OptimizedOptics = null, bool Roi = false, bool WgcEvents = false, bool WgcModern = false, bool DuplicateOutput1 = false, bool CombinedOptimized = false)
    {
        internal void ApplyTo(PluginSettings settings, bool sources)
        {
            if (OptimizedOptics is bool optimized) { settings.ExperimentalOptimizedOptics = optimized; return; }
            settings.DdaWait = Wait; settings.DdaCompact = Crop; settings.DdaDirect = Direct;
            settings.DdaAutoCrop = false; settings.DdaSinglePoll = SinglePoll; settings.ExperimentalDirectRoi = Roi;
            settings.ExperimentalCompositionPacing = Clock; settings.ExperimentalAsyncOptical = Async;
            if (sources)
            {
                settings.BackgroundSource = Source;
                settings.ExperimentalWgcEvents = WgcEvents; settings.ExperimentalWgcModern = WgcModern;
                settings.ExperimentalDuplicateOutput1 = DuplicateOutput1;
            }
        }
    }
    internal sealed record Choice(Mode Mode, bool Sources, string Description, bool Key = false)
    {
        internal bool Optics => Mode.OptimizedOptics.HasValue;
        internal void ApplyTo(PluginSettings settings)
        {
            Mode.ApplyTo(settings, Sources || Key);
            if (Key)
            {
                settings.ExperimentalDdaExclusion = true;
                settings.ExperimentalOptimizedOptics = Mode.CombinedOptimized;
            }
        }
    }
    internal static Mode[] RecommendationModes(bool sources, bool optics, bool key) =>
        key ? KeyModes.Where(IsKeyCandidate).ToArray() : ProfileModes(sources, optics);
    private static bool IsKeyCandidate(Mode mode) => mode.Source == BackgroundSourceMode.Auto &&
        !mode.OptimizedOptics.HasValue && mode.Name != "baseline-repeat";
    internal static readonly Mode[] Modes =
    {
        new("baseline", false, false, false, false, false),
        new("crop", false, true, false, false, false),
        new("direct", false, false, true, false, false),
        new("crop+direct", false, true, true, false, false),
        new("wait+crop+direct", true, true, true, false, false),
        new("clock+crop+direct", false, true, true, true, false),
        new("async+crop+direct", false, true, true, false, true),
        new("crop+direct+singlepoll", false, true, true, false, false, SinglePoll: true),
        new("direct+singlepoll", false, false, true, false, false, SinglePoll: true),
        new("crop+direct+singlepoll+clock", false, true, true, true, false, SinglePoll: true),
        new("crop+direct+roi", false, true, true, false, false, Roi: true)
    };
    internal static readonly Mode[] QuickCandidates =
    {
        new("crop+direct+singlepoll+optimized", false, true, true, false, false, SinglePoll: true, CombinedOptimized: true),
        new("crop+direct+singlepoll+roi+optimized", false, true, true, false, false, SinglePoll: true, Roi: true, CombinedOptimized: true)
    };
    internal static int QuickRenderCount => Modes.Length + QuickCandidates.Length;
    internal static int QuickStageCount => QuickRenderCount + SourceModes.Length + OpticsModes.Length;
    internal static readonly Mode[] SourceModes =
    {
        new("auto", false, false, false, false, false),
        new("auto-duplicateoutput1", false, false, false, false, false, DuplicateOutput1: true),
        new("wgc-windows", false, false, false, false, false, BackgroundSourceMode.WindowGraphicsCapture),
        new("wgc-windows-events", false, false, false, false, false, BackgroundSourceMode.WindowGraphicsCapture, WgcEvents: true),
        new("wgc-windows-modern", false, false, false, false, false, BackgroundSourceMode.WindowGraphicsCapture, WgcEvents: true, WgcModern: true),
        new("wgc-monitor", false, false, false, false, false, BackgroundSourceMode.MonitorGraphicsCapture),
        new("wgc-monitor-events", false, false, false, false, false, BackgroundSourceMode.MonitorGraphicsCapture, WgcEvents: true),
        new("wgc-monitor-modern", false, false, false, false, false, BackgroundSourceMode.MonitorGraphicsCapture, WgcEvents: true, WgcModern: true)
    };
    internal static readonly Mode[] OpticsModes =
    {
        new("original-optics", false, false, false, false, false, OptimizedOptics: false),
        new("optimized-optics", false, false, false, false, false, OptimizedOptics: true)
    };
    private static readonly Mode[] KeyModes =
    {
        Modes[0], Modes[3], Modes[7], Modes[9], Modes[6], Modes[10],
        QuickCandidates[0], QuickCandidates[1], SourceModes[2],
        OpticsModes[0], OpticsModes[1], Modes[0] with { Name = "baseline-repeat" }
    };
    private static readonly Mode[] SmokeModes =
    {
        Modes[0], Modes[7], QuickCandidates[0], Modes[0] with { Name = "baseline-repeat" }
    };
    internal static Mode[] ProfileModes(bool sources, bool optics) => optics ? OpticsModes : sources ? SourceModes : Modes;
    private readonly Mode[] _schedule;
    private readonly int _modeCount;
    internal bool Sources { get; }
    internal bool Optics { get; }
    internal bool Quick { get; }
    internal string ScreeningProfile { get; }
    internal bool ShortScreening => ScreeningProfile is "key" or "smoke" or "confirm";
    internal bool KeyRecommendation => ScreeningProfile is "key" or "confirm";
    private readonly string[]? _confirmationModes;
    internal static bool ValidConfirmation(string[]? names) => names is { Length: 2 } &&
        names[0] != names[1] && names.All(n => KeyModes.Any(m => IsKeyCandidate(m) && m.Name == n));
    internal bool CurrentSources => Sources || (ShortScreening ? Current.Source != BackgroundSourceMode.Auto : Quick && Index >= QuickRenderCount && Index < QuickRenderCount + SourceModes.Length);
    internal bool CurrentOptics => Optics || (ShortScreening ? Current.OptimizedOptics.HasValue : Quick && Index >= QuickRenderCount + SourceModes.Length);
    internal int LimitSeconds => ScreeningProfile switch { "key" => 180, "smoke" => 60, "confirm" => 85, _ => QuickLimitSeconds };
    internal const int QuickLimitSeconds = 350;
    internal const int QuickGeometrySettleMs = 1000;
    internal static bool GeometryInvalid(bool compatible, bool stageMatches, bool adapterMatches, double motionAgeMs, double sampleSeconds) =>
        !compatible || !stageMatches || !adapterMatches || motionAgeMs < Math.Max(300, sampleSeconds * 1000);
    internal int WarmupSeconds => ShortScreening ? 3 : 5;
    internal int MeasurementSeconds => ScreeningProfile == "smoke" ? 7 : Quick ? 9 : 20;
    internal void ApplyCurrentTo(PluginSettings settings)
    {
        if (ShortScreening && CurrentOptics)
        {
            // Both shader stages explicitly use the same capture configuration.
            Modes[7].ApplyTo(settings, true);
            settings.ExperimentalDdaExclusion = true;
        }
        Current.ApplyTo(settings, CurrentSources || (Quick && !CurrentOptics));
        if (Quick && !CurrentOptics)
        {
            settings.ExperimentalDdaExclusion = true;
            settings.ExperimentalOptimizedOptics = Current.CombinedOptimized;
        }
    }
    internal int Cycles => TotalStages / _modeCount;
    private readonly List<Measurement> _measurements = new();
    internal sealed record WindowMetrics(int UniqueSources, int RepeatedSources, long OpticalSubmissions,
        long MailboxDrops, long CropCopies, long CropBytes, long SharedCopies, long SharedBytes,
        double? ProcessCpuMs, long? ProcessWorkingSetBytes, long? ProcessPrivateBytes,
        double? GpuPassMs, double? QueueP95Ms, double? CallbackP95Ms, string Presentation, string Optics, long CaptureCopies = 0, long CaptureBytes = 0,
        long WgcArrivals = 0, long WgcFrames = 0, long WgcCopies = 0, long WgcBytes = 0, long? ProcessGpuLocalBytes = null, long? ProcessGpuNonLocalBytes = null,
        double? QueueMaxMs = null, double? CallbackMaxMs = null,
        long PresentationDeferrals = 0, long PreflightSkips = 0, long AsyncPresented = 0, long DirectRoiFrames = 0,
        double? PresentationWaitMaxMs = null, double? UiGeometryMaxMs = null, double? UiDrainMaxMs = null,
        double? UiRenderMaxMs = null, double? UiSampleMaxMs = null, string? SlowNativeOperation = null,
        double? SlowNativeMs = null, string? AsyncStatus = null)
    {
        internal bool Valid => UniqueSources >= 0 && RepeatedSources >= 0 && OpticalSubmissions >= 0 &&
            MailboxDrops >= 0 && WgcArrivals >= 0 && WgcFrames >= 0 && WgcCopies >= 0 && WgcBytes >= 0 && CaptureCopies >= 0 && CaptureBytes >= 0 && CropCopies >= 0 && CropBytes >= 0 && SharedCopies >= 0 && SharedBytes >= 0 &&
            (ProcessCpuMs == null || double.IsFinite(ProcessCpuMs.Value) && ProcessCpuMs >= 0) &&
            (ProcessWorkingSetBytes == null || ProcessWorkingSetBytes >= 0) &&
            (ProcessPrivateBytes == null || ProcessPrivateBytes >= 0) &&
            (ProcessGpuLocalBytes == null || ProcessGpuLocalBytes >= 0) && (ProcessGpuNonLocalBytes == null || ProcessGpuNonLocalBytes >= 0) &&
            (GpuPassMs == null || double.IsFinite(GpuPassMs.Value) && GpuPassMs >= 0) &&
            (QueueP95Ms == null || double.IsFinite(QueueP95Ms.Value) && QueueP95Ms >= 0) &&
            (CallbackP95Ms == null || double.IsFinite(CallbackP95Ms.Value) && CallbackP95Ms >= 0) &&
            PresentationDeferrals >= 0 && PreflightSkips >= 0 && AsyncPresented >= 0 && DirectRoiFrames >= 0 &&
            new[] { UiGeometryMaxMs, UiDrainMaxMs, UiRenderMaxMs, UiSampleMaxMs, SlowNativeMs }.All(x => !x.HasValue || double.IsFinite(x.Value) && x.Value >= 0) &&
            (SlowNativeOperation == null || SlowNativeOperation.Length <= 128) &&
            (AsyncStatus == null || AsyncStatus.Length <= 512) &&
            (PresentationWaitMaxMs == null || double.IsFinite(PresentationWaitMaxMs.Value) && PresentationWaitMaxMs >= 0) &&
            (QueueMaxMs == null || double.IsFinite(QueueMaxMs.Value) && QueueMaxMs >= 0) &&
            (CallbackMaxMs == null || double.IsFinite(CallbackMaxMs.Value) && CallbackMaxMs >= 0) &&
            Presentation != null && Presentation.Length <= 256 && Optics != null && Optics.Length <= 256;
    }
    private readonly List<WindowMetrics> _metrics = new();
    internal sealed record Measurement(Mode Mode, double Optical, double Accepted, double P95, int Intervals, int Over33, bool Fallback, double? AgeP95,
        double? P50 = null, double P99 = 0, int Over50 = 0, double Seconds = 0,
        double SourceFrames = 0, double ProducedFrames = 0, int GateSkips = 0, string Actual = "",
        bool StagePercentiles = false, bool StageAgePercentile = false, WindowMetrics[]? Windows = null, string[]? FallbackReasons = null)
    {
        public double UniqueRate => Windows is { Length: > 0 } ? Windows.Sum(x => (double)x.UniqueSources) / Math.Max(.001, Seconds) : 0;
    }
    internal Measurement[] Measurements => _measurements.ToArray();
    private readonly List<double> _p95 = new(), _p99 = new(), _ageP95 = new();
    private readonly List<double> _stageIntervals = new(), _stageAges = new();
    private const int MaxStageSamples = 8192;
    private bool _rawIntervalsComplete = true, _rawAgesComplete = true;
    private static bool AppendSamples(List<double> target, double[]? values, int expected)
    {
        if (values == null || values.Length != expected || values.Length > MaxStageSamples - target.Count ||
            values.Any(value => !double.IsFinite(value) || value < 0)) return false;
        target.AddRange(values);
        return true;
    }
    private static double Percentile(List<double> values, double p)
    {
        if (values.Count == 0) return 0;
        values.Sort();
        return values[(int)Math.Ceiling(p * values.Count) - 1];
    }
    private bool HasStageIntervals => _rawIntervalsComplete && _stageIntervals.Count > 0;
    private bool HasStageAges => _rawAgesComplete && _stageAges.Count > 0;
    private double StageP95 => HasStageIntervals ? Percentile(_stageIntervals, .95) : Median(_p95);
    private double? StageAgeP95 => HasStageAges ? Percentile(_stageAges, .95) : _ageP95.Count == 0 ? null : Median(_ageP95);
    private readonly HashSet<string> _backends = new();
    private double _sourceFrames, _producedFrames; private int _gateSkips;
    private double _seconds, _accepted, _optical;
    private int _intervals, _over33, _over50;
    private bool _fallback;
    private readonly HashSet<string> _fallbackReasons = new();
    internal void MarkFallback(string reason = "unspecified") { _fallback = true; _fallbackReasons.Add(reason); }
    internal int Index { get; private set; }
    internal bool Paused { get; private set; }
    internal double MeasuredSeconds => _seconds;
    internal void Pause() => Paused = true;
    internal void Resume(double now) { Paused = false; StartedAt = now; }
    internal int WarmupRemaining(double now) => (int)Math.Ceiling(Math.Clamp((WarmupSeconds * 1000 - (now - StartedAt)) / 1000, 0, WarmupSeconds));
    internal int MeasurementRemaining => (int)Math.Ceiling(Math.Max(0, MeasurementSeconds - _seconds));
    internal int TotalStages => _schedule.Length;
    internal int CompletedStages => _measurements.Count;
    internal int Remaining(double now, bool stageApplied = true) => CompletedStages == TotalStages ? 0 :
        (TotalStages - Index - 1) * (WarmupSeconds + MeasurementSeconds) + MeasurementRemaining +
        (Paused || !stageApplied ? WarmupSeconds : WarmupRemaining(now));

    internal static string FormatDuration(int seconds) => $"{Math.Max(0, seconds) / 60:00}:{Math.Max(0, seconds) % 60:00}";

    internal string TimerStatus(double now, bool stageApplied, bool awaitingQuery, double? deadline)
    {
        if (CompletedStages == TotalStages) return "Total 00:00";
        string total = $"Total ~{FormatDuration(Remaining(now, stageApplied))}";
        if (Paused && !awaitingQuery) return total + " (paused)";
        if (Quick && deadline is double limit)
            total += $" · limit {FormatDuration((int)Math.Ceiling(Math.Max(0, limit - now) / 1000))}";
        return total;
    }
    internal enum QueryAction { Wait, Pause, Resume, Continue, Cancel }
    internal static QueryAction DecideQuery(bool visible, bool matches, bool paused, bool awaiting, bool expired)
    {
        if (!visible) return QueryAction.Pause;
        if (matches) return paused ? (awaiting ? QueryAction.Resume : QueryAction.Wait) : QueryAction.Continue;
        if (awaiting) return expired ? QueryAction.Cancel : QueryAction.Wait;
        return paused ? QueryAction.Wait : QueryAction.Pause;
    }
    internal static bool MatchesQuery(string? actual, string expected) => string.Equals(actual?.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase);
    internal double StartedAt { get; private set; }
    internal Mode Current => _schedule[Index];
    internal PerformanceBenchmark(double now, int cycles = 1, bool sources = false, bool optics = false, bool quick = false, string? screening = null, string[]? confirmation = null)
    {
        if (screening != null && (!quick || screening is not ("quick" or "key" or "smoke" or "confirm")))
            throw new ArgumentException("Invalid screening profile.", nameof(screening));
        ScreeningProfile = quick ? screening ?? "quick" : "";
        if (ScreeningProfile == "confirm" ? !ValidConfirmation(confirmation) : confirmation != null)
            throw new ArgumentException("Invalid confirmation pair.", nameof(confirmation));
        _confirmationModes = confirmation?.ToArray();
        if (quick && (sources || optics || cycles != 1)) throw new ArgumentException("Quick is a single combined cycle.");
        StartedAt = now; Sources = sources; Optics = optics; Quick = quick;
        var modes = ScreeningProfile switch
        {
            "key" => KeyModes,
            "smoke" => SmokeModes,
            "confirm" => new[] { confirmation![0], confirmation[1], confirmation[1], confirmation[0] }
                .Select(name => KeyModes.Single(m => m.Name == name)).ToArray(),
            "quick" => Modes.Concat(QuickCandidates).Concat(SourceModes).Concat(OpticsModes).ToArray(),
            _ => ProfileModes(sources, optics)
        }; _modeCount = modes.Length;
        _schedule = Enumerable.Range(0, Math.Clamp(cycles, 1, 3))
            .SelectMany(cycle => cycle % 2 == 0 ? modes.AsEnumerable() : modes.Reverse()).ToArray();
    }
    internal bool Add(double now, double seconds, int optical, int accepted, (int Count, double P50, double P95, double P99, int Over33, int Over50) intervals, double? sourceAgeP95 = null, long sourceFrames = 0, long producedFrames = 0, int gateSkips = 0, string? backend = null, double[]? rawIntervals = null, double[]? rawAges = null, bool rawIntervalsTruncated = false, bool rawAgesTruncated = false, WindowMetrics? metrics = null)
    {
        if (Paused || seconds <= 0 || !double.IsFinite(seconds) || now - StartedAt - seconds * 1000 < WarmupSeconds * 1000) return false;
        _seconds += seconds; _optical += optical; _accepted += accepted;
        if (metrics != null)
        {
            if (!metrics.Valid || _metrics.Count >= 64) MarkFallback("invalid or overflowing window metrics");
            else _metrics.Add(metrics);
        }
        if (sourceAgeP95 is double age && double.IsFinite(age) && age >= 0)
        {
            _ageP95.Add(age);
            _rawAgesComplete &= !rawAgesTruncated && AppendSamples(_stageAges, rawAges, rawAges?.Length ?? 0);
        }
        _sourceFrames += Math.Max(0, sourceFrames); _producedFrames += Math.Max(0, producedFrames); _gateSkips += Math.Max(0, gateSkips);
        if (!string.IsNullOrEmpty(backend))
        {
            _backends.Add(backend);
            if (_backends.Count > 1) MarkFallback("mixed capture backend");
        }
        if (intervals.Count > 0)
        {
            _p95.Add(intervals.P95); _p99.Add(intervals.P99);
            _rawIntervalsComplete &= !rawIntervalsTruncated && AppendSamples(_stageIntervals, rawIntervals, intervals.Count);
            if (rawIntervalsTruncated) MarkFallback("frame interval samples truncated");
            _intervals += intervals.Count; _over33 += intervals.Over33; _over50 += intervals.Over50;
        }
        return _seconds >= MeasurementSeconds;
    }
    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        values.Sort(); int n = values.Count; return (values[(n - 1) / 2] + values[n / 2]) / 2;
    }
    internal string Summary() => $"{Current.Name}: seconds={_seconds:F1}; optical={_optical / Math.Max(.001, _seconds):F1}/s; distinct source={_metrics.Sum(x => (double)x.UniqueSources) / Math.Max(.001, _seconds):F1}/s; accepted={_accepted / Math.Max(.001, _seconds):F1}/s; {(HasStageIntervals ? "stage p50/p95/p99=" + Percentile(_stageIntervals, .5).ToString("F2") + "/" : "median-window p95/p99=")}{StageP95:F2}/{(HasStageIntervals ? Percentile(_stageIntervals, .99) : Median(_p99)):F2}ms; intervals={_intervals}; >33ms={_over33}; >50ms={_over50}; fallback={_fallback}; reasons={string.Join(", ", _fallbackReasons.OrderBy(x => x))}; age P95={(StageAgeP95 is double age ? age.ToString("F2") + "ms" : "n/a")} ({(HasStageAges ? "stage" : "median-window")}); DDA acquired={_sourceFrames / Math.Max(.001, _seconds):F1}/s; DDA produced={_producedFrames / Math.Max(.001, _seconds):F1}/s; GPU gate skips={_gateSkips}; actual={string.Join(" | ", _backends.OrderBy(x => x))}" + ResourceSummary();
    private string ResourceSummary()
    {
        if (_metrics.Count == 0) return "";
        static string Peak(IEnumerable<double?> values) =>
            values.Max() is double peak ? peak.ToString("F2") : "n/a";
        static string Mid(IEnumerable<double?> values)
        {
            var samples = values.OfType<double>().ToList();
            return samples.Count == 0 ? "n/a" : Median(samples).ToString("F2");
        }
        double seconds = Math.Max(.001, _seconds);
        string cpu = _metrics.All(x => x.ProcessCpuMs.HasValue)
            ? (_metrics.Sum(x => x.ProcessCpuMs!.Value) / (1000 * seconds)).ToString("F2") : "n/a";
        string ram = _metrics.Max(x => x.ProcessWorkingSetBytes) is long bytes
            ? (bytes / 1048576d).ToString("F1") : "n/a";
        string Rate(Func<WindowMetrics, long> bytesOf) =>
            (_metrics.Sum(x => (double)bytesOf(x)) / (seconds * 1048576)).ToString("F1");
        return $"; CPU avg logical cores={cpu}; peak process RAM MiB={ram}; GPU pass sample median/max ms={Mid(_metrics.Select(x => x.GpuPassMs))}/{Peak(_metrics.Select(x => x.GpuPassMs))}; " +
            $"UI queue max-window P95/max ms={Peak(_metrics.Select(x => x.QueueP95Ms))}/{Peak(_metrics.Select(x => x.QueueMaxMs))}; " +
            $"UI callback max-window P95/max ms={Peak(_metrics.Select(x => x.CallbackP95Ms))}/{Peak(_metrics.Select(x => x.CallbackMaxMs))}; " +
            $"copy MiB/s DDA/crop/shared/WGC={Rate(x => x.CaptureBytes)}/{Rate(x => x.CropBytes)}/{Rate(x => x.SharedBytes)}/{Rate(x => x.WgcBytes)}; " +
            $"mailbox drops={_metrics.Sum(x => (long)x.MailboxDrops)}; WPF deferrals/preflight skips={_metrics.Sum(x => x.PresentationDeferrals)}/{_metrics.Sum(x => x.PreflightSkips)}; " +
            $"WPF lock max ms={Peak(_metrics.Select(x => x.PresentationWaitMaxMs))}; async presented={_metrics.Sum(x => x.AsyncPresented)}; ROI frames={_metrics.Sum(x => x.DirectRoiFrames)}; " +
            $"UI geometry/drain/render/sample max ms={Peak(_metrics.Select(x => x.UiGeometryMaxMs))}/{Peak(_metrics.Select(x => x.UiDrainMaxMs))}/{Peak(_metrics.Select(x => x.UiRenderMaxMs))}/{Peak(_metrics.Select(x => x.UiSampleMaxMs))}; " +
            $"slowest native operation={_metrics.OrderByDescending(x => x.SlowNativeMs ?? 0).First().SlowNativeOperation ?? "n/a"} {Peak(_metrics.Select(x => x.SlowNativeMs))}ms" +
            (Current.Async ? "; async status=" + (_metrics.LastOrDefault(x => !string.IsNullOrEmpty(x.AsyncStatus))?.AsyncStatus ?? "n/a") : "");
    }

    internal string CompleteStage()
    {
        if (Current.Async && _metrics.Sum(x => x.AsyncPresented) == 0) MarkFallback("no confirmed asynchronous presentations");
        if (Current.Roi && _metrics.Sum(x => x.DirectRoiFrames) == 0) MarkFallback("no confirmed direct ROI frames");
        _measurements.Add(new Measurement(Current, _optical / Math.Max(.001, _seconds), _accepted / Math.Max(.001, _seconds),
            StageP95, _intervals, _over33, _fallback, StageAgeP95,
            HasStageIntervals ? Percentile(_stageIntervals, .5) : null,
            HasStageIntervals ? Percentile(_stageIntervals, .99) : Median(_p99),
            _over50, _seconds, _sourceFrames, _producedFrames, _gateSkips,
            string.Join(" | ", _backends.OrderBy(x => x)), HasStageIntervals, HasStageAges, _metrics.ToArray(), _fallbackReasons.OrderBy(x => x).ToArray()));
        return Summary();
    }

    internal sealed record KeyRank(Mode Mode, double Score, double Unique, double P95, double P99, double Age, double? Cpu, double CopyMiB, double LongFraction);
    private static bool KeyUsable(Measurement m) => !m.Fallback && m.StagePercentiles && m.StageAgePercentile &&
        m.Seconds >= 8.5 && m.Intervals >= 100 && m.UniqueRate > 0 && m.Accepted > 0 && m.P95 > 0 && m.P99 >= m.P95 &&
        m.AgeP95 is > 0 && m.Actual.StartsWith("DuplicateOutput", StringComparison.Ordinal) &&
        m.Windows is { Length: > 0 } && (!m.Mode.Roi || m.Windows.Sum(w => w.DirectRoiFrames) > 0) &&
        (!m.Mode.Async || m.Windows.Sum(w => w.AsyncPresented) > 0);
    private static double RelativeDifference(double a, double b) => Math.Abs(a-b) / Math.Max(.001, (a+b)/2);
    internal KeyRank[] RankKey()
    {
        if (!KeyRecommendation || CompletedStages != TotalStages) return Array.Empty<KeyRank>();
        var candidates = _measurements.Where(m => IsKeyCandidate(m.Mode)).ToArray();
        double referenceUnique, referenceP95, referenceAge;
        if (ScreeningProfile == "key")
        {
            var first = _measurements[0]; var last = _measurements[^1];
            if (!KeyUsable(first) || !KeyUsable(last) || first.Actual != last.Actual ||
                RelativeDifference(first.UniqueRate, last.UniqueRate) > .15 ||
                RelativeDifference(first.P95, last.P95) > .25) return Array.Empty<KeyRank>();
            referenceUnique = (first.UniqueRate + last.UniqueRate) / 2;
            referenceP95 = (first.P95 + last.P95) / 2;
            referenceAge = (first.AgeP95!.Value + last.AgeP95!.Value) / 2;
        }
        else
        {
            if (candidates.Length != 4 || candidates.Any(m => !KeyUsable(m))) return Array.Empty<KeyRank>();
            foreach (var group in candidates.GroupBy(m => m.Mode))
            {
                var pair = group.ToArray();
                if (pair.Length != 2 || RelativeDifference(pair[0].UniqueRate, pair[1].UniqueRate) > .20 ||
                    RelativeDifference(pair[0].P95, pair[1].P95) > .30) return Array.Empty<KeyRank>();
            }
            referenceUnique = candidates.Max(m => m.UniqueRate);
            referenceP95 = candidates.Average(m => m.P95);
            referenceAge = candidates.Average(m => m.AgeP95!.Value);
        }
        return candidates.GroupBy(m => m.Mode)
            .Where(g => g.Count() == (ScreeningProfile == "confirm" ? 2 : 1) && g.All(KeyUsable))
            .Select(g =>
            {
                double unique = g.Average(m => Math.Min(m.UniqueRate, m.Accepted));
                double p95 = g.Average(m => m.P95), p99 = g.Average(m => m.P99), age = g.Average(m => m.AgeP95!.Value);
                double fraction = (double)g.Sum(m => m.Over33) / g.Sum(m => m.Intervals);
                var windows = g.SelectMany(m => m.Windows!).ToArray();
                double seconds = g.Sum(m => m.Seconds);
                double? cpu = windows.All(w => w.ProcessCpuMs.HasValue) ? windows.Sum(w => w.ProcessCpuMs!.Value) / (1000 * seconds) : null;
                double copy = windows.Sum(w => (double)w.CaptureBytes + w.CropBytes + w.SharedBytes) / (seconds * 1048576);
                // Dimensionless policy score. Latency and source freshness dominate; bandwidth and CPU are bounded tie-breakers.
                double score = 45 * unique / referenceUnique - 25 * p95 / referenceP95 - 10 * Math.Min(3, p99 / 300)
                    - 10 * age / Math.Max(1, referenceAge) - 20 * fraction - 5 * Math.Min(2, cpu ?? 1)
                    - 5 * Math.Min(2, copy / 300);
                return new KeyRank(g.Key, score, unique, p95, p99, age, cpu, copy, fraction);
            })
            .Where(x => x.Unique >= referenceUnique * .85 && x.P95 <= referenceP95 * 1.15 &&
                x.Age <= Math.Max(60, referenceAge * 1.35))
            .OrderByDescending(x => x.Score).ThenBy(x => x.P95).ToArray();
    }
    internal string Ranking()
    {
        if (!KeyRecommendation) return "";
        var ranks = RankKey();
        if (ranks.Length == 0) return "Configuration ranking: unavailable (incomplete, unstable baseline or no eligible DXGI candidate).";
        return "Configuration ranking (eligible DXGI modes; provisional):" + Environment.NewLine +
            string.Join(Environment.NewLine, ranks.Select((r,i) => $"{i+1}. {r.Mode.Name}; score={r.Score:F2}; distinct/accepted={r.Unique:F1}/s; P95/P99={r.P95:F1}/{r.P99:F1}ms; source age={r.Age:F1}ms; CPU={r.Cpu?.ToString("F2") ?? "n/a"}; copies={r.CopyMiB:F1}MiB/s")) +
            (ranks.Length > 1 && ranks[0].Score - ranks[1].Score < 3 ? Environment.NewLine + "Close results: confirm the top two with the ABBA comparison before applying." : "");
    }
    internal Choice? BestChoice()
    {
        if (KeyRecommendation)
        {
            var keyBest = RankKey().FirstOrDefault();
            return keyBest == null ? null : new(keyBest.Mode, true,
                $"Provisional recommendation (explicit apply only): {keyBest.Mode.Name}; distinct/accepted={keyBest.Unique:F1}/s; P95/P99={keyBest.P95:F1}/{keyBest.P99:F1}ms. Verify visual quality; short samples are not proof of rare-stall rates.", Key: true);
        }
        if (Quick || _measurements.Count != TotalStages) return null;
        int cycles = TotalStages / _modeCount;
        var ranked = _measurements.GroupBy(x => x.Mode)
            .Where(group => group.Count() == cycles && group.All(x => !x.Fallback && x.Intervals > 0 && x.UniqueRate > 0))
            .Select(group => new
            {
                Mode = group.Key, Optical = group.Average(x => x.Optical), Accepted = group.Average(x => x.Accepted), Unique = group.Average(x => x.UniqueRate),
                P95 = group.Average(x => x.P95),
                LongFraction = (double)group.Sum(x => x.Over33) / Math.Max(1, group.Sum(x => x.Intervals)),
                AgeP95 = group.All(x => x.AgeP95.HasValue) ? group.Average(x => x.AgeP95!.Value) : (double?)null
            })
            .OrderByDescending(x => Math.Min(x.Unique, x.Accepted) - 30 * x.LongFraction - (Sources ? 0 : Math.Max(0, (x.AgeP95 ?? 0) - 25) * .15))
            .ThenBy(x => x.P95).ToArray();
        if (ranked.Length == 0) return null;
        var best = ranked[0];
        static string Flag(bool value) => value ? "on" : "off";
        if (Optics) return new(best.Mode, false, $"Best measured optics (not applied): {best.Mode.Name}; optical={best.Optical:F1}/s; accepted={best.Accepted:F1}/s; stage P95={best.P95:F2}ms. Original remains the default; hardware and visual validation are independent.");
        if (Sources) return new(best.Mode, true, $"Best measured source (not applied): {best.Mode.Name}; optical={best.Optical:F1}/s; accepted={best.Accepted:F1}/s. WGC events={Flag(best.Mode.WgcEvents)}, Windows 11 WGC options={Flag(best.Mode.WgcModern)}, DuplicateOutput1={Flag(best.Mode.DuplicateOutput1)}. Compare actual backends and source-age availability; visual correctness required.");
        return new(best.Mode, false, $"Recommended (not applied): {best.Mode.Name}; optical={best.Optical:F1}/s; accepted={best.Accepted:F1}/s; " +
            $"mean stage P95={best.P95:F2}ms; >33ms={best.LongFraction:P1}; " +
            $"ddawait {Flag(best.Mode.Wait)}, ddacrop {Flag(best.Mode.Crop)}, ddadirect {Flag(best.Mode.Direct)}, " +
            $"compclock {Flag(best.Mode.Clock)}, asyncgpu {Flag(best.Mode.Async)}, ddasinglepoll {Flag(best.Mode.SinglePoll)}, ddaroi {Flag(best.Mode.Roi)}. " +
            "Score=min(distinct source submissions, accepted) - 30 × long-interval fraction - 0.15 × age P95 above 25ms (when available); verify visually.");
    }

    internal sealed record Checkpoint(int Cycles, bool Sources, bool Optics, int Index, double Seconds, double Optical, double Accepted,
        int Intervals, int Over33, int Over50, bool Fallback, double SourceFrames, double ProducedFrames, int GateSkips,
        Measurement[] Completed, double[] P95, double[] P99, double[] AgeP95, double[] RawIntervals, double[] RawAges,
        bool RawIntervalsComplete, bool RawAgesComplete, string[] Backends, WindowMetrics[] Windows, bool Quick = false, string[]? FallbackReasons = null, string? Screening = null, string[]? Confirmation = null);

    internal Checkpoint CaptureCheckpoint() => new(Cycles, Sources, Optics, Index, _seconds, _optical, _accepted,
        _intervals, _over33, _over50, _fallback, _sourceFrames, _producedFrames, _gateSkips,
        _measurements.ToArray(), _p95.ToArray(), _p99.ToArray(), _ageP95.ToArray(), _stageIntervals.ToArray(),
        _stageAges.ToArray(), _rawIntervalsComplete, _rawAgesComplete, _backends.ToArray(), _metrics.ToArray(), Quick, _fallbackReasons.OrderBy(x => x).ToArray(), Quick ? ScreeningProfile : null, _confirmationModes?.ToArray());

    internal static PerformanceBenchmark? Restore(Checkpoint? state, double now)
    {
        static bool Valid(double n) => double.IsFinite(n) && n >= 0;
        static bool Samples(double[]? a) => a != null && a.Length <= MaxStageSamples && a.All(Valid);
        if (state == null || state.Cycles is < 1 or > 3 || (state.Sources && state.Optics) || (state.Quick && (state.Sources || state.Optics || state.Cycles != 1)) || state.Index < 0 ||
            (state.Screening != null && (!state.Quick || state.Screening is not ("quick" or "key" or "smoke" or "confirm"))) ||
            (state.Screening == "confirm" ? !ValidConfirmation(state.Confirmation) : state.Confirmation != null) ||
            !Valid(state.Seconds) || state.Seconds > (state.Screening == "smoke" ? 9.5 : state.Quick ? 11.5 : 22.5) || !Valid(state.Optical) || !Valid(state.Accepted) ||
            !Valid(state.SourceFrames) || !Valid(state.ProducedFrames) || state.GateSkips < 0 ||
            state.Intervals < 0 || state.Over33 < 0 || state.Over50 < 0 ||
            state.Over50 > state.Over33 || state.Over33 > state.Intervals ||
            state.Completed == null || state.Completed.Length != state.Index ||
            !Samples(state.P95) || !Samples(state.P99) || !Samples(state.AgeP95) ||
            !Samples(state.RawIntervals) || !Samples(state.RawAges) || state.P95.Length != state.P99.Length ||
            (state.RawIntervalsComplete && state.RawIntervals.Length != state.Intervals) ||
            state.Windows == null || state.Windows.Length > 64 || state.Windows.Any(m => m == null || !m.Valid) ||
            (state.FallbackReasons != null && (state.FallbackReasons.Length > 32 || state.FallbackReasons.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 256))) ||
            state.Backends == null || state.Backends.Length > 32 ||
            state.Backends.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 512)) return null;
        var run = new PerformanceBenchmark(now, state.Cycles, state.Sources, state.Optics, state.Quick, state.Screening, state.Confirmation);
        if (state.Index >= run.TotalStages) return null;
        for (int i = 0; i < state.Completed.Length; i++)
        {
            var m = state.Completed[i];
            if (m == null || m.Mode != run._schedule[i] || !Valid(m.Optical) || !Valid(m.Accepted) ||
                !Valid(m.P95) || m.Intervals < 0 || m.Over33 < 0 || m.Over33 > m.Intervals ||
                (m.AgeP95 is double age && !Valid(age)) || (m.Windows != null && (m.Windows.Length > 64 || m.Windows.Any(w => w == null || !w.Valid)))) return null;
        }
        run.Index = state.Index; run.Paused = true;
        run._seconds = state.Seconds; run._optical = state.Optical; run._accepted = state.Accepted;
        run._intervals = state.Intervals; run._over33 = state.Over33; run._over50 = state.Over50;
        run._fallback = state.Fallback; if (state.FallbackReasons != null) run._fallbackReasons.UnionWith(state.FallbackReasons); run._sourceFrames = state.SourceFrames;
        run._producedFrames = state.ProducedFrames; run._gateSkips = state.GateSkips;
        run._measurements.AddRange(state.Completed);
        run._p95.AddRange(state.P95); run._p99.AddRange(state.P99); run._ageP95.AddRange(state.AgeP95);
        run._stageIntervals.AddRange(state.RawIntervals); run._stageAges.AddRange(state.RawAges);
        run._rawIntervalsComplete = state.RawIntervalsComplete; run._rawAgesComplete = state.RawAgesComplete;
        run._backends.UnionWith(state.Backends);
        run._metrics.AddRange(state.Windows);
        return run;
    }

    internal string Recommendation() => KeyRecommendation ? (BestChoice()?.Description ?? "Recommendation unavailable: incomplete, unstable or no eligible DXGI mode.") + Environment.NewLine + Ranking() : Quick ? (_measurements.Count != TotalStages ? $"Incomplete {ScreeningProfile} screening: " : $"{char.ToUpperInvariant(ScreeningProfile[0])}{ScreeningProfile[1..]} screening only: ") + "Compare render, capture and optics groups separately; compare combined optics candidates against their matching render mode; no automatic recommendation. Short samples are not proof of stable rankings." : BestChoice()?.Description ?? (_measurements.Count != TotalStages
        ? "Recommendation unavailable: incomplete run." : "Recommendation unavailable: all modes fell back or lack valid source/interval data.");

    internal bool Advance(double now)
    {
        if (Index + 1 >= TotalStages) return false;
        Index++; RestartStage(now); return true;
    }

    internal void RestartStage(double now)
    {
        StartedAt = now; _seconds = _accepted = _optical = 0;
        _intervals = _over33 = _over50 = 0; _fallback = false; _fallbackReasons.Clear(); _p95.Clear(); _p99.Clear(); _ageP95.Clear(); _stageIntervals.Clear(); _stageAges.Clear(); _rawIntervalsComplete = _rawAgesComplete = true; _backends.Clear(); _metrics.Clear(); _sourceFrames = _producedFrames = 0; _gateSkips = 0;
    }
}

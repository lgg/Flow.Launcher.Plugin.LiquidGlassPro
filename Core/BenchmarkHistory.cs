using System.IO;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal static class BenchmarkHistory
{
    private const int Schema = 8;
    private const int MaxJsonBytes = 2 * 1024 * 1024;
    internal sealed record Session(int Version, DateTimeOffset SavedAt, string Context, bool Full,
        PixelRegion Window, PixelRegion StageWindow, PixelRegion MonitorBounds, double Dpi, bool Relocated,
        string Results, PerformanceBenchmark.Checkpoint State, PluginSettings? OriginalSettings = null, string Adapter = "");
    internal sealed record Recommendation(int Version, DateTimeOffset SavedAt, string Context, string Mode,
        bool Sources, bool Optics, string Description, string Adapter = "", int Width = 0, int Height = 0, double Dpi = 0, bool Key = false, string[]? Pair = null);
    internal static string ContextKey(PluginSettings settings, bool sources, bool optics = false, bool quick = false)
    {
        var normalized = settings.Copy();
        if (quick)
        {
            normalized.TraceDispatcherOperations = false;
            return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(normalized)));
        }
        if (optics) normalized.ExperimentalOptimizedOptics = false;
        else
        {
            normalized.DdaWait = normalized.DdaCompact = normalized.DdaDirect = false;
            normalized.DdaAutoCrop = normalized.DdaSinglePoll = normalized.DdaLowLatency = normalized.ExperimentalDirectRoi = false;
            normalized.ExperimentalCompositionPacing = normalized.ExperimentalAsyncOptical = false;
        }
        normalized.TraceDispatcherOperations = false;
        if (sources)
        {
            normalized.BackgroundSource = BackgroundSourceMode.Auto;
            normalized.ExperimentalWgcEvents = normalized.ExperimentalWgcModern = normalized.ExperimentalDuplicateOutput1 = false;
        }
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(normalized)));
    }
    private static bool ValidContext(string? value) => value != null && value.Length == 64 &&
        value.All(c => char.IsAsciiHexDigit(c));
    internal static Session? LoadSession(string root)
    {
        var s = ReadJson<Session>(root, "benchmark-session.json");
        if (s == null || s.Version != Schema || !ValidContext(s.Context) || s.Results == null ||
            s.Results.Length > 128 * 1024 || !double.IsFinite(s.Dpi) || s.Dpi < 0 || s.Dpi > 10 ||
            s.SavedAt == default || s.Adapter == null || s.Adapter.Length > 256 || PerformanceBenchmark.Restore(s.State, 0) == null ||
            (s.OriginalSettings != null && s.Context != ContextKey(s.OriginalSettings, s.State.Sources, s.State.Optics, s.State.Quick))) return null;
        return s;
    }
    internal static Session CreateSession(string context, bool full, PixelRegion window, PixelRegion stageWindow,
        PixelRegion monitorBounds, double dpi, bool relocated, string results, PerformanceBenchmark benchmark, PluginSettings? originalSettings = null, string adapter = "") =>
        new(Schema, DateTimeOffset.UtcNow, context, full, window, stageWindow, monitorBounds, dpi, relocated, results, benchmark.CaptureCheckpoint(), originalSettings?.Copy(), adapter);
    internal static bool SaveSession(string root, Session session) => WriteJson(root, "benchmark-session.json", session);
    internal static bool SaveSession(string root, string context, bool full, PixelRegion window, PixelRegion stageWindow,
        PixelRegion monitorBounds, double dpi, bool relocated, string results, PerformanceBenchmark benchmark) =>
        SaveSession(root, CreateSession(context, full, window, stageWindow, monitorBounds, dpi, relocated, results, benchmark));
    internal static bool ClearSession(string root)
    {
        try { File.Delete(Path.Combine(root, "benchmark-session.json")); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
    internal static Recommendation? LoadRecommendation(string root)
    {
        var s = ReadJson<Recommendation>(root, "benchmark-recommendation.json");
        if (s == null || s.Version != Schema || !ValidContext(s.Context) || s.SavedAt == default ||
            string.IsNullOrWhiteSpace(s.Description) || s.Description.Length > 8192 ||
            s.Adapter == null || s.Adapter.Length > 256 || s.Width < 0 || s.Height < 0 || !double.IsFinite(s.Dpi) || s.Dpi < 0 || s.Dpi > 10 || (s.Sources && s.Optics) || (s.Key && (!s.Sources || s.Optics)) ||
            (s.Pair != null && (!s.Key || !PerformanceBenchmark.ValidConfirmation(s.Pair) || s.Pair[0] != s.Mode)) ||
            !PerformanceBenchmark.RecommendationModes(s.Sources, s.Optics, s.Key).Any(x => x.Name == s.Mode)) return null;
        return s;
    }
    internal static PerformanceBenchmark.Choice ChoiceOf(Recommendation recommendation) =>
        new(PerformanceBenchmark.RecommendationModes(recommendation.Sources, recommendation.Optics, recommendation.Key)
            .Single(x => x.Name == recommendation.Mode), recommendation.Sources, recommendation.Description, recommendation.Key);
    internal static Recommendation CreateRecommendation(string context, PerformanceBenchmark.Choice choice, string adapter = "", int width = 0, int height = 0, double dpi = 0, string[]? pair = null) =>
        new(Schema, DateTimeOffset.UtcNow, context, choice.Mode.Name, choice.Sources, choice.Optics, choice.Description, adapter, width, height, dpi, choice.Key, pair);
    internal static void ClearRecommendation(string root)
    {
        try { File.Delete(Path.Combine(root, "benchmark-recommendation.json")); }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
    internal sealed record Rollback(PluginSettings Before, string AppliedContext);
    internal static Rollback? LoadRollback(string root)
    {
        var value = ReadJson<Rollback>(root, "benchmark-rollback.json");
        return value is { Before: not null } && ValidContext(value.AppliedContext) ? value : null;
    }
    internal static bool SaveRollback(string root, Rollback value) => WriteJson(root, "benchmark-rollback.json", value);
    internal static void ClearRollback(string root)
    {
        try { File.Delete(Path.Combine(root, "benchmark-rollback.json")); }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
    internal static bool SaveRecommendation(string root, Recommendation recommendation) =>
        WriteJson(root, "benchmark-recommendation.json", recommendation);
    private static T? ReadJson<T>(string root, string name) where T : class
    {
        try
        {
            using var stream = File.OpenRead(Path.Combine(root, name));
            if (stream.Length > MaxJsonBytes) return null;
            return JsonSerializer.Deserialize<T>(stream);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (JsonException) { return null; }
    }
    private static bool WriteJson<T>(string root, string name, T value)
    {
        string temporary = Path.Combine(root, name + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(value);
            if (data.Length > MaxJsonBytes) return false;
            Directory.CreateDirectory(root);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(data); stream.Flush(true); }
            File.Move(temporary, Path.Combine(root, name), true);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        finally
        {
            try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    internal sealed record Export(int Version, DateTimeOffset CompletedAt, string PluginVersion, string Profile,
        int Width, int Height, double Dpi, bool Relocated, string Recommendation, long QpcFrequency,
        PerformanceBenchmark.Measurement[] Stages, string? Diagnostics = null, int WarmupSeconds = 5, int MeasurementSeconds = 20, int PlannedStages = 0, string CompletionReason = "complete", string? WorkloadKey = null, string? Comparison = null);

    internal static string CompareAndRemember(string root, Export report)
    {
        string baseline = BaselineDrift(report);
        if (!Comparable(report))
            return baseline + Environment.NewLine + "Previous-run comparison unavailable: incomplete, relocated or missing workload identity.";
        // Profile comes from a fixed internal set; keep one last comparable report per profile.
        string name = "comparison-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(report.Profile))) + ".json";
        var previous = ReadJson<Export>(root, name);
        string comparison = Compare(report, previous);
        if (!WriteJson(root, name, report with { Comparison = null }))
            comparison += Environment.NewLine + "Could not retain comparison history.";
        return baseline + Environment.NewLine + comparison;
    }

    private static bool Comparable(Export r) => r.CompletionReason == "complete" && !r.Relocated &&
        !string.IsNullOrWhiteSpace(r.WorkloadKey) && r.Stages is { Length: > 0 } &&
        r.Stages.Length == r.PlannedStages;

    private static bool Usable(PerformanceBenchmark.Measurement? m) => m != null && !m.Fallback &&
        double.IsFinite(m.Seconds) && m.Seconds > 0 && m.Intervals > 0 && m.Windows is { Length: > 0 } &&
        m.Windows.All(w => w != null && w.Valid) &&
        double.IsFinite(m.UniqueRate) && double.IsFinite(m.P95) && m.UniqueRate > 0 && m.P95 > 0;

    private static string Delta(double current, double previous) =>
        previous > 0 && double.IsFinite(current) && double.IsFinite(previous)
            ? ((current / previous - 1) * 100).ToString("+0.0;-0.0;0.0", System.Globalization.CultureInfo.InvariantCulture) + "%"
            : "n/a";

    internal static string BaselineDrift(Export report)
    {
        var first = report.Stages?.FirstOrDefault(s => s?.Mode.Name == "baseline");
        var last = report.Stages?.LastOrDefault(s => s?.Mode.Name == "baseline-repeat");
        if (last == null) return "Baseline drift: no repeated baseline.";
        if (!Usable(first) || !Usable(last) || first!.Actual != last.Actual || first.StagePercentiles != last.StagePercentiles)
            return "Baseline drift: unavailable (fallback or incompatible samples).";
        return $"Baseline drift (last vs first): distinct sources {Delta(last.UniqueRate, first.UniqueRate)}, P95 {Delta(last.P95, first.P95)}. Inspect large drift before interpreting rankings.";
    }

    internal static string Compare(Export current, Export? previous)
    {
        if (previous == null || !Comparable(current) || !Comparable(previous) ||
            current.Profile != previous.Profile || current.WorkloadKey != previous.WorkloadKey ||
            current.Width != previous.Width || current.Height != previous.Height || current.Dpi != previous.Dpi ||
            current.WarmupSeconds != previous.WarmupSeconds || current.MeasurementSeconds != previous.MeasurementSeconds ||
            current.PlannedStages != previous.PlannedStages)
            return "Previous-run comparison unavailable: no compatible complete report. Keep background workload equivalent.";
        var lines = new List<string> { $"Previous-run comparison vs {previous.PluginVersion} ({previous.CompletedAt:O}); same recorded context, not proof of identical background workload. Positive P95 means slower." };
        for (int i = 0; i < current.Stages.Length; i++)
        {
            var a = current.Stages[i]; var b = previous.Stages[i];
            if (!Usable(a) || !Usable(b) || a.Mode != b.Mode || a.Actual != b.Actual || a.StagePercentiles != b.StagePercentiles)
                continue;
            static double Cpu(PerformanceBenchmark.Measurement m) => m.Windows!.All(w => w.ProcessCpuMs.HasValue)
                ? m.Windows.Sum(w => w.ProcessCpuMs!.Value) / (1000 * m.Seconds) : double.NaN;
            lines.Add($"{a.Mode.Name}: distinct sources {Delta(a.UniqueRate, b.UniqueRate)}, P95 {Delta(a.P95, b.P95)}, P99 {Delta(a.P99, b.P99)}, CPU {Delta(Cpu(a), Cpu(b))}");
        }
        if (lines.Count == 1) lines.Add("No valid matching stages.");
        return string.Join(Environment.NewLine, lines);
    }

    internal static bool SaveExport(string root, Export report)
    {
        static string Csv(string? value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";
        static string N(double? value) => value?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "";
        var rows = new StringBuilder("stage,requested_mode,actual_backend,seconds,wpf_submissions_per_second,distinct_source_submissions_per_second,accepted_per_second,source_frames,produced_frames,interval_count,p50_ms,p95_ms,p99_ms,over33,over50,source_age_p95_ms,gate_skips,fallback,stage_percentiles,stage_age_percentile,optical_submissions,repeated_source_submissions,mailbox_drops,crop_copies,crop_bytes,shared_copies,shared_bytes,dda_capture_copies,dda_capture_bytes,wgc_arrivals,wgc_frames,wgc_copies,wgc_bytes,process_cpu_ms,peak_process_working_set_bytes,peak_process_private_bytes,peak_process_gpu_local_bytes,peak_process_gpu_nonlocal_bytes,displayed_fps,ui_queue_max_ms,ui_callback_max_ms,wpf_deferrals,preflight_skips,async_presented,roi_frames,presentation_wait_max_ms,ui_geometry_max_ms,ui_drain_max_ms,ui_render_max_ms,ui_sample_max_ms,slow_native_operation,slow_native_ms,async_status,fallback_reasons\n");
        for (int i = 0; i < report.Stages.Length; i++)
        {
            var s = report.Stages[i];
            rows.AppendLine(string.Join(",", new[] { N(i+1), Csv(s.Mode.Name), Csv(s.Actual), N(s.Seconds), N(s.Optical), N(s.UniqueRate),
                N(s.Accepted), N(s.SourceFrames), N(s.ProducedFrames), N(s.Intervals), N(s.P50), N(s.P95), N(s.P99),
                N(s.Over33), N(s.Over50), N(s.AgeP95), N(s.GateSkips), s.Fallback ? "true" : "false",
                s.StagePercentiles ? "true" : "false", s.StageAgePercentile ? "true" : "false",
                N(s.Windows?.Sum(w => (double)w.OpticalSubmissions)), N(s.Windows?.Sum(w => (double)w.RepeatedSources)),
                N(s.Windows?.Sum(w => (double)w.MailboxDrops)), N(s.Windows?.Sum(w => (double)w.CropCopies)), N(s.Windows?.Sum(w => (double)w.CropBytes)),
                N(s.Windows?.Sum(w => (double)w.SharedCopies)), N(s.Windows?.Sum(w => (double)w.SharedBytes)),
                N(s.Windows?.Sum(w => (double)w.CaptureCopies)), N(s.Windows?.Sum(w => (double)w.CaptureBytes)),
                N(s.Windows?.Sum(w => (double)w.WgcArrivals)), N(s.Windows?.Sum(w => (double)w.WgcFrames)),
                N(s.Windows?.Sum(w => (double)w.WgcCopies)), N(s.Windows?.Sum(w => (double)w.WgcBytes)),
                N(s.Windows is { Length: > 0 } ws && ws.All(w => w.ProcessCpuMs.HasValue) ? ws.Sum(w => w.ProcessCpuMs) : null),
                N(s.Windows is { Length: > 0 } wm ? wm.Max(w => w.ProcessWorkingSetBytes) : null),
                N(s.Windows is { Length: > 0 } wp ? wp.Max(w => w.ProcessPrivateBytes) : null),
                N(s.Windows is { Length: > 0 } gl ? gl.Max(w => w.ProcessGpuLocalBytes) : null),
                N(s.Windows is { Length: > 0 } gn ? gn.Max(w => w.ProcessGpuNonLocalBytes) : null), "",
                N(s.Windows is { Length: > 0 } qu ? qu.Max(w => w.QueueMaxMs) : null),
                N(s.Windows is { Length: > 0 } cb ? cb.Max(w => w.CallbackMaxMs) : null),
                N(s.Windows?.Sum(w => (double)w.PresentationDeferrals)), N(s.Windows?.Sum(w => (double)w.PreflightSkips)),
                N(s.Windows?.Sum(w => (double)w.AsyncPresented)), N(s.Windows?.Sum(w => (double)w.DirectRoiFrames)),
                N(s.Windows is { Length: > 0 } pw ? pw.Max(w => w.PresentationWaitMaxMs) : null),
                N(s.Windows is { Length: > 0 } geo ? geo.Max(w => w.UiGeometryMaxMs) : null),
                N(s.Windows is { Length: > 0 } drain ? drain.Max(w => w.UiDrainMaxMs) : null),
                N(s.Windows is { Length: > 0 } render ? render.Max(w => w.UiRenderMaxMs) : null),
                N(s.Windows is { Length: > 0 } sample ? sample.Max(w => w.UiSampleMaxMs) : null),
                Csv(s.Windows?.OrderByDescending(w => w.SlowNativeMs ?? 0).FirstOrDefault()?.SlowNativeOperation),
                N(s.Windows is { Length: > 0 } native ? native.Max(w => w.SlowNativeMs) : null),
                Csv(s.Windows?.LastOrDefault(w => !string.IsNullOrEmpty(w.AsyncStatus))?.AsyncStatus),
                Csv(string.Join("; ", s.FallbackReasons ?? Array.Empty<string>())) }));
        }
        bool json = WriteJson(root, "last-benchmark.json", report);
        bool csv = SaveText(root, "last-benchmark.csv", rows.ToString());
        return json && csv;
    }

    internal static string Load(string root)
    {
        try
        {
            string path = Path.Combine(root, "last-benchmark.txt");
            if (!File.Exists(path) || new FileInfo(path).Length > 128 * 1024) return "No completed benchmark.";
            return File.ReadAllText(path, Encoding.UTF8);
        }
        catch (IOException) { return "No readable completed benchmark."; }
        catch (UnauthorizedAccessException) { return "No readable completed benchmark."; }
    }

    internal static bool Save(string root, string report) => SaveText(root, "last-benchmark.txt", report);

    private static bool SaveText(string root, string name, string report)
    {
        string temporary = Path.Combine(root, name + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(temporary, report, Encoding.UTF8);
            File.Move(temporary, Path.Combine(root, name), true);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        finally
        {
            try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}


// Single writer and one replaceable pending snapshot. A stop supersedes all
// queued snapshots; an in-flight write completes before the delete executes.
internal sealed class BenchmarkCheckpointWriter
{
    private readonly string _root;
    private readonly Action<string> _onError;
    private readonly object _gate = new();
    private BenchmarkHistory.Session? _pending;
    private bool _dirty, _running;
    private Task _worker = Task.CompletedTask;
    internal BenchmarkCheckpointWriter(string root, Action<string> onError)
    { _root = root; _onError = onError; }

    internal void Publish(BenchmarkHistory.Session? session)
    {
        lock (_gate)
        {
            _pending = session; _dirty = true;
            if (_running) return;
            _running = true;
            _worker = Task.Run(Drain);
        }
    }

    private void Drain()
    {
        while (true)
        {
            BenchmarkHistory.Session? session;
            lock (_gate)
            {
                if (!_dirty) { _running = false; return; }
                session = _pending; _pending = null; _dirty = false;
            }
            try
            {
                bool ok = session == null ? BenchmarkHistory.ClearSession(_root) : BenchmarkHistory.SaveSession(_root, session);
                if (!ok) _onError("Session checkpoint storage unavailable.");
            }
            catch (Exception ex) { _onError("Session checkpoint write failed: " + ex.GetType().Name); }
        }
    }

    // Only tests and shutdown may wait. Never invoked while measuring a frame.
    internal bool Flush(TimeSpan timeout)
    {
        Task worker;
        lock (_gate) worker = _worker;
        try { return worker.Wait(timeout); }
        catch (AggregateException) { return false; }
    }
}

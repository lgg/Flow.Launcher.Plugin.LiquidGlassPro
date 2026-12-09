using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using Flow.Launcher.Plugin.LiquidGlassPro.Core;
using Flow.Launcher.Plugin.LiquidGlassPro.UI;

namespace Flow.Launcher.Plugin.LiquidGlassPro;

public class Main : IPlugin, ISettingProvider, IDisposable
{
    private const string IconPath = "Images\\icon.png";

    private PluginInitContext? _context;
    private PluginSettings _settings = new();
    private GlassController? _controller;
    private bool _disposed;
    private DiagnosticJournal? _journal;

    public void Init(PluginInitContext context)
    {
        _journal = new DiagnosticJournal();
        _journal.Write("START", $"Liquid Glass Pro {typeof(Main).Assembly.GetName().Version}; OS {Environment.OSVersion.Version}; process {Environment.ProcessId}; architecture {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; CPU threads {Environment.ProcessorCount}");
        _context = context;
        try
        {
            _settings = context.API.LoadSettingJsonStorage<PluginSettings>() ?? new PluginSettings();
            _controller = new GlassController(context.API, _settings, _journal);
        }
        catch (Exception ex)
        {
            _journal.Write("INIT", $"Initialization failed: {ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}");
            _journal.Dispose();
            throw;
        }

        context.API.VisibilityChanged += OnVisibilityChanged;

        Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
        {
            _journal?.Write("INIT", $"Dispatcher initialization; enabled={_settings.Enabled}; autoTheme={_settings.AutoSyncTheme}");
            try
            {
                if (_settings.Enabled)
                {
                    if (_settings.AutoSyncTheme)
                    {
                        _journal?.Write("INIT", "Applying configured theme.");
                        ThemeSyncService.ApplyThemeIfNeeded(context.API, _settings);
                    }
                    _controller?.Attach();
                    _journal?.Write("INIT", $"Attach completed; attached={_controller?.IsAttached}");
                }
            }
            catch (Exception ex)
            {
                _journal?.Write("INIT", $"Dispatcher initialization failed: {ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}");
                throw;
            }
        }));
    }

    private void OnVisibilityChanged(object? sender, VisibilityChangedEventArgs args)
    {
        _journal?.Write("HOST", $"VisibilityChanged={args.IsVisible}");
        _controller?.OnMainWindowVisibilityChanged(args.IsVisible);
    }

    public List<Result> Query(Query query)
    {
        var route = CommandRoute.Parse(query.Search);
        string term = route.Term;
        var basic = new List<Result>();
        var settings = new List<Result>();
        var tests = new List<Result>();
        var results = tests;

        AddResult(results, term,
            title: "Rendering diagnostics",
            subtitle: "Inspect active renderer, capture exclusion, Windows fallback, GPU, monitor and FPS; copy report",
            keywords: "diagnostics diag status debug report",
            score: 150,
            action: () => { ShowDiagnostics(); return false; });

        AddResult(tests, term, "Last completed benchmark", "View the last complete report, even after starting another run",
            "last history benchmark report", 145, () => { ShowDiagnostics(lastBenchmarkOnly: true); return false; });
        AddResult(tests, term, "Pause performance benchmark", "Keep completed stages and measured progress", "benchmark pause", 142,
            () => { _controller?.RequestBenchmarkPause(); return false; });
        AddResult(tests, term, "Resume performance benchmark", "Continue the existing profile after warmup", "benchmark resume", 141,
            () => { _controller?.RequestBenchmarkResume(BenchmarkQuery(query)); return false; });
        AddResult(tests, term, "Stop performance benchmark", "Discard unfinished run and restore original settings", "benchmark stop", 140,
            () => { _controller?.StopBenchmark(); return false; });
        bool testScope = route.Scope is CommandScope.Test or CommandScope.Legacy;
        if (testScope && term == "benchmark ranking")
        {
            var rankingResults = new List<Result>();
            AddResult(rankingResults, "", "View configuration ranking", "Eligible Key configurations and measured performance", "", 160,
                () => { ShowDiagnostics(lastBenchmarkOnly: true, rankingOnly: true); return false; });
            return rankingResults;
        }
        if (testScope && (term is "benchmark restore" or "benchmark confirm"))
        {
            var actions = new List<Result>();
            AddBenchmarkFollowups(actions, query);
            var matching = actions.Where(r => r.Title.StartsWith(term == "benchmark restore" ? "Restore" : "Confirm", StringComparison.Ordinal)).ToList();
            if (matching.Count == 0)
                AddResult(matching, "", term == "benchmark restore" ? "No compatible rollback" : "No compatible confirmation pair",
                    "Finish a Key benchmark with compatible settings first; rollback requires a previously applied recommendation.", "", 160, () => false);
            return matching;
        }
        if (testScope && (term is "benchmark apply" or "apply"))
        {
            var applyResults = new List<Result>();
            AddRecommendation(applyResults, query);
            if (applyResults.Count == 0) AddResult(applyResults, "", "No applicable recommendation", "Complete a comparable benchmark first", "", 160, () => false);
            return applyResults;
        }
        if (route.Scope == CommandScope.Test && term.Length == 0) { AddRecommendation(tests, query); AddBenchmarkFollowups(tests, query); }
        if (testScope && term == "benchmark running") return BenchmarkMeasurementResults(query);
        if (testScope && (term is "benchmark key" or "benchmark smoke"))
            return BenchmarkResults(query, false, 1, quick: true, screening: term == "benchmark key" ? "key" : "smoke");
        if (testScope && term == "benchmark deep")
            return BenchmarkResults(query, false, 3);
        if (testScope && (term is "benchmark quick" or "benchmark quick compact" or "benchmark quick full"))
            return BenchmarkResults(query, term == "benchmark quick full", 1, quick: true);
        if (testScope && (term is "benchmark optics" or "benchmark optics repeat"))
            return BenchmarkResults(query, false, term.EndsWith("repeat") ? 2 : 1, optics: true);
        if (testScope && (term is "benchmark sources" or "benchmark sources repeat"))
            return BenchmarkResults(query, false, term.EndsWith("repeat") ? 2 : 1, sources: true);
        if (testScope && TryBenchmarkVariant(term, out bool full, out int cycles))
            return BenchmarkResults(query, full, cycles);
        AddResult(tests, term, "Key benchmark", "12 modes · 2m24s nominal · recommended screening", "benchmark key", 170,
            () => { StartBenchmark(query, false, 1, quick: true, screening: "key"); return false; });
        AddResult(tests, term, "Smoke benchmark", "4 modes · 40s nominal · regression smoke check", "benchmark smoke", 168,
            () => { StartBenchmark(query, false, 1, quick: true, screening: "smoke"); return false; });
        AddResult(tests, term, "Deep render benchmark", "33 stages · three alternating cycles · 13m45s nominal", "benchmark deep", 153,
            () => { StartBenchmark(query, false, 3); return false; });
        AddResult(tests, term, "Quick combined benchmark", "23 modes, one pass, 5m22s nominal; compact window", "benchmark quick compact", 165,
            () => { StartBenchmark(query, false, 1, quick: true); return false; });
        AddResult(tests, term, "Quick combined benchmark — full window", "Optional larger launcher workload", "benchmark quick full", 164,
            () => { StartBenchmark(query, true, 1, quick: true); return false; });
        AddResult(tests, term, "Performance benchmark", "Eleven modes, compact window; explicit start, Esc pauses",
            "benchmark bench", 160, () => { StartBenchmark(query, false, 1); return false; });
        AddResult(tests, term, "Performance benchmark — full window", "Seven visible rows; record actual window size",
            "benchmark full", 159, () => { StartBenchmark(query, true, 1); return false; });
        AddResult(tests, term, "Performance benchmark — repeat", "Two cycles in opposite order",
            "benchmark repeat", 158, () => { StartBenchmark(query, false, 2); return false; });
        AddResult(tests, term, "Optics benchmark", "Original vs Optimized, identical appearance and capture settings", "benchmark optics", 154,
            () => { StartBenchmark(query, false, 1, optics: true); return false; });
        AddResult(tests, term, "Capture source benchmark", "Eight modes: Auto/DuplicateOutput1, WGC window/monitor polling, events and Windows 11 options", "benchmark sources", 156,
            () => { StartBenchmark(query, false, 1, sources: true); return false; });
        AddResult(tests, term, "Capture source benchmark — repeat", "Two reversed-order source cycles", "benchmark sources repeat", 155,
            () => { StartBenchmark(query, false, 2, sources: true); return false; });
        AddResult(tests, term, "Performance benchmark — full window, repeat", "Two cycles with a larger launcher",
            "benchmark full repeat", 157, () => { StartBenchmark(query, true, 2); return false; });
        if (testScope && term == "benchmark stop") return tests.Where(result => result.Title == "Stop performance benchmark").ToList();
        if (testScope && term == "benchmark pause") return tests.Where(result => result.Title == "Pause performance benchmark").ToList();
        if (testScope && term == "benchmark resume") return tests.Where(result => result.Title == "Resume performance benchmark").ToList();
        if (testScope && term == "last") return tests.Where(result => result.Title == "Last completed benchmark").ToList();

        results = basic;
        AddResult(results, term,
            title: "Retry renderer",
            subtitle: "Reinitialize GPU and retry capture exclusion / native fallback",
            keywords: "retry repair renderer",
            score: 110,
            action: () => { _controller?.RetryRenderer(); return false; });

        AddResult(results, term,
            title: "Refresh background now",
            subtitle: "Capture a fresh backdrop without restarting Flow Launcher",
            keywords: "refresh background recapture snapshot",
            score: 125,
            action: () => { _controller?.RefreshBackground(); return false; });

        results = settings;
        AddToggle(results, query, term, "live", "Background auto-refresh",
            "Compose underlying windows at up to 60 FPS", "automatic snapshot auto-refresh", 115,
            () => _settings.LiveWindowBackgroundRefresh, value => _settings.LiveWindowBackgroundRefresh = value);
        AddToggle(results, query, term, "dda", "Experimental DXGI exclusion",
            "Verify the launcher is absent from DXGI capture; otherwise keep WGC", "dxgi borderless capture", 124,
            () => _settings.ExperimentalDdaExclusion, value => _settings.ExperimentalDdaExclusion = value);
        AddToggle(results, query, term, "ddascope", "DXGI adapter-wide trial",
            "Cold-start compatible outputs; OFF = strict per-display checks", "cold-start monitor scope", 123,
            () => _settings.DdaAdapterWideTrial, value => _settings.DdaAdapterWideTrial = value);
        AddToggle(results, query, term, "ddafast", "DXGI low-latency path",
            "Master switch for bounded wait, settled crop and direct sampling; use individual commands for mixed modes", "latency capture", 124,
            () => _settings.AllDdaOptimizations, value => _settings.SetDdaOptimizations(value));
        AddToggle(results, query, term, "ddawait", "DXGI bounded frame wait",
            "Experimental wait up to 2 ms; OFF uses nonblocking capture", "frame wait", 125,
            () => _settings.DdaWait, value => _settings.DdaWait = value);
        AddToggle(results, query, term, "ddacrop", "DXGI compact settled crop",
            "Reduce capture area after movement stops", "compact region", 125,
            () => _settings.DdaCompact, value => _settings.DdaCompact = value);
        AddToggle(results, query, term, "ddaautocrop", "Automatic compact capture",
            "Opt-in: use compact region when settled area is at least 25% smaller", "adaptive crop", 125,
            () => _settings.DdaAutoCrop, value => _settings.DdaAutoCrop = value);
        AddToggle(results, query, term, "wgcevents", "WGC frame-arrival scheduling",
            "Experimental coalesced frame notifications; bounded geometry watchdog", "event-driven capture", 125,
            () => _settings.ExperimentalWgcEvents, value => _settings.ExperimentalWgcEvents = value);
        AddToggle(results, query, term, "wgcmodern", "Windows 11 WGC options",
            "Opt-in ReportOnly metadata and minimum update interval; runtime capability checks", "capture dirty regions", 125,
            () => _settings.ExperimentalWgcModern, value => _settings.ExperimentalWgcModern = value);
        AddToggle(results, query, term, "duplicateoutput1", "DXGI DuplicateOutput1",
            "Experimental BGRA8 path; requires API-specific exclusion proof; legacy fallback", "dxgi 1.5", 125,
            () => _settings.ExperimentalDuplicateOutput1, value => _settings.ExperimentalDuplicateOutput1 = value);
        AddToggle(results, query, term, "ddasinglepoll", "DXGI single poll per frame",
            "Skip intermediate empty-poll retries; compare capture freshness and contention", "single poll capture", 125,
            () => _settings.DdaSinglePoll, value => _settings.DdaSinglePoll = value);
        AddToggle(results, query, term, "ddaroi", "Direct DXGI ROI (experimental)",
            "One capture copy for settled compact single-output regions; otherwise use compositor", "region capture", 125,
            () => _settings.ExperimentalDirectRoi, value => _settings.ExperimentalDirectRoi = value);
        AddToggle(results, query, term, "ddadirect", "Direct GPU snapshot sampling",
            "Skip intermediate crop copy; reuse SRV", "direct texture", 125,
            () => _settings.DdaDirect, value => _settings.DdaDirect = value);
        AddToggle(results, query, term, "asyncgpu", "Async optical GPU trial",
            "Dedicated GPU command worker with bounded private frame slots; experimental", "optical worker", 125,
            () => _settings.ExperimentalAsyncOptical, value => _settings.ExperimentalAsyncOptical = value);
        AddToggle(results, query, term, "optimizedoptics", "Optimized optics (experimental)",
            "Separate shader variant; Original remains default", "optics shader", 125,
            () => _settings.ExperimentalOptimizedOptics, value => _settings.ExperimentalOptimizedOptics = value);
        AddToggle(results, query, term, "compclock", "Compositor-aligned clock",
            "Independent timer with late-tick compositor assistance", "compositor", 125,
            () => _settings.ExperimentalCompositionPacing, value => _settings.ExperimentalCompositionPacing = value);
        AddToggle(results, query, term, "uiprof", "Dispatcher operation profiler",
            "Record long UI operations by priority and duration; use for diagnostics", "dispatcher profiling", 125,
            () => _settings.TraceDispatcherOperations, value => _settings.TraceDispatcherOperations = value);
        AddToggle(basic, query, term, "toggle", "Liquid Glass",
            "Enable or pause the plugin", "enable disable on off", 120,
            () => _settings.Enabled, value => _settings.Enabled = value, syncTheme: true);

        AddResult(results, term, "Apply balanced DXGI profile", "Crop + direct + single poll + optimized optics; appearance and FPS settings unchanged", "balanced performance", 127,
            () => { RunSettingCommand(query, CommandRoute.Parse(query.Search).SettingCommand("balanced"), () => _settings.ApplyBalancedDxgi(), () => "Balanced DXGI"); return false; });
        AddSource(results, query, term, "auto", BackgroundSourceMode.Auto, "Automatic / native or verified DXGI (recommended)");
        AddSource(results, query, term, "wgc", BackgroundSourceMode.WindowGraphicsCapture, "WGC background windows");
        AddSource(results, query, term, "wgc-monitor", BackgroundSourceMode.MonitorGraphicsCapture,
            "WGC monitor (requires confirmed Windows capture exclusion; otherwise WGC windows)");

        AddResult(results, term,
            title: "Preset: Regular Dark (Apple Liquid Glass)",
            subtitle: "Calibrated Apple Tahoe frosted glass, Snell bezel refraction, crisp hairlines",
            keywords: "preset regular crystal dark apple tahoe",
            score: 105,
            action: () => ApplyPreset(GlassPreset.CrystalDark));

        AddResult(results, term,
            title: "Preset: Clear Dark (Crystal)",
            subtitle: "Low-blur crystal refraction with pronounced optical rim",
            keywords: "preset clear crystal blur dark",
            score: 100,
            action: () => ApplyPreset(GlassPreset.FrostedObsidian));

        AddResult(results, term,
            title: "Preset: Regular Light (Arctic Frost)",
            subtitle: "Bright translucent frost glass with crisp dark typography",
            keywords: "preset arctic frost light white regular",
            score: 95,
            action: () => ApplyPreset(GlassPreset.ArcticFrost));

        AddResult(results, term,
            title: "Preset: Prism Edge (Hero)",
            subtitle: "Exaggerated BK7 Cauchy edge dispersion & deep convex bezel lens",
            keywords: "preset prism edge dispersion rainbow hero",
            score: 90,
            action: () => ApplyPreset(GlassPreset.PrismEdge));

        AddResult(results, term,
            title: "Preset: Eco (15 FPS)",
            subtitle: "Lower refresh rate, static highlights and lighter blur",
            keywords: "preset eco battery performance low power",
            score: 89,
            action: () => ApplyPreset(GlassPreset.Eco));

        AddResult(results, term,
            title: $"Mirror Light Sweep: {_settings.MirrorSweep}",
            subtitle: "Cycle sweeping mirror beam (Continuous → Once on Open → Off)",
            keywords: "mirror sweep shine beam gloss animation",
            score: 88,
            action: () =>
            {
                RunSettingCommand(query, CommandRoute.Parse(query.Search).SettingCommand("mirror"), () => _settings.MirrorSweep = _settings.MirrorSweep switch
                {
                    MirrorSweepMode.Continuous => MirrorSweepMode.OnOpen,
                    MirrorSweepMode.OnOpen => MirrorSweepMode.Off,
                    _ => MirrorSweepMode.Continuous
                }, () => _settings.MirrorSweep.ToString());
                return false;
            });

        AddResult(results, term,
            title: _settings.StyleMode == GlassStyleMode.DarkGlass ? "Switch to Light Frost Theme" : "Switch to Dark Glass Theme",
            subtitle: "Syncs Flow Launcher theme typography & selection pills with glass mode",
            keywords: "mode theme dark light switch",
            score: 85,
            action: () =>
            {
                _settings.StyleMode = _settings.StyleMode == GlassStyleMode.DarkGlass
                    ? GlassStyleMode.LightFrost
                    : GlassStyleMode.DarkGlass;
                _settings.Preset = GlassPreset.Custom;
                ApplySettings(syncTheme: true);
                return false;
            });

        AddToggle(results, query, term, "adaptive", "Adaptive Contrast Protection",
            "Automatically deepens glass tint over bright/dark windows for readability", "contrast readability", 80,
            () => _settings.AdaptiveContrast, value => _settings.AdaptiveContrast = value);

        AddResult(basic, term,
            title: "Sync Theme & Re-attach Liquid Glass",
            subtitle: "Regenerates Liquid Glass Pro.xaml and refreshes backdrop shader",
            keywords: "sync reload refresh repair fix",
            score: 75,
            action: () =>
            {
                ApplySettings(syncTheme: true);
                return false;
            });

        AddResult(results, term,
            title: "Open Liquid Glass Pro Settings",
            subtitle: "Adjust blur, refraction, dispersion, corner radius, and FPS",
            keywords: "open settings config tune sliders",
            score: 170,
            action: () =>
            {
                _context?.API.OpenSettingDialog();
                return true;
            });

        if (route.Scope is CommandScope.Root or CommandScope.Legacy)
        {
            AddResult(basic, term, "Settings", "Capture, performance, presets, theme and appearance", "settings config", 160,
                () => { RefreshQuery(query, "settings"); return false; });
            AddResult(basic, term, "Tests & diagnostics", "Benchmark, diagnostics and last results", "test", 155,
                () => { RefreshQuery(query, "test"); return false; });
        }
        if (route.Scope == CommandScope.Root) return basic;
        if (route.Scope == CommandScope.Test) return tests;
        results = route.Scope == CommandScope.Settings ? settings : basic.Concat(settings).Concat(tests).ToList();
        string[] exactCommands = { "live", "dda", "ddascope", "ddafast", "ddawait", "ddacrop", "ddaautocrop", "ddasinglepoll", "wgcevents", "wgcmodern", "duplicateoutput1", "ddaroi", "ddadirect", "asyncgpu", "optimizedoptics", "compclock", "uiprof", "toggle", "adaptive" };
        if (exactCommands.Any(command => ToggleCommand.TryParse(term, command, out _)))
        {
            string key = term.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            return results.Where(result => result.SubTitle.EndsWith($"| {key} on/off", StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (term == "source" || term.StartsWith("source ", StringComparison.OrdinalIgnoreCase))
            return results.Where(result => result.SubTitle.StartsWith("Capture source | lg settings source ", StringComparison.Ordinal)).ToList();
        return results;
    }

    private static bool TryBenchmarkVariant(string term, out bool full, out int cycles)
    {
        full = term is "benchmark full" or "benchmark full repeat";
        cycles = term is "benchmark repeat" or "benchmark full repeat" ? 2 : 1;
        return term is "benchmark" or "bench" or "benchmark full" or "benchmark repeat" or "benchmark full repeat";
    }

    private static string BenchmarkQuery(Query query) =>
        (string.IsNullOrWhiteSpace(query.ActionKeyword) ? "lg" : query.ActionKeyword) + " test benchmark running";

    private void StartBenchmark(Query query, bool full, int cycles, bool sources = false, bool optics = false, bool quick = false, bool replaceExisting = false, string? screening = null) =>
        _controller?.StartBenchmark(BenchmarkQuery(query), cycles, full, sources, optics, quick, replaceExisting, screening);

    private List<Result> BenchmarkMeasurementResults(Query query)
    {
        var results = new List<Result>();
        if (_controller?.HasBenchmark != true)
        {
            AddRecommendation(results, query);
            AddBenchmarkFollowups(results, query);
            AddResult(results, "", "View benchmark report", "Completed results; use lg test benchmark to select a new profile", "", 160, () => { ShowDiagnostics(lastBenchmarkOnly: true); return false; });
            return results;
        }
        int rows = _controller.BenchmarkFull ? 7 : 1;
        bool paused = _controller.BenchmarkPaused;
        for (int i = 0; i < rows; i++)
        {
            if (i == 0 && paused)
                AddResult(results, "", "Resume benchmark", "Continue the current stage after warmup · Enter to resume", "", 160,
                    () => { _controller.RequestBenchmarkResume(BenchmarkQuery(query)); return false; });
            else
                AddResult(results, "", i == 0 ? "Benchmark measurement" : $"Measurement row {i + 1}",
                    "Keep the launcher stationary · Esc pauses", "", 160 - i, () => false);
        }
        return results;
    }

    private List<Result> BenchmarkResults(Query query, bool full, int cycles, bool sources = false, bool optics = false, bool quick = false, string? screening = null)
    {
        string profile = screening ?? "quick";
        string timing = profile switch { "key" => "12 modes · 2m24s nominal", "smoke" => "4 modes · 40s nominal", _ => "23 modes · 5m22s nominal" };
        var results = new List<Result>();
        AddRecommendation(results, query);
        AddResult(results, "", "View benchmark report", "Read the last completed results", "", 150, () => { ShowDiagnostics(lastBenchmarkOnly: true); return false; });
        if (_controller?.HasBenchmark == true)
        {
            if (quick)
                AddResult(results, "", "Discard unfinished run and start new " + (full ? "full" : "compact") + " " + profile + " benchmark",
                    "Explicitly replace the saved session · completed reports retained", "", 205,
                    () => { StartBenchmark(query, full, 1, quick: true, replaceExisting: true, screening: screening); return false; });
            AddResult(results, "", "Resume benchmark", "Continue unfinished session after warmup", "", 210,
                () => { _controller.RequestBenchmarkResume(BenchmarkQuery(query)); return false; });
            AddResult(results, "", "Pause benchmark", "Restore original rendering options and save progress", "", 145,
                () => { _controller.RequestBenchmarkPause(); return false; });
            AddResult(results, "", "Stop benchmark", "Discard unfinished session; completed report is retained", "", 140,
                () => { _controller.StopBenchmark(); return false; });
        }
        else
        {
            AddResult(results, "", "Start new " + (quick ? profile + " benchmark" : optics ? "optics benchmark" : sources ? "source benchmark" : "performance benchmark") + (full ? " — full window" : ""),
                quick ? timing + " · keep stationary · Esc pauses" : $"{cycles} cycle(s) · keep stationary · Esc pauses", "", 210, () => { StartBenchmark(query, full, cycles, sources, optics, quick, screening: screening); return false; });
        }
        return results;
    }

    private void AddRecommendation(List<Result> results, Query query)
    {
        if (_controller?.BenchmarkChoice is not { } choice || !_controller.CanApplyBenchmarkChoice(choice, _settings)) return;
        AddResult(results, "", $"Apply recommended configuration: {choice.Mode.Name}",
            "Save measured capture and rendering options · " + _controller.RecommendationProvenance, "", 200, () =>
            {
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_disposed || _controller?.TryApplyBenchmarkChoice(choice, _settings) != true) return;
                    ApplySettings(syncTheme: false);
                    RefreshQuery(query, "test benchmark running");
                }));
                return false;
            });
    }

    private void AddBenchmarkFollowups(List<Result> results, Query query)
    {
        AddResult(results, "", "View configuration ranking", "Compare eligible Key modes", "", 155,
            () => { ShowDiagnostics(lastBenchmarkOnly: true, rankingOnly: true); return false; });
        if (_controller?.ConfirmationPair(_settings) is { } pair && _controller.HasBenchmark == false)
            AddResult(results, "", "Confirm top two configurations", $"{pair[0]} vs {pair[1]} · ABBA, 48s nominal", "", 190, () =>
            {
                _controller?.StartBenchmark(BenchmarkQuery(query), quick: true, screening: "confirm", confirmation: pair);
                return false;
            });
        if (_controller?.CanRestoreBenchmarkSettings(_settings) == true && !_controller.HasBenchmark)
            AddResult(results, "", "Restore previous configuration", "Undo the last applied benchmark recommendation", "", 180, () =>
            {
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_disposed || _controller?.TryRestoreBenchmarkSettings(_settings) != true) return;
                    ApplySettings(syncTheme: false);
                    RefreshQuery(query, "test benchmark running");
                }));
                return false;
            });
    }

    private void ShowDiagnostics(bool lastBenchmarkOnly = false, bool rankingOnly = false)
    {
        Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
        {
            _journal?.Write("REPORT", "Diagnostics snapshot requested.");
            string report = rankingOnly ? _controller?.LastRanking ?? "No ranking." : lastBenchmarkOnly
                ? _controller?.LastCompletedBenchmark ?? "No completed benchmark."
                : (_controller?.GetDiagnostics() ?? "Renderer is not initialized.") + Environment.NewLine + Environment.NewLine + (_journal?.Snapshot() ?? "Journal unavailable.");
            var dialog = new DiagnosticsWindow(report, _settings.StyleMode == GlassStyleMode.DarkGlass);
            dialog.Show();
            dialog.Activate();
        }));
    }

    private bool ApplyPreset(GlassPreset preset)
    {
        _settings.Enabled = true;
        _settings.ApplyPreset(preset);
        ApplySettings(syncTheme: true);
        return false;
    }

    private void ApplySettings(bool syncTheme)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (_context is null || dispatcher == null || dispatcher.HasShutdownStarted) return;
        void Apply()
        {
            _context.API.SaveSettingJsonStorage<PluginSettings>();
            if (syncTheme && _settings.Enabled)
            {
                ThemeSyncService.ApplyThemeIfNeeded(_context.API, _settings, force: true);
                _controller?.ReassertAfterThemeChange();
            }
            _controller?.UpdateSettings(_settings);
        }
        if (dispatcher.CheckAccess()) Apply();
        else dispatcher.BeginInvoke(new Action(Apply));
    }

    private void RefreshQuery(Query query, string command)
    {
        var keyword = string.IsNullOrWhiteSpace(query.ActionKeyword) ? "lg" : query.ActionKeyword;
        if (!_disposed) _context?.API.ChangeQuery($"{keyword} {command}", true);
    }

    private void RunSettingCommand(Query query, string command, Action change, Func<string> describe, bool syncTheme = false)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed) return;
            try
            {
                change();
                ApplySettings(syncTheme);
                _journal?.Write("COMMAND", $"{command}: {describe()}");
            }
            catch (Exception ex)
            {
                _journal?.Write("COMMAND", $"{command} failed: {ex.GetType().Name}: {ex.Message}");
                _context?.API.LogError(nameof(Main), $"Could not apply {command}: {ex.Message}");
                _context?.API.ShowMsgError("Liquid Glass Pro", $"Could not apply {command}: {ex.Message}");
            }
            finally
            {
                try { RefreshQuery(query, command); }
                catch (Exception ex) { _journal?.Write("COMMAND", $"Query refresh failed: {ex.Message}"); }
            }
        }));
    }

    private void AddToggle(List<Result> results, Query query, string term, string command, string title,
        string subtitle, string keywords, int score, Func<bool> get, Action<bool> set, bool syncTheme = false)
    {
        bool explicitCommand = ToggleCommand.TryParse(term, command, out bool? requested);
        if (!explicitCommand && term.StartsWith(command + " ", StringComparison.OrdinalIgnoreCase)) return;
        // Exact commands should resolve only the intended toggle; general search
        // still supports the existing descriptive keywords.
        string filter = explicitCommand ? command : term;
        string label = $"{title}: {(get() ? "ON" : "OFF")}";
        string hint = requested.HasValue ? $"Press Enter to set {(requested.Value ? "ON" : "OFF")} | {command} on/off" :
            $"Enter / Alt+1 to toggle. {subtitle} | {command} on/off";
        AddResult(results, filter, label, hint, command + " " + keywords, score, () =>
        {
            RunSettingCommand(query, CommandRoute.Parse(query.Search).SettingCommand(command), () => set(ToggleCommand.Resolve(get(), requested)),
                () => get() ? "ON" : "OFF", syncTheme && _settings.AutoSyncTheme);
            return false;
        });
    }

    private void AddSource(List<Result> results, Query query, string term, string argument, BackgroundSourceMode mode, string label)
    {
        string command = $"source {argument}";
        if (term.StartsWith("source ", StringComparison.OrdinalIgnoreCase) && !command.Equals(term, StringComparison.OrdinalIgnoreCase)) return;
        AddResult(results, term, $"{(_settings.BackgroundSource == mode ? "Selected" : "Select")}: {label}",
            $"Capture source | lg settings {command}", $"{command} capture source", 126, () =>
            {
                RunSettingCommand(query, CommandRoute.Parse(query.Search).SettingCommand("source"), () => _settings.BackgroundSource = mode, () => mode.ToString());
                return false;
            });
    }

    public Control CreateSettingPanel()
    {
        return new SettingsControl(_settings, syncTheme => ApplySettings(syncTheme));
    }

    private static void AddResult(
        List<Result> results,
        string term,
        string title,
        string subtitle,
        string keywords,
        int score,
        Func<bool> action)
    {
        if (!string.IsNullOrEmpty(term) &&
            !title.Contains(term, StringComparison.OrdinalIgnoreCase) &&
            !subtitle.Contains(term, StringComparison.OrdinalIgnoreCase) &&
            !keywords.Contains(term, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        results.Add(new Result
        {
            Title = title,
            SubTitle = subtitle,
            IcoPath = IconPath,
            Score = score,
            Action = _ => action()
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_context != null)
            _context.API.VisibilityChanged -= OnVisibilityChanged;
        _journal?.Write("STOP", "Plugin disposal requested.");
        if (_controller != null) _controller.Dispose();
        else _journal?.Dispose();
    }
}

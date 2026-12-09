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
        string term = (query.Search ?? string.Empty).Trim().ToLowerInvariant();
        var results = new List<Result>();

        AddResult(results, term,
            title: "Rendering diagnostics",
            subtitle: "Inspect active renderer, capture exclusion, Windows fallback, GPU, monitor and FPS; copy report",
            keywords: "diagnostics diag status debug report",
            score: 150,
            action: () => { ShowDiagnostics(); return false; });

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

        AddResult(results, term,
            title: $"Background auto-refresh: {(_settings.LiveWindowBackgroundRefresh ? "ON" : "OFF")}",
            subtitle: "Compose underlying windows at up to 60 FPS without hiding Flow Launcher",
            keywords: "live automatic snapshot auto-refresh",
            score: 115,
            action: () =>
            {
                _settings.LiveWindowBackgroundRefresh = !_settings.LiveWindowBackgroundRefresh;
                ApplySettings(syncTheme: false);
                if (_settings.LiveWindowBackgroundRefresh) _controller?.RefreshBackground();
                return false;
            });

        AddResult(results, term,
            title: $"Experimental DXGI exclusion: {(_settings.ExperimentalDdaExclusion ? "ON" : "OFF")}",
            subtitle: "Verify the launcher is absent from DXGI capture; otherwise keep WGC",
            keywords: "dda dxgi borderless capture",
            score: 124,
            action: () =>
            {
                _settings.ExperimentalDdaExclusion = !_settings.ExperimentalDdaExclusion;
                ApplySettings(syncTheme: false);
                _controller?.RefreshBackground();
                return false;
            });

        AddResult(results, term,
            title: $"DXGI adapter-wide trial: {(_settings.DdaAdapterWideTrial ? "ON" : "OFF")}",
            subtitle: "Cold-start compatible outputs after a real launcher probe; OFF = strict per-display checks",
            keywords: "ddascope cold-start monitor scope",
            score: 123,
            action: () =>
            {
                _settings.DdaAdapterWideTrial = !_settings.DdaAdapterWideTrial;
                ApplySettings(syncTheme: false);
                _controller?.RefreshBackground();
                return false;
            });

        AddResult(results, term,
            title: $"DXGI low-latency path: {(_settings.DdaLowLatency ? "ON" : "OFF")}",
            subtitle: "Frame-aware capture, settled crop and direct GPU sampling; OFF restores the previous pipeline",
            keywords: "ddafast latency capture",
            score: 124,
            action: () =>
            {
                _settings.DdaLowLatency = !_settings.DdaLowLatency;
                ApplySettings(syncTheme: false);
                _controller?.RefreshBackground();
                return false;
            });

        AddResult(results, term,
            title: $"Async optical GPU trial: {(_settings.ExperimentalAsyncOptical ? "ON" : "OFF")}",
            subtitle: "Dedicated GPU command worker with bounded private frame slots; experimental",
            keywords: "asyncgpu optical worker",
            score: 125,
            action: () => { _settings.ExperimentalAsyncOptical = !_settings.ExperimentalAsyncOptical; ApplySettings(syncTheme: false); return false; });

        AddResult(results, term,
            title: $"Compositor-aligned clock: {(_settings.ExperimentalCompositionPacing ? "ON" : "OFF")}",
            subtitle: "Experimental WPF composition callback pacing with timer fallback",
            keywords: "compclock compositor",
            score: 125,
            action: () => { _settings.ExperimentalCompositionPacing = !_settings.ExperimentalCompositionPacing; ApplySettings(syncTheme: false); return false; });

        AddResult(results, term,
            title: $"Dispatcher operation profiler: {(_settings.TraceDispatcherOperations ? "ON" : "OFF")}",
            subtitle: "Record long UI operations by priority and duration; use for diagnostics",
            keywords: "uiprof dispatcher profiling",
            score: 125,
            action: () => { _settings.TraceDispatcherOperations = !_settings.TraceDispatcherOperations; ApplySettings(syncTheme: false); return false; });

        AddResult(results, term,
            title: _settings.Enabled ? "Disable Liquid Glass" : "Enable Liquid Glass",
            subtitle: $"Currently {(_settings.Enabled ? "Active" : "Paused")} • Mode: {_settings.StyleMode}",
            keywords: "toggle enable disable on off",
            score: 120,
            action: () =>
            {
                _settings.Enabled = !_settings.Enabled;
                ApplySettings(syncTheme: _settings.Enabled && _settings.AutoSyncTheme);
                return false;
            });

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
                _settings.MirrorSweep = _settings.MirrorSweep switch
                {
                    MirrorSweepMode.Continuous => MirrorSweepMode.OnOpen,
                    MirrorSweepMode.OnOpen => MirrorSweepMode.Off,
                    _ => MirrorSweepMode.Continuous
                };
                ApplySettings(syncTheme: false);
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

        AddResult(results, term,
            title: $"Adaptive Contrast Protection: {(_settings.AdaptiveContrast ? "ON" : "OFF")}",
            subtitle: "Automatically deepens glass tint over bright/dark windows for readability",
            keywords: "adaptive contrast readability",
            score: 80,
            action: () =>
            {
                _settings.AdaptiveContrast = !_settings.AdaptiveContrast;
                ApplySettings(syncTheme: false);
                return false;
            });

        AddResult(results, term,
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
            keywords: "settings config tune sliders",
            score: 70,
            action: () =>
            {
                _context?.API.OpenSettingDialog();
                return true;
            });

        return results;
    }

    private void ShowDiagnostics()
    {
        Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
        {
            _journal?.Write("REPORT", "Diagnostics snapshot requested.");
            string report = (_controller?.GetDiagnostics() ?? "Renderer is not initialized.") + Environment.NewLine + Environment.NewLine + (_journal?.Snapshot() ?? "Journal unavailable.");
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
        if (_context is null) return;
        _context.API.SaveSettingJsonStorage<PluginSettings>();

        Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (syncTheme && _settings.Enabled)
            {
                ThemeSyncService.ApplyThemeIfNeeded(_context.API, _settings, force: true);
                _controller?.ReassertAfterThemeChange();
            }
            _controller?.UpdateSettings(_settings);
        }));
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

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using Flow.Launcher.Plugin.LiquidGlassPro.Native;
using Flow.Launcher.Plugin.LiquidGlassPro.Shaders;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal sealed class GlassController : IDisposable
{
    private const string RootHostName = "LiquidGlassProRootHost";
    private const string GlassImageName = "LiquidGlassProBackdropImage";

    private readonly IPublicAPI _api;
    private readonly DiagnosticJournal _journal;
    private PluginSettings _settings;
    private readonly GpuLiquidGlassRenderer _gpuRenderer;
    private readonly BackdropCapture _fallbackCapture = new();
    private readonly NativeBackdropFallback _nativeFallback = new();
    private LayeredCaptureProbe? _captureProbe;
    private DdaExclusionProbe? _ddaProbe;
    private bool _ddaAttempted, _ddaVerified;
    private readonly DdaProbeRetry _ddaRetry = new();
    private readonly HashSet<PixelRegion> _verifiedDdaOutputs = new();
    private PixelRegion[] _ddaCompatibleOutputs = Array.Empty<PixelRegion>();
    private int _ddaProofDeviceGeneration = -1;
    private bool _ddaProofModern, _lastDdaModernSetting, _lastWgcEventsSetting, _lastWgcModernSetting;
    private bool _ddaTrialBlocked, _lastDdaWideSetting;
    private BackgroundSourceMode _lastBackgroundSource;
    private bool DdaRequested => _settings.BackgroundSource == BackgroundSourceMode.Auto && _settings.ExperimentalDdaExclusion;
    private bool ExplicitWgc => _settings.BackgroundSource != BackgroundSourceMode.Auto && _settings.LiveWindowBackgroundRefresh && _settings.RefreshFps > 0;
    private bool _geometryInvalidated = true, _geometryValid, _geometryHighContrast;
    private double _lastGeometrySampleMs = double.NegativeInfinity, _geometryAnimationUntil;
    private int _geometrySamples, _geometryCacheHits;

    private PixelRegion[] _physicalOutputs = Array.Empty<PixelRegion>();
    private bool DdaProofCurrent => _gpuRenderer.IsReady && _ddaProofDeviceGeneration == _gpuRenderer.DeviceInitializations;
    private bool DdaTrialEnabled => _settings.DdaAdapterWideTrial && !_ddaTrialBlocked && !_settings.ExperimentalDuplicateOutput1;
    private PixelRegion[] EligibleDdaOutputs() => RenderingPolicy.SelectDdaOutputs(_verifiedDdaOutputs,
        _ddaCompatibleOutputs, _physicalOutputs, DdaTrialEnabled, DdaProofCurrent);
    private bool DdaCovers(PixelRegion region) => RenderingPolicy.CoversDdaRegion(region, EligibleDdaOutputs(), _physicalOutputs, out _);
    private void BlockAdapterTrial(string reason)
    {
        if (!DdaTrialEnabled) return;
        _ddaTrialBlocked = true;
        Trace("DDA-SCOPE", $"Adapter-wide trial suspended for this attachment: {reason}");
    }
    private void ClearDdaCache(string reason)
    {
        if (_verifiedDdaOutputs.Count > 0) Trace("DDA", $"Clear verified output cache: {reason}");
        _verifiedDdaOutputs.Clear();
        _ddaCompatibleOutputs = Array.Empty<PixelRegion>();
        _ddaProofDeviceGeneration = -1;
        _ddaProofModern = false;
        _backgroundCapture.DiscardPreparedOutputs();
    }
    private string _ddaDetail = "Not tested for this output.";
    private readonly BackgroundCaptureService _backgroundCapture;
    private string _lastLoggedSnapshotBackend = "None", _lastDdaBlocked = "";
    private double _lastCaptureWarningMs = double.NegativeInfinity, _lastDiscardMs = double.NegativeInfinity;
    private int _sampleWorkerCount, _sampleSlowCount;
    private double _sampleWorkerSum, _sampleWorkerMax;
    private DesktopSnapshot? _desktopSnapshot;
    private DesktopSnapshot? _openingSnapshot;
    private DesktopSnapshot? _displayedSnapshot;
    private int _consecutiveCaptureFailures;
    private double _lastOpticalMs = double.NegativeInfinity, _captureFailureSinceMs = double.NaN;
    private IntPtr _lastOpticalMonitor;
    private bool _holdingTransition;
    private double _transitionStartedMs = double.NaN;
    private double _lastWorkerMs;
    private PresentationPulse? _presentationPulse;
    private long _lastPulseRequests, _lastPulseCoalesced;
    private int _pulseTicks;
    private string _displayRates = "Not sampled", _dwmRate = "Not sampled";
    private ulong? _lastDwmFrame, _lastDwmRefresh;
    private long _lastDwmSampleQpc;
    private int _dwmTopologyRevision;
    private int _lastDwmTopologyRevision;
    private long _lastDdaDesktopFrames, _lastDdaAccumulated, _lastDdaTimeouts, _lastDdaPointerOnly, _lastDdaRelevant;
    private readonly Queue<double> _backgroundUpdates = new();
    private readonly Queue<double> _backgroundChanges = new();
    private long _captureGeneration, _snapshotChanges;
    private DispatcherTimer? _backgroundTimer; // low-frequency watchdog only
    private DateTimeOffset? _lastSnapshotChangedUtc;
    private string _snapshotDetail = "Not captured yet.";
    private bool _snapshotActive;
    private bool _logicalVisible, _snapshotOpenPending, _preShowCapture, _snapshotRefreshPending, _snapshotCaptureInProgress;
    private double _snapshotRefreshDueMs, _lastSnapshotAttemptMs = double.NegativeInfinity;
    private string _snapshotRefreshReason = "open";
    private long _snapshotCount;
    private DateTimeOffset? _lastSnapshotUtc;
    private IntPtr _probeMonitor;
    private bool _probeAttempted, _gdiExclusionVerified, _insideVerifiedMonitor;
    private string _probeDetail = "Not run";
    private string _affinityDetail = "Not attempted";
    private string _activeBackend = "Not attached", _backendDetail = "";
    private string _gpuError = "", _fallbackShaderError = "";
    private bool _fallbackShaderAttempted;
    private int _screenX, _screenY, _pixelWidth, _pixelHeight;
    private PixelRegion _ddaRequestedRegion;
    private bool _ddaCompact;
    private readonly GpuAccessGate _gpuAccess = new();
    private long _gpuGateSkips, _lastGpuGateSkips;
    private double _lastAutoCropCheckMs = double.NegativeInfinity;
    private double _lastHybridTick = double.NegativeInfinity, _lastTimerTick = double.NegativeInfinity,
        _lastCompositionTick = double.NegativeInfinity;
    private bool _presentationInProgress;
    private PerformanceBenchmark? _benchmark;
    private PluginSettings? _benchmarkOriginal;
    private bool _benchmarkApplying, _benchmarkAdvanceQueued, _benchmarkModeApplied, _benchmarkQueryCheckQueued;
    private TextBox? _benchmarkQueryBox;
    private ZeroLayoutBackdropLayer? _benchmarkLayer;
    private TextBlock? _benchmarkLabel;
    private string _benchmarkQuery = "", _benchmarkStatus = "";
    private bool _benchmarkAwaitingQuery;
    private double _benchmarkQueryDeadline;
    private double _quickDeadline;
    private PixelRegion _benchmarkWindow, _benchmarkStageWindow, _benchmarkMonitorBounds;
    private double _benchmarkDpi;
    private bool _benchmarkRelocated;
    private long _liveAcceptedTotal, _lastLiveAcceptedTotal;
    private string _benchmarkReport = "Not run";
    private string _lastCompletedBenchmark = "No completed benchmark.";
    internal string LastCompletedBenchmark => _lastCompletedBenchmark;
    private PerformanceBenchmark.Choice? _benchmarkChoice;
    private BenchmarkHistory.Recommendation? _savedRecommendation;
    private BenchmarkHistory.Session? _savedBenchmark;
    private readonly BenchmarkCheckpointWriter _checkpointWriter;
    private string _benchmarkContext = "", _benchmarkAdapter = "";
    private double _lastCheckpointMs;
    internal bool BenchmarkFull => _benchmark != null ? _benchmarkFull : _savedBenchmark?.Full == true;
    internal bool HasBenchmark => _benchmark != null || _savedBenchmark != null;
    internal bool BenchmarkPaused => _benchmark != null ? _benchmark.Paused && !_benchmarkAwaitingQuery : _savedBenchmark != null;
    internal string RecommendationProvenance => _savedRecommendation is { } saved ? $"Measured {saved.SavedAt:yyyy-MM-dd HH:mm} UTC; {saved.Adapter}; {saved.Width}x{saved.Height}; explicit apply only" : "";
    internal PerformanceBenchmark.Choice? BenchmarkChoice => Volatile.Read(ref _benchmarkChoice);
    internal bool CanApplyBenchmarkChoice(PerformanceBenchmark.Choice choice, PluginSettings settings) =>
        !HasBenchmark && ReferenceEquals(BenchmarkChoice, choice) && _savedRecommendation is { } saved &&
        saved.Context == BenchmarkHistory.ContextKey(settings, choice.Sources, choice.Optics, choice.Key) &&
        (saved.Adapter.Length == 0 || saved.Adapter == _gpuRenderer.AdapterName) &&
        !RecommendationAlreadyApplied(choice, settings);
    private bool RecommendationAlreadyApplied(PerformanceBenchmark.Choice choice, PluginSettings settings)
    {
        if (!CanRestoreBenchmarkSettings(settings)) return false;
        var proposed = settings.Copy(); choice.ApplyTo(proposed);
        return BenchmarkHistory.ContextKey(proposed, false, quick: true) == BenchmarkHistory.ContextKey(settings, false, quick: true);
    }
    internal bool CanRestoreBenchmarkSettings(PluginSettings settings) =>
        _rollback is { } saved && saved.AppliedContext == BenchmarkHistory.ContextKey(settings, false, quick: true);
    private BenchmarkHistory.Rollback? _rollback;
    internal string[]? ConfirmationPair(PluginSettings settings) =>
        _savedRecommendation is { Key: true, Pair: { Length: 2 } pair } saved &&
        saved.Context == BenchmarkHistory.ContextKey(settings, true, quick: true) &&
        saved.Adapter == _gpuRenderer.AdapterName ? pair.ToArray() : null;
    internal string LastRanking
    {
        get
        {
            string report = _lastCompletedBenchmark;
            int start = report.IndexOf("Configuration ranking", StringComparison.Ordinal);
            if (start < 0) return "No Key configuration ranking available.";
            int end = report.IndexOf("Baseline drift:", start, StringComparison.Ordinal);
            return end < 0 ? report[start..] : report[start..end].TrimEnd();
        }
    }
    internal bool TryRestoreBenchmarkSettings(PluginSettings settings)
    {
        if (!CanRestoreBenchmarkSettings(settings) || _rollback == null || HasBenchmark) return false;
        settings.CopyBenchmarkOptionsFrom(_rollback.Before);
        _rollback = null; BenchmarkHistory.ClearRollback(_journal.RootPath);
        _benchmarkStatus = "Previous configuration restored";
        Trace("BENCHMARK", "Previous rendering configuration restored.");
        return true;
    }
    internal bool TryApplyBenchmarkChoice(PerformanceBenchmark.Choice choice, PluginSettings settings)
    {
        if (!ReferenceEquals(BenchmarkChoice, choice) || _savedRecommendation is not { } saved) return false;
        if (saved.Context != BenchmarkHistory.ContextKey(settings, choice.Sources, choice.Optics, choice.Key) ||
            (saved.Adapter.Length > 0 && !string.Equals(saved.Adapter, _gpuRenderer.AdapterName, StringComparison.Ordinal)))
        {
            _api.ShowMsgError("Liquid Glass Pro", "Recommendation was measured with different settings or GPU adapter. Restore compatible settings or run a new benchmark.");
            return false;
        }
        if (!CanApplyBenchmarkChoice(choice, settings)) return false;
        var before = settings.Copy();
        var after = settings.Copy();
        choice.ApplyTo(after);
        var rollback = new BenchmarkHistory.Rollback(before, BenchmarkHistory.ContextKey(after, false, quick: true));
        if (!BenchmarkHistory.SaveRollback(_journal.RootPath, rollback))
        {
            _api.ShowMsgError("Liquid Glass Pro", "Could not save rollback settings. Recommendation not applied.");
            return false;
        }
        _rollback = rollback;
        choice.ApplyTo(settings);
        _benchmarkStatus = "Recommended configuration applied";
        Trace("BENCHMARK", $"Applied measured configuration: {choice.Mode.Name}");
        return true;
    }
    private bool _benchmarkFull;
    private long _opticalSettingsRevision;
    private DispatcherDelayProbe? _dispatcherProbe;
    private readonly FrameIntervalStats _presentationIntervals = new(), _sourceAge = new();
    private long _lastPresentationQpc, _lastPresentedSourceId;
    private int _uniqueSourceFrames, _repeatedSourceFrames;
    private (long Optical, long CropCopies, long CropBytes, long SharedCopies, long SharedBytes) _previousGpuWork;
    private TimeSpan? _previousProcessCpu;
    private (long Copies, long Bytes) _previousCaptureWork, _previousWgcWork;
    private long _previousWgcArrivals, _previousWgcFrames;
    private long _previousPresentationDeferrals, _previousPreflightSkips, _previousAsyncPresented, _previousRoiFrames;
    private long _ddaRefreshRevision;
    private int _motionX, _motionY;
    private double _lastMotionMs, _lastStallWarningMs = double.NegativeInfinity, _lastGeometryWarningMs = double.NegativeInfinity;
    private bool _ddaStallHeld;
    private double _dpiScale = 1;
    private double _fpsStart, _presentedFps;
    private int _fpsFrames;
    private double _ddaPriorityUntil;
    private double _deliveryAgeSum, _deliveryAgeMax;
    private int _deliveryCount;
    private double _geometryMs, _drainMs, _geometryMax, _drainMax;
    private int _pipelineSamples;
    private int _compositionTicks, _compositionDuplicates, _compositionIdle, _compositionPaced, _compositionRendered;
    private int _renderNoChange, _renderDeferredCount, _renderHoldCount;
    private double _lastCompositionTime = double.NaN, _renderWallSum, _renderWallMax;
    private string _lastPacingSample = "Not sampled yet.";
    private long _lastStreamPolls, _lastStreamProduced, _lastStreamDropped;
    private long _lastPresentedFrames;
    private DateTimeOffset? _lastFrameUtc;
    private Brush? _originalWindowBackground;

    private Window? _window;
    private IntPtr _hwnd;
    private Border? _rootBorder;
    private Brush? _originalBorderBackground;
    private Thickness? _originalBorderThickness;
    private CornerRadius? _originalCornerRadius;
    private Grid? _hostGrid;
    private ZeroLayoutBackdropLayer? _backdropLayer;
    private UIElement? _originalChild;
    private BackdropImage? _glassImage;

    // Fallback ShaderEffect path if GPU D3D11/D3D9Ex is unavailable
    private LiquidGlassEffect? _fallbackEffect;
    private PixelShader? _fallbackPixelShader;
    private bool _usingGpuPath = true;
    private bool _allowDirectCapture = true;
    private IntPtr _lastMonitor;
    private PixelRegion _sampledMonitorBounds;
    private HwndSource? _windowSource;
    private double _lastCpuRenderMs = double.NegativeInfinity;

    private readonly Stopwatch _frameClock = Stopwatch.StartNew();
    private readonly Stopwatch _openSweepClock = new();
    private double _lastRenderMs;
    private bool _renderingHooked;
    private bool _forceNextRender = true;
    private bool _geometryDirty;
    private bool _excludeFromCaptureOk;
    private bool _attached;
    private bool _disposed;

    public GlassController(IPublicAPI api, PluginSettings settings, DiagnosticJournal journal)
    {
        _api = api;
        _settings = settings;
        _lastDdaWideSetting = settings.DdaAdapterWideTrial;
        _lastBackgroundSource = settings.BackgroundSource;
        _journal = journal;
        _lastCompletedBenchmark = BenchmarkHistory.Load(journal.RootPath);
        _savedBenchmark = BenchmarkHistory.LoadSession(journal.RootPath);
        _checkpointWriter = new BenchmarkCheckpointWriter(journal.RootPath, message => journal.Write("BENCHMARK", message));
        _savedRecommendation = BenchmarkHistory.LoadRecommendation(journal.RootPath);
        _rollback = BenchmarkHistory.LoadRollback(journal.RootPath);
        if (_savedRecommendation != null) _benchmarkChoice = BenchmarkHistory.ChoiceOf(_savedRecommendation);
        _gpuRenderer = new GpuLiquidGlassRenderer(api, journal, _gpuAccess);
        _backgroundCapture = new BackgroundCaptureService(journal, _gpuAccess);
        LogSettings("Initial");
    }

    private string TelemetryLevel => _settings.TraceDispatcherOperations ? "trace" : _benchmark is { Paused: false } ? "benchmark" : "normal";
    private double _lastPeriodicTraceMs = double.NegativeInfinity;
    private void Trace(string category, string detail) =>
        _journal.Write(category, $"g={_captureGeneration} hwnd=0x{_hwnd.ToInt64():X} {detail}");

    private void LogSettings(string reason) =>
        Trace("SETTINGS", $"{reason}: enabled={_settings.Enabled}; source={_settings.BackgroundSource}; dda={_settings.ExperimentalDdaExclusion}; adapterTrial={_settings.DdaAdapterWideTrial}; ddafast={_settings.AllDdaOptimizations}; ddawait={_settings.DdaWait}; ddacrop={_settings.DdaCompact}; autoCrop={_settings.DdaAutoCrop}; singlePoll={_settings.DdaSinglePoll}; roi={_settings.ExperimentalDirectRoi}; ddadirect={_settings.DdaDirect}; asyncgpu={_settings.ExperimentalAsyncOptical}; compclock={_settings.ExperimentalCompositionPacing}; uiprof={_settings.TraceDispatcherOperations}; auto={_settings.LiveWindowBackgroundRefresh}; fps={_settings.RefreshFps}; preset={_settings.Preset}; mode={_settings.StyleMode}; blur={_settings.BlurRadius}; refraction={_settings.RefractionStrength}; dispersion={_settings.EdgeDispersion}; sweep={_settings.MirrorSweep}; adaptive={_settings.AdaptiveContrast}");

    private static string DescribeMonitor(IntPtr monitor) =>
        Win32Interop.TryGetMonitorInfo(monitor, out var info)
            ? $"{info.Device} [0x{monitor.ToInt64():X}] {info.Monitor.Left},{info.Monitor.Top}–{info.Monitor.Right},{info.Monitor.Bottom}"
            : $"unknown [0x{monitor.ToInt64():X}]";

    public bool IsAttached => _attached;
    private bool HasMonitorCaptureExclusion() => Win32Interop.GetWindowDisplayAffinity(_hwnd, out uint value) && value == Win32Interop.WDA_EXCLUDEFROMCAPTURE;
    private bool CanCapture => !ExplicitWgc && RenderingPolicy.CanCapture(_excludeFromCaptureOk, _gdiExclusionVerified, _insideVerifiedMonitor);

    public void UpdateSettings(PluginSettings settings)
    {
        RunOnUi(() =>
        {
            if (!_benchmarkApplying && _benchmark != null)
            {
                _benchmarkOriginal = settings;
                PauseBenchmark("settings changed", restoreRendering: false);
            }
            _settings = settings;
            if (!_settings.LiveWindowBackgroundRefresh || _settings.RefreshFps == 0) _backgroundCapture.Stop();
            _forceNextRender = true;
            _opticalSettingsRevision++;
            _lastAutoCropCheckMs = double.NegativeInfinity;
            ResetCompositionClock();
            UpdateDispatcherProbe();
            LogSettings("Updated");
            if (!_settings.Enabled)
            {
                Detach();
                return;
            }

            if (!_attached)
                Attach();

            if (_lastBackgroundSource != _settings.BackgroundSource || _lastDdaModernSetting != _settings.ExperimentalDuplicateOutput1 || _lastWgcEventsSetting != _settings.ExperimentalWgcEvents || _lastWgcModernSetting != _settings.ExperimentalWgcModern)
            {
                _lastBackgroundSource = _settings.BackgroundSource;
                if (_lastDdaModernSetting != _settings.ExperimentalDuplicateOutput1) ClearDdaCache("duplication API setting changed");
                _lastDdaModernSetting = _settings.ExperimentalDuplicateOutput1; _lastWgcEventsSetting = _settings.ExperimentalWgcEvents; _lastWgcModernSetting = _settings.ExperimentalWgcModern;
                _captureGeneration++;
                _backgroundCapture.Stop();
                CancelProbe(resetAttempt: true);
                ResetDda(retry: true, reason: "capture source changed");
                ReplaceSnapshot(null);
                _openingSnapshot = null;
                _snapshotOpenPending = false;
                _ddaPriorityUntil = _frameClock.Elapsed.TotalMilliseconds + RenderingPolicy.DdaPreferenceMs;
                Trace("SOURCE-MODE", $"Selected {_settings.BackgroundSource}; affinity={_excludeFromCaptureOk}");
            }
            if (_lastDdaWideSetting != _settings.DdaAdapterWideTrial)
            {
                _lastDdaWideSetting = _settings.DdaAdapterWideTrial;
                _ddaTrialBlocked = false;
                ClearDdaCache("DXGI scope setting changed");
                ResetDda(retry: true, reason: "DXGI scope setting changed");
                _ddaPriorityUntil = _frameClock.Elapsed.TotalMilliseconds + RenderingPolicy.DdaPreferenceMs;
            }
            if (!_settings.ExperimentalDdaExclusion || !_settings.LiveWindowBackgroundRefresh || _settings.RefreshFps == 0)
            {
                bool wasActive = _ddaVerified || _ddaProbe != null;
                ClearDdaCache("settings disabled live/experimental capture");
                ResetDda(retry: true, reason: "settings disabled live/experimental capture");
                if (wasActive) RequestSnapshotRefresh("DXGI disabled; restore WGC", 0);
            }
            RequestSnapshotRefresh("settings updated", 0);
            ApplyVisualProperties();
            RenderFrameNow();
        });
    }

    public void Attach()
    {
        if (_disposed || !_settings.Enabled) return;

        RunOnUi(() =>
        {
            var win = FindMainWindow();
            if (win is null)
            {
                SetBackend("Not attached", "Flow Launcher main window not found; retry on visibility change.");
                _api.LogWarn(nameof(GlassController), _backendDetail);
                return;
            }

            if (_attached && ReferenceEquals(_window, win) && _hostGrid != null && _rootBorder?.Child == _hostGrid)
            {
                ApplyVisualProperties();
                _forceNextRender = true;
                RenderFrameNow();
                return;
            }

            DetachInternal();

            _window = win;
            _logicalVisible = _api.IsMainWindowVisible();
            _snapshotOpenPending = _logicalVisible;
            _hwnd = new WindowInteropHelper(win).Handle;
            _physicalOutputs = Win32Interop.GetDisplayRegions();
            RefreshDisplayRates();
            Trace("ATTACH", $"WPF visible={win.IsVisible}; logical={_logicalVisible}; layered={Win32Interop.IsLayered(_hwnd)}; transparency={win.AllowsTransparency}; renderTier={RenderCapability.Tier >> 16}");

            if (win.Content is not Border rootBorder)
            {
                SetBackend("Not attached", $"Unexpected MainWindow.Content type: {win.Content?.GetType().FullName ?? "null"}");
                _api.LogWarn(nameof(GlassController), _backendDetail);
                return;
            }

            HookDisplayMessages();
            _originalWindowBackground = win.Background;
            _rootBorder = rootBorder;
            _originalBorderBackground = rootBorder.Background;
            _originalBorderThickness = rootBorder.BorderThickness;
            _originalCornerRadius = rootBorder.CornerRadius;

            if (rootBorder.Child is Grid existingHost && existingHost.Name == RootHostName)
            {
                _hostGrid = existingHost;
                _glassImage = FindChildByName<BackdropImage>(existingHost, GlassImageName);
                _backdropLayer = _glassImage?.Parent as ZeroLayoutBackdropLayer;
                foreach (UIElement child in existingHost.Children)
                {
                    if (!ReferenceEquals(child, _backdropLayer) && !ReferenceEquals(child, _glassImage))
                    {
                        _originalChild = child;
                        break;
                    }
                }
            }
            else
            {
                _originalChild = rootBorder.Child;
                rootBorder.Child = null;

                _hostGrid = new Grid
                {
                    Name = RootHostName,
                    ClipToBounds = true
                };

                _glassImage = new BackdropImage
                {
                    Name = GlassImageName,
                    IsHitTestVisible = false,
                    SnapsToDevicePixels = true
                };
                RenderOptions.SetBitmapScalingMode(_glassImage, BitmapScalingMode.HighQuality);

                // ZeroLayoutBackdropLayer ensures the glass image NEVER inflates MainWindow's SizeToContent="Height"!
                _backdropLayer = new ZeroLayoutBackdropLayer
                {
                    Child = _glassImage,
                    ClipToBounds = true,
                    IsHitTestVisible = false
                };
                Panel.SetZIndex(_backdropLayer, -1);

                _hostGrid.Children.Add(_backdropLayer);
                if (_originalChild != null)
                {
                    Panel.SetZIndex(_originalChild, 0);
                    _hostGrid.Children.Add(_originalChild);
                }

                rootBorder.Child = _hostGrid;
            }

            RefreshCaptureAffinity();
            if (!_excludeFromCaptureOk && Win32Interop.IsWindowCaptureHidden(_hwnd)) CaptureHiddenSnapshot(IntPtr.Zero, "initial attachment");

            HookWindowEvents(win);
            _gpuRenderer.ImageSource.IsFrontBufferAvailableChanged += OnFrontBufferChanged;
            _attached = true;
            _usingGpuPath = true;
            _forceNextRender = true;

            ApplyVisualProperties();
            if (_logicalVisible && win.IsVisible)
            {
                HookRenderingLoop();
                RenderFrameNow();
            }

            _api.LogInfo(nameof(GlassController), $"Liquid Glass Pro V2 attached (excludeFromCapture={_excludeFromCaptureOk})");
        });
    }

    public void OnMainWindowVisibilityChanged(bool isVisible)
    {
        if (_disposed) return;

        RunOnUi(() =>
        {
            if (!_settings.Enabled)
            {
                if (_attached) Detach();
                return;
            }

            Trace("VISIBILITY", $"Host visible={isVisible}; nativeHidden={Win32Interop.IsWindowCaptureHidden(_hwnd)}; WPF={_window?.IsVisible}; ddaAttempted={_ddaAttempted}; ddaActive={_ddaVerified}");
            if (isVisible)
            {
                if (!_attached || _window?.Content != _rootBorder || _rootBorder?.Child != _hostGrid)
                    Attach();

                _logicalVisible = true;
                _geometryInvalidated = true;
                _ddaRetry.GeometryChanged(_frameClock.Elapsed.TotalMilliseconds);
                _ddaPriorityUntil = _frameClock.Elapsed.TotalMilliseconds + RenderingPolicy.DdaPreferenceMs;
                _captureGeneration++;
                RefreshCaptureAffinity();
                _snapshotActive = false;
                _snapshotOpenPending = true;
                _snapshotRefreshPending = false;
                _fpsStart = _frameClock.Elapsed.TotalMilliseconds;
                _sampleWorkerCount = _sampleSlowCount = 0; _sampleWorkerSum = _sampleWorkerMax = 0;
                _fpsFrames = 0;
                ResetPacingCounters();
                _presentedFps = 0;
                _lastPresentedFrames = _gpuRenderer.PresentedFrames;

                if (!_usingGpuPath || _gpuRenderer.NeedsRecoveryOnOpen) { _gpuRenderer.Reset(); _usingGpuPath = true; }
                _forceNextRender = true;
                _openSweepClock.Restart();
                HookRenderingLoop();
                // Flow may announce visibility while the HWND is still
                // cloaked and before the native SHOWWINDOW hook arrives.
                if (!_excludeFromCaptureOk && Win32Interop.IsWindowCaptureHidden(_hwnd) &&
                    RefreshPhysicalGeometry())
                    CaptureHiddenSnapshot(_lastMonitor, "host opening / native cloaked");
                RenderFrameNow();

                if (_settings.SmoothOpenAnimation)
                    PlayOpenAnimation();

                _window?.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                {
                    _forceNextRender = true;
                    RenderFrameNow();
                }));
            }
            else
            {
                _logicalVisible = false;
                PauseBenchmark();
                ResetDda(retry: _ddaVerified || _ddaProbe != null, reason: "host window hidden");
                _captureGeneration++;
                _backgroundCapture.Stop();
                UnhookRenderingLoop();
                CancelProbe(resetAttempt: true);
                if (_snapshotActive) _gpuRenderer.SuspendSnapshot();
                if (_glassImage != null) _glassImage.Source = null;
                _snapshotActive = false;
                ReplaceSnapshot(null);
                _openingSnapshot = null;
                _displayedSnapshot = null;
                _consecutiveCaptureFailures = 0;
                _captureFailureSinceMs = double.NaN; _lastOpticalMs = double.NegativeInfinity; _holdingTransition = false; _transitionStartedMs = double.NaN;
                _backgroundUpdates.Clear(); _backgroundChanges.Clear();
                _preShowCapture = false;
                _snapshotOpenPending = false;
                _snapshotRefreshPending = false;
                _presentedFps = 0;
            }
        });
    }

    public void ReassertAfterThemeChange()
    {
        if (_disposed || !_settings.Enabled) return;
        RunOnUi(() =>
        {
            if (!_attached || _window?.Content != _rootBorder || _rootBorder?.Child != _hostGrid)
                Attach();
            ApplyVisualProperties();
            _forceNextRender = true;
            RenderFrameNow();
        });
    }

    public void Detach()
    {
        RunOnUi(DetachInternal);
    }

    private void DetachInternal()
    {
        if (_benchmark is { } finished && finished.CompletedStages == finished.TotalStages) CancelBenchmark("complete", false);
        PauseBenchmark("detached", restoreRendering: false);
        if (_benchmark != null)
        {
            SaveBenchmarkCheckpoint();
            _benchmark = null; _benchmarkOriginal = null;
            _benchmarkModeApplied = _benchmarkAdvanceQueued = _benchmarkAwaitingQuery = false;
        }
        RemoveBenchmarkUi();
        _ddaTrialBlocked = false;
        ClearDdaCache("detach");
        Trace("DETACH", $"attached={_attached}; renderer={_activeBackend}; source={_desktopSnapshot?.Backend ?? "None"}");
        UnhookRenderingLoop();
        _captureGeneration++;
        _backgroundCapture.Stop();
        ReplaceSnapshot(null);
        _openingSnapshot = null;
        _displayedSnapshot = null;
        _consecutiveCaptureFailures = 0;
        _captureFailureSinceMs = double.NaN; _lastOpticalMs = double.NegativeInfinity; _holdingTransition = false; _transitionStartedMs = double.NaN;
        _backgroundUpdates.Clear(); _backgroundChanges.Clear();
        _snapshotActive = false;
        _logicalVisible = false;
        _snapshotOpenPending = _preShowCapture = _snapshotRefreshPending = false;
        InvalidateProbe("detach");
        _nativeFallback.Clear();
        if (_attached) _gpuRenderer.ImageSource.IsFrontBufferAvailableChanged -= OnFrontBufferChanged;
        _windowSource?.RemoveHook(OnDisplayMessage);
        _windowSource = null;
        _gpuRenderer.Reset();
        _allowDirectCapture = true;
        _lastMonitor = IntPtr.Zero; _sampledMonitorBounds = default;
        _geometryValid = false; _geometryInvalidated = true;

        if (_window != null)
        {
            UnhookWindowEvents(_window);
            if (_hwnd != IntPtr.Zero && _excludeFromCaptureOk)
            {
                Win32Interop.SetWindowDisplayAffinity(_hwnd, Win32Interop.WDA_NONE);
            }
            if (_rootBorder != null) _window.Background = _originalWindowBackground;
        }

        if (_rootBorder != null)
        {
            if (_hostGrid != null && _rootBorder.Child == _hostGrid)
            {
                if (_originalChild != null)
                    _hostGrid.Children.Remove(_originalChild);
                _rootBorder.Child = _originalChild;
            }

            _rootBorder.Background = _originalBorderBackground;
            if (_originalBorderThickness.HasValue)
                _rootBorder.BorderThickness = _originalBorderThickness.Value;
            if (_originalCornerRadius.HasValue)
                _rootBorder.CornerRadius = _originalCornerRadius.Value;
        }

        _backgroundTimer = null;
        _backdropLayer = null;
        _hostGrid = null;
        _glassImage = null;
        _fallbackEffect = null;
        _originalChild = null;
        _rootBorder = null;
        _window = null;
        _hwnd = IntPtr.Zero;
        _excludeFromCaptureOk = false;
        _attached = false;
        _originalWindowBackground = null;
        SetBackend("Not attached", "Plugin disabled or waiting for the main window.");
    }

    private static Window? FindMainWindow()
    {
        if (Application.Current is null) return null;
        foreach (Window w in Application.Current.Windows)
        {
            if (w.Name == "FlowMainWindow" || w.GetType().Name == "MainWindow")
                return w;
        }
        return Application.Current.MainWindow;
    }

    private void HookWindowEvents(Window win)
    {
        win.SizeChanged += OnWindowGeometryChanged;
        win.LocationChanged += OnWindowLocationChanged;
        win.IsVisibleChanged += OnWpfVisibilityChanged;
        win.SourceInitialized += OnWindowSourceInitialized;
        if (_rootBorder != null)
            _rootBorder.SizeChanged += OnWindowGeometryChanged;
    }

    private void UnhookWindowEvents(Window win)
    {
        win.SizeChanged -= OnWindowGeometryChanged;
        win.LocationChanged -= OnWindowLocationChanged;
        win.IsVisibleChanged -= OnWpfVisibilityChanged;
        win.SourceInitialized -= OnWindowSourceInitialized;
        if (_rootBorder != null)
            _rootBorder.SizeChanged -= OnWindowGeometryChanged;
    }

    private void OnWindowSourceInitialized(object? sender, EventArgs e)
    {
        if (_window is null) return;
        _hwnd = new WindowInteropHelper(_window).Handle;
        HookDisplayMessages();
        RefreshCaptureAffinity();
        _forceNextRender = true;
    }

    private void OnFrontBufferChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        Trace("PRESENT", $"D3DImage front buffer {e.OldValue} -> {e.NewValue}");
        _gpuRenderer.InvalidatePresentation();
        _forceNextRender = true;
    }

    private void HookDisplayMessages()
    {
        if (_hwnd == IntPtr.Zero || _windowSource != null) return;
        _windowSource = HwndSource.FromHwnd(_hwnd);
        _windowSource?.AddHook(OnDisplayMessage);
    }

    private IntPtr OnDisplayMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0047 && lParam != IntPtr.Zero)
        {
            var position = Marshal.PtrToStructure<Win32Interop.WINDOWPOS>(lParam);
            if ((position.Flags & 0x0003) != 0x0003) _geometryInvalidated = true;
        }
        if ((msg == 0x0046 || msg == 0x0018) && !_snapshotCaptureInProgress && !_excludeFromCaptureOk && Win32Interop.IsWindowCaptureHidden(hwnd))
        {
            // Capture before the OS shows the layered launcher, when the final
            // destination monitor is known. Do not change visibility ourselves.
            if (msg == 0x0046 && lParam != IntPtr.Zero) // WM_WINDOWPOSCHANGING
            {
                var pos = Marshal.PtrToStructure<Win32Interop.WINDOWPOS>(lParam);
                if ((pos.Flags & 0x0040) != 0) // SWP_SHOWWINDOW
                {
                    IntPtr monitor = IntPtr.Zero;
                    if ((pos.Flags & 0x0002) == 0) // !SWP_NOMOVE
                        monitor = Win32Interop.MonitorAt(pos.X + Math.Max(0, pos.Width) / 2, pos.Y + Math.Max(0, pos.Height) / 2);
                    CaptureHiddenSnapshot(monitor, "before show / WINDOWPOSCHANGING");
                }
            }
            else if (msg == 0x0018 && wParam != IntPtr.Zero) // WM_SHOWWINDOW
                CaptureHiddenSnapshot(IntPtr.Zero, "before show / SHOWWINDOW");
        }
        if (msg == 0x007E || (msg == 0x0219 && wParam.ToInt64() == 7)) // display change / device nodes changed
        {
            Trace("DISPLAY", $"WM 0x{msg:X4}; wParam=0x{wParam.ToInt64():X}; monitor={DescribeMonitor(_lastMonitor)}; reset GPU and probes");
            _captureGeneration++;
            _backgroundCapture.Stop();
            _gpuRenderer.Reset();
            _usingGpuPath = true;
            _allowDirectCapture = true;
            ReplaceSnapshot(null); _openingSnapshot = null; _snapshotActive = false; _preShowCapture = false;
            _snapshotOpenPending = _logicalVisible;
            _lastMonitor = IntPtr.Zero; _sampledMonitorBounds = default;
            _geometryValid = false; _geometryInvalidated = true;
            _ddaTrialBlocked = false;
            ClearDdaCache("display topology/device changed");
            _physicalOutputs = Win32Interop.GetDisplayRegions();
            RefreshDisplayRates();
            InvalidateProbe("display topology/device changed");
            _nativeFallback.Clear();
            RefreshCaptureAffinity();
            _forceNextRender = true;
        }
        else if (msg == 0x02E0) // DPI changed
        {
            Trace("DISPLAY", $"WM_DPICHANGED wParam=0x{wParam.ToInt64():X}; oldScale={_dpiScale:F2}");
            // DPI changes the WPF-to-physical transform, not the verified
            // output topology. Cancel only an in-progress geometry probe.
            _ddaProbe?.CancelForMovement();
            _ddaRetry.GeometryChanged(_frameClock.Elapsed.TotalMilliseconds);
            CancelProbe(resetAttempt: true);
            _gdiExclusionVerified = false;
            _geometryDirty = true; _geometryInvalidated = true;
            Trace("DDA", $"DPI changed; retained {_verifiedDdaOutputs.Count} verified output(s).");
            RequestSnapshotRefresh("DPI change", RenderingPolicy.SnapshotMoveDebounceMs);
            _forceNextRender = true;
        }
        return IntPtr.Zero;
    }

    private void QueueGeometryUpdate()
    {
        _geometryDirty = true; _geometryInvalidated = true;
        if (_logicalVisible && _window?.IsVisible == true) HookRenderingLoop();
    }

    private void OnWindowGeometryChanged(object? sender, EventArgs e) => QueueGeometryUpdate();
    private void OnWindowLocationChanged(object? sender, EventArgs e) => QueueGeometryUpdate();

    private void OnWpfVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_disposed || !_attached) return;
        Trace("VISIBILITY", $"WPF visible={_window?.IsVisible}; logical={_logicalVisible}; nativeHidden={Win32Interop.IsWindowCaptureHidden(_hwnd)}");
        if (_window?.IsVisible == true && _logicalVisible)
        {
            _forceNextRender = true;
            HookRenderingLoop();
        }
        else if (_window?.IsVisible != true)
        {
            PauseBenchmark();
            ResetDda(retry: _ddaVerified || _ddaProbe != null, reason: "WPF window hidden");
            UnhookRenderingLoop();
            _backgroundCapture.Stop();
        }
    }

    private void RequestSnapshotRefresh(string reason, double delayMs)
    {
        if (!_logicalVisible || CanCapture || SystemParameters.HighContrast) return;
        double due = _frameClock.Elapsed.TotalMilliseconds + delayMs;
        _snapshotRefreshDueMs = _snapshotRefreshPending ? Math.Min(_snapshotRefreshDueMs, due) : due;
        _snapshotRefreshPending = true;
        _snapshotRefreshReason = reason;
        HookRenderingLoop();
    }

    public void RefreshBackground()
    {
        RunOnUi(() =>
        {
            if (_disposed || !_settings.Enabled || !_logicalVisible) return;
            Trace("COMMAND", "Manual background refresh");
            RequestSnapshotRefresh("manual refresh", 0);
            _forceNextRender = true;
            RenderFrameNow();
        });
    }

    private bool SnapshotRefreshDue(double now) =>
        !_snapshotCaptureInProgress && (!_backgroundCapture.DdaStreamActive || _snapshotRefreshPending) &&
        (_ddaVerified || WgcArrivalLatch.ShouldRequest(_settings.ExperimentalWgcEvents, _backgroundCapture.WgcFramePending, _snapshotRefreshPending,
            now - _lastSnapshotAttemptMs, _desktopSnapshot?.IsLive == true)) && RenderingPolicy.ShouldRefreshSnapshot(CanCapture, _logicalVisible, _snapshotRefreshPending,
            _snapshotRefreshDueMs, _settings.LiveWindowBackgroundRefresh && !SystemParameters.HighContrast,
            _settings.RefreshFps, _lastSnapshotAttemptMs, now, _consecutiveCaptureFailures);

    private int PulseRate()
    {
        int fps = RenderingPolicy.EffectiveFps(_settings.RefreshFps, _usingGpuPath, _gpuRenderer.HasPendingLuminance);
        return fps == 0 ? 15 : fps;
    }

    private void HookRenderingLoop()
    {
        if (_renderingHooked) return;
        _backgroundTimer ??= new DispatcherTimer(DispatcherPriority.Background, _window!.Dispatcher)
        { Interval = TimeSpan.FromMilliseconds(250) };
        _backgroundTimer.Tick -= OnBackgroundTimer;
        _backgroundTimer.Tick += OnBackgroundTimer;
        _backgroundTimer.Start();
        _lastCompositionTime = double.NaN;
        _presentationPulse = new PresentationPulse(_window!.Dispatcher, OnPresentationPulse, PulseRate(), _journal);
        _lastPulseRequests = _lastPulseCoalesced = 0;
        CompositionTarget.Rendering += OnCompositionRendering;
        _renderingHooked = true;
        UpdateDispatcherProbe();
    }

    private void UnhookRenderingLoop()
    {
        _presentationPulse?.Dispose(); _presentationPulse = null;
        _lastPresentationQpc = _lastPresentedSourceId = 0; ResetCompositionClock();
        _presentationIntervals.Take(); _sourceAge.Take();
        _dispatcherProbe?.Dispose(); _dispatcherProbe = null;
        if (_backgroundTimer != null) { _backgroundTimer.Stop(); _backgroundTimer.Tick -= OnBackgroundTimer; }
        if (!_renderingHooked) return;
        CompositionTarget.Rendering -= OnCompositionRendering;
        _renderingHooked = false;
    }

    private void OnBackgroundTimer(object? sender, EventArgs e)
    {
        if (_disposed || !_logicalVisible || _window?.IsVisible != true) return;
        // A failed native timer must not permanently stop presentation.
        if (_presentationPulse?.IsStopped != false)
        {
            _presentationPulse?.Dispose();
            _presentationPulse = new PresentationPulse(_window.Dispatcher, OnPresentationPulse, PulseRate(), _journal);
            _lastPulseRequests = _lastPulseCoalesced = 0;
        }
        UpdateBenchmarkUi();
        UpdateFpsSample();
    }

    private void UpdateDispatcherProbe()
    {
        if (!_settings.TraceDispatcherOperations || !_renderingHooked || _window == null)
        { _dispatcherProbe?.Dispose(); _dispatcherProbe = null; return; }
        _dispatcherProbe ??= new DispatcherDelayProbe(_window.Dispatcher, _journal);
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (_disposed || !_attached || !_logicalVisible || _window?.IsVisible != true) return;
        double compositionMs = e is RenderingEventArgs rendering ? rendering.RenderingTime.TotalMilliseconds : _frameClock.Elapsed.TotalMilliseconds;
        _compositionTicks++;
        if (compositionMs == _lastCompositionTime) { _compositionDuplicates++; return; }
        _lastCompositionTime = compositionMs;
        if (CompositionClockActive && !RenderingPolicy.YieldToCompositor(_gpuRenderer.ConsecutivePresentationDeferrals))
        {
            double wall = _frameClock.Elapsed.TotalMilliseconds;
            if (RenderingPolicy.CompositionAssistDue(wall - _lastTimerTick, wall - _lastHybridTick, PulseRate()))
            {
                _lastCompositionTick = _lastHybridTick = wall;
                OnPresentationPulseCore();
            }
        }
    }

    private bool CompositionClockActive => _settings.ExperimentalCompositionPacing && _ddaVerified && _settings.RefreshFps > 0;
    private void ResetCompositionClock() =>
        _lastHybridTick = _lastTimerTick = _lastCompositionTick = double.NegativeInfinity;

    private void OnPresentationPulse()
    {
        if (CompositionClockActive)
        {
            double wall = _frameClock.Elapsed.TotalMilliseconds;
            _lastTimerTick = wall;
            if (!RenderingPolicy.TimerAfterAssistDue(wall - _lastCompositionTick, PulseRate())) return;
            _lastHybridTick = wall;
        }
        OnPresentationPulseCore();
    }

    private void OnPresentationPulseCore()
    {
        if (_presentationInProgress) return;
        _presentationInProgress = true;
        try { RunPresentationTick(); }
        finally { _presentationInProgress = false; }
    }

    private void RunPresentationTick()
    {
        if (_disposed || !_attached || !_logicalVisible || _window?.IsVisible != true) return;
        _pulseTicks++;
        _presentationPulse?.SetRate(PulseRate());
        _presentationPulse?.SetYieldToCompositor(RenderingPolicy.YieldToCompositor(_gpuRenderer.ConsecutivePresentationDeferrals));
        _backgroundCapture.NotePresentationPulse(Stopwatch.GetTimestamp());
        long geometryStart = Stopwatch.GetTimestamp();
        if (!RefreshPhysicalGeometry()) return;
        long drainStart = Stopwatch.GetTimestamp();
        // Mailbox transfer and resource-owner release are thread-safe. Native
        // immediate-context calls are serialized separately in RenderFrameNow.
        DrainDdaStream();
        double geometryElapsed = Stopwatch.GetElapsedTime(geometryStart, drainStart).TotalMilliseconds;
        double drainElapsed = Stopwatch.GetElapsedTime(drainStart).TotalMilliseconds;
        _pipelineSamples++; _geometryMs += geometryElapsed; _drainMs += drainElapsed;
        _geometryMax = Math.Max(_geometryMax, geometryElapsed); _drainMax = Math.Max(_drainMax, drainElapsed);
        double now = _frameClock.Elapsed.TotalMilliseconds;
        if ((_settings.DdaCompact || _settings.DdaAutoCrop) && _ddaVerified && _backgroundCapture.DdaStreamActive && !_ddaCompact &&
            now - _lastMotionMs >= 300 && now - _lastAutoCropCheckMs >= 500)
        {
            _lastAutoCropCheckMs = now;
            BeginSnapshotCapture(_lastMonitor, new PixelRegion(_screenX, _screenY, _screenX + _pixelWidth, _screenY + _pixelHeight), "settled compact crop");
        }
        if (geometryElapsed >= 33 && now - _lastGeometryWarningMs >= 500)
        { _lastGeometryWarningMs = now; Trace("UI-SLOW", $"geometry={geometryElapsed:F1}ms; mailbox={drainElapsed:F1}ms; invalidated={_geometryInvalidated}; dda stage={_backgroundCapture.DdaStage}"); }
        bool refreshDue = (_snapshotOpenPending && !_snapshotCaptureInProgress) || SnapshotRefreshDue(now);
        bool ddaDue = !_ddaAttempted && _ddaProbe == null && !_ddaVerified && DdaRequested &&
            _settings.LiveWindowBackgroundRefresh && _settings.RefreshFps > 0 && _insideVerifiedMonitor &&
            _usingGpuPath && _allowDirectCapture && _captureProbe == null && !CanCapture && !SystemParameters.HighContrast &&
            _ddaRetry.Ready(now);
        bool requested = refreshDue || _forceNextRender || _geometryDirty || ddaDue;
        if (!CanCapture && !_snapshotActive && !requested)
        { _compositionIdle++; UpdateFpsSample(); return; }
        int fps = RenderingPolicy.EffectiveFps(_settings.RefreshFps, _usingGpuPath, _gpuRenderer.HasPendingLuminance);
        // The clock already enforces the rate. A second elapsed-time gate
        // would lose whole refresh opportunities to dispatcher jitter.
        if (fps == 0 && !requested)
        { _compositionPaced++; UpdateFpsSample(); return; }
        _compositionRendered++;
        long started = Stopwatch.GetTimestamp();
        try { RenderFrameNow(geometryCurrent: true); }
        finally
        {
            double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            _renderWallSum += elapsed; _renderWallMax = Math.Max(_renderWallMax, elapsed);
            UpdateFpsSample();
        }
    }

    private bool RefreshPhysicalGeometry()
    {
        if (_disposed || !_attached || !_logicalVisible || _window?.IsVisible != true || _rootBorder == null)
            return false;
        double now = _frameClock.Elapsed.TotalMilliseconds;
        if (_verifiedDdaOutputs.Count > 0 && !DdaProofCurrent)
        {
            ClearDdaCache("renderer device changed");
            ResetDda(retry: true, reason: "renderer device changed");
            _geometryInvalidated = true;
        }
        bool highContrast = SystemParameters.HighContrast;
        if (!RenderingPolicy.NeedsGeometrySample(_geometryInvalidated || highContrast != _geometryHighContrast,
            _geometryValid, now < _geometryAnimationUntil, now - _lastGeometrySampleMs))
        { _geometryCacheHits++; return true; }
        if (_rootBorder.ActualWidth < 2 || _rootBorder.ActualHeight < 2)
            return false;

        Point tl, br;
        try
        {
            tl = _rootBorder.PointToScreen(new Point(0, 0));
            br = _rootBorder.PointToScreen(new Point(_rootBorder.ActualWidth, _rootBorder.ActualHeight));
        }
        catch
        {
            return false;
        }

        _geometryValid = true; _geometryInvalidated = false; _geometryHighContrast = highContrast;
        _lastGeometrySampleMs = now; _geometrySamples++;
        int screenX = (int)Math.Round(tl.X);
        int screenY = (int)Math.Round(tl.Y);
        int pxW = Math.Max(2, (int)Math.Round(br.X - tl.X));
        int pxH = Math.Max(2, (int)Math.Round(br.Y - tl.Y));
        double dpiScale = pxW / Math.Max(1.0, _rootBorder.ActualWidth);
        bool geometryChanged = screenX != _screenX || screenY != _screenY || pxW != _pixelWidth || pxH != _pixelHeight;
        if (geometryChanged && _pixelWidth > 0 && _pixelHeight > 0)
        { _motionX = screenX - _screenX; _motionY = screenY - _screenY; _lastMotionMs = now; }
        _screenX = screenX; _screenY = screenY; _pixelWidth = pxW; _pixelHeight = pxH; _dpiScale = dpiScale;
        if (geometryChanged)
        {
            _ddaRetry.GeometryChanged(now);
            _ddaProbe?.CancelForMovement();
            if (!_snapshotOpenPending) RequestSnapshotRefresh("physical window bounds changed", RenderingPolicy.SnapshotMoveDebounceMs);
        }

        int centerX = screenX + pxW / 2, centerY = screenY + pxH / 2;
        var center = new PixelRegion(centerX, centerY, centerX + 1, centerY + 1);
        var monitor = _lastMonitor != IntPtr.Zero && _sampledMonitorBounds.Contains(center)
            ? _lastMonitor : Win32Interop.MonitorAt(centerX, centerY);
        if (monitor != _lastMonitor || _sampledMonitorBounds.IsEmpty)
            _sampledMonitorBounds = Win32Interop.TryGetMonitorInfo(monitor, out var sampled)
                ? new PixelRegion(sampled.Monitor.Left, sampled.Monitor.Top, sampled.Monitor.Right, sampled.Monitor.Bottom) : default;
        var windowRegion = new PixelRegion(screenX, screenY, screenX + pxW, screenY + pxH);
        bool keepDda = _ddaVerified && DdaCovers(windowRegion) && !highContrast;
        if (monitor != _lastMonitor)
        {
            Trace("MONITOR", $"{DescribeMonitor(_lastMonitor)} -> {DescribeMonitor(monitor)}; window={screenX},{screenY} {pxW}x{pxH}; DPI={dpiScale*96:F0}; dda={_ddaVerified}; probe={_ddaProbe != null}");
            if (!keepDda)
            {
                _captureGeneration++;
                _ddaPriorityUntil = now + RenderingPolicy.DdaPreferenceMs;
                _backgroundCapture.Stop();
                if (_desktopSnapshot?.IsGpu == true) ReplaceSnapshot(null);
            }
            _allowDirectCapture = true;
            _lastMonitor = monitor;
            if (keepDda)
            {
                CancelProbe(resetAttempt: true);
                _gdiExclusionVerified = false;
                _probeDetail = "Not run for this display.";
                Trace("DDA", "Retaining DXGI across verified outputs.");
            }
            else InvalidateProbe("monitor changed");
            _nativeFallback.Clear();
            _usingGpuPath = true;
            if (!_snapshotOpenPending && !CanCapture) RequestSnapshotRefresh("monitor changed", 0);
            geometryChanged = true;
        }

        bool wasInside = _insideVerifiedMonitor;
        _insideVerifiedMonitor = !_sampledMonitorBounds.IsEmpty && _sampledMonitorBounds.Contains(windowRegion);
        if (wasInside != _insideVerifiedMonitor) Trace("MONITOR", $"Single-output containment={_insideVerifiedMonitor}; window={windowRegion}");
        if (((!_insideVerifiedMonitor && !keepDda) || SystemParameters.HighContrast || CanCapture) && (_ddaVerified || _ddaProbe != null))
            ResetDda(retry: true, reason: $"containment={_insideVerifiedMonitor}; highContrast={SystemParameters.HighContrast}; otherCapture={CanCapture}");
        if (geometryChanged)
        {
            _geometryDirty = true;
            _forceNextRender = true;
            if (keepDda && _backgroundCapture.DdaStreamActive)
                BeginSnapshotCapture(monitor, windowRegion, "physical geometry update");
        }
        return true;
    }

    private void RenderFrameNow(bool geometryCurrent = false)
    {
        if (_disposed || !_attached || !_logicalVisible || _window is null || _rootBorder is null || !_window.IsVisible || _glassImage is null)
            return;

        _lastRenderMs = _frameClock.Elapsed.TotalMilliseconds;
        double callAge = _backgroundCapture.DdaCallAgeMs;
        if (_usingGpuPath && !SystemParameters.HighContrast && callAge >= RenderingPolicy.DdaStallWarningMs)
        {
            if (!_ddaStallHeld || _lastRenderMs - _lastStallWarningMs >= 1000)
            { _lastStallWarningMs = _lastRenderMs; Trace("DDA-STALL", $"In-flight stage={_backgroundCapture.DdaStage}; age={callAge:F1}ms; retaining last frame or tint"); }
            bool firstStall = !_ddaStallHeld;
            _ddaStallHeld = true;
            _forceNextRender = true;
            if (callAge > RenderingPolicy.TransitionHoldMs || !_gpuRenderer.HasPresentedSurface || _glassImage.Source == null)
            {
                if (firstStall || _glassImage.Source != null)
                    ApplySafeBackdrop("DXGI worker temporarily stalled; awaiting serial recovery.");
            }
            else { _renderHoldCount++; _holdingTransition = true; }
            return;
        }
        if (_ddaStallHeld) { _ddaStallHeld = false; _forceNextRender = true; Trace("DDA-STALL", "Worker returned; resuming presentation."); }
        if (!geometryCurrent && !RefreshPhysicalGeometry()) return;
        if (_gpuRenderer.ResetPending)
        {
            _gpuRenderer.Reset();
            if (_gpuRenderer.ResetPending) { _forceNextRender = true; return; }
        }
        bool force = _forceNextRender || _geometryDirty;
        _forceNextRender = false;
        _geometryDirty = false;

        force |= _geometryDirty || _forceNextRender;
        _geometryDirty = _forceNextRender = false;
        int screenX = _screenX, screenY = _screenY, pxW = _pixelWidth, pxH = _pixelHeight;
        double dpiScale = _dpiScale;
        var monitor = _lastMonitor;
        var windowRegion = new PixelRegion(screenX, screenY, screenX + pxW, screenY + pxH);
        DesktopSnapshot? snapshot = null;
        if (CanCapture)
        {
            if (_snapshotCaptureInProgress) _captureGeneration++;
            _backgroundCapture.Stop();
            _snapshotOpenPending = _snapshotRefreshPending = _preShowCapture = false;
            ReplaceSnapshot(null);
            _openingSnapshot = null;
        }
        else if (!SystemParameters.HighContrast)
        {
            // Reuse a verified exclusion before starting WGC on a known output.
            TryActivateCachedDda(windowRegion);
            TryStartDdaProbe(monitor, windowRegion);
            // A pre-show snapshot is valid for this opening only. A capture from
            // the previous close is never a substitute for the current desktop.
            if (_snapshotOpenPending && !_snapshotCaptureInProgress)
            {
                bool fresh = _desktopSnapshot is { } prepared && _preShowCapture &&
                    RenderingPolicy.CanUseSnapshot(prepared.Bounds, windowRegion, prepared.AgeSeconds, RenderingPolicy.PreShowMaxAgeSeconds);
                _snapshotOpenPending = false;
                _preShowCapture = false;
                if (!fresh) ReplaceSnapshot(null);
                _openingSnapshot = fresh ? _desktopSnapshot : null;
                // Even with a valid pre-show frame, start a window capture so scrolling
                // can be reflected without ever hiding the visible launcher.
                BeginSnapshotCapture(monitor, windowRegion, "open refresh");
                force = true;
            }
            else if (SnapshotRefreshDue(_lastRenderMs))
            {
                string reason = _snapshotRefreshPending ? _snapshotRefreshReason : "live auto-refresh";
                _snapshotRefreshPending = false;
                BeginSnapshotCapture(monitor, windowRegion, reason);
            }
            if (_desktopSnapshot is { IsMonitorWgc: true } && !HasMonitorCaptureExclusion()) ReplaceSnapshot(null);
            if (_desktopSnapshot is { } candidate && candidate.Bounds.Contains(windowRegion))
                snapshot = candidate;
            else if (_openingSnapshot is { } initial && initial.Bounds.Contains(windowRegion))
                snapshot = initial;

            // DDA is tested against the actual window before it may become a
            // source. Do not overlay two independent diagnostic markers.
            if (_ddaProbe == null && !_ddaVerified && !_snapshotCaptureInProgress && !PreferDda(_lastRenderMs) &&
                (_desktopSnapshot == null || !_desktopSnapshot.IsLive)) TryStartProbe(monitor);
        }
        else
        {
            if (_snapshotCaptureInProgress) _captureGeneration++;
            _backgroundCapture.Stop();
            _snapshotOpenPending = _snapshotRefreshPending = _preShowCapture = false;
            ReplaceSnapshot(null);
            _openingSnapshot = null;
        }
        _holdingTransition = false;
        if (snapshot != null || CanCapture || SystemParameters.HighContrast) _transitionStartedMs = double.NaN;
        else if (double.IsNaN(_transitionStartedMs)) _transitionStartedMs = _lastRenderMs;
        if (!CanCapture && snapshot == null && !SystemParameters.HighContrast &&
            RenderingPolicy.CanHoldMovingTransition(_lastOpticalMonitor == monitor || (_ddaVerified && DdaCovers(windowRegion)),
                _gpuRenderer.HasPresentedSurface && _glassImage.Source != null, _lastRenderMs - _transitionStartedMs))
        {
            // WPF keeps presenting the last completed surface while the next
            // composition warms up. No tint swap or GPU reset on a source change.
            _holdingTransition = true;
            _renderHoldCount++;
            _snapshotActive = true;
            SetBackend("Direct3D 11 Liquid Glass (transition hold)", _snapshotDetail);
            return;
        }
        _snapshotActive = snapshot != null;
        _displayedSnapshot = snapshot;
        if (!CanCapture && snapshot == null)
        {
            ApplySafeBackdrop(_affinityDetail + " " + _probeDetail + " " + _snapshotDetail +
                (_gdiExclusionVerified && !_insideVerifiedMonitor ? " Verified GDI is limited to one monitor." : ""));
            return;
        }

        // Keep the existing tint until an optical frame is actually presented.
        if (_usingGpuPath)
        {
            float sweepPos = _settings.RefreshFps == 0 ? -10.0f : ComputeSweepPosition();
            bool gpuOk = false;
            try
            {
                using var access = _gpuAccess.TryEnterUi();
                if (!access.Acquired)
                {
                    _gpuGateSkips++; _renderDeferredCount++;
                    _forceNextRender = force || _settings.RefreshFps == 0 || !_gpuRenderer.HasPresentedSurface || _glassImage.Source == null;
                    return;
                }
                gpuOk = _gpuRenderer.RenderFrame(screenX, screenY, pxW, pxH, dpiScale, sweepPos, _settings, force, gdiOnly: !_excludeFromCaptureOk, snapshot: snapshot, physicalMonitor: monitor,
                    asyncAllowed: _frameClock.Elapsed.TotalMilliseconds - _lastMotionMs >= 300, settingsRevision: _opticalSettingsRevision);
            }
            catch (Exception ex)
            {
                _gpuError = $"GPU render exception: {ex.Message} (0x{ex.HResult:X8})";
                Trace("GPU", _gpuError);
                _api.LogError(nameof(GlassController), _gpuError);
                _gpuRenderer.Reset();
                _usingGpuPath = false;
            }

            if (_gpuRenderer.RenderDeferred)
            {
                _renderDeferredCount++;
                _forceNextRender = _settings.RefreshFps == 0 || !gpuOk || _glassImage.Source == null;
                if (gpuOk && ReferenceEquals(_glassImage.Source, _gpuRenderer.ImageSource))
                    SetBackend("Direct3D 11 Liquid Glass", "Presentation deferred; last completed surface retained.");
                else SetBackend("Awaiting GPU presentation", "WPF surface busy; retaining current backdrop.");
                return;
            }
            if (gpuOk && _gpuRenderer.ImageSource.IsFrontBufferAvailable)
            {
                _nativeFallback.Clear();
                ReassertTransparentSurface();
                if (_glassImage.Opacity != 1) _glassImage.Opacity = 1;
                SetBackend("Direct3D 11 Liquid Glass", _gpuRenderer.CaptureBackend);
                if (_gpuRenderer.PresentedFrames != _lastPresentedFrames)
                {
                    _lastOpticalMonitor = monitor; _lastOpticalMs = _lastRenderMs;
                }
                else _renderNoChange++;
                RecordGpuFrame();
                if (_glassImage.Effect != null)
                    _glassImage.Effect = null;
                if (!ReferenceEquals(_glassImage.Source, _gpuRenderer.ImageSource))
                    _glassImage.Source = _gpuRenderer.ImageSource;
                return;
            }

            if (gpuOk) _gpuError = "D3DImage front buffer unavailable.";
            else if (!string.IsNullOrEmpty(_gpuRenderer.LastFailure)) _gpuError = _gpuRenderer.LastFailure;
            if (!_gpuRenderer.IsReady)
            {
                _usingGpuPath = false;
                _api.LogWarn(nameof(GlassController), "Switching to ps_2_0 ShaderEffect fallback.");
            }
            // A missing first frame must not leave the launcher blank.
        }

        // GPU-only frames have no CPU pixels. Request the compatibility capture
        // path instead of passing an empty array to the software blur.
        if (snapshot?.IsGpu == true)
        {
            if (snapshot.IsDda) { BlockAdapterTrial("optical presentation failed"); ClearDdaCache("DXGI optical presentation unavailable"); ResetDda(retry: false, reason: "DXGI optical presentation unavailable: " + _gpuError); _ddaDetail = "DXGI optical presentation unavailable; reverted to WGC."; }
            Trace("FALLBACK", $"GPU snapshot render failed; source={snapshot.Backend}; error={_gpuError}; ready={_gpuRenderer.IsReady}");
            _captureGeneration++;
            _backgroundCapture.Stop();
            ReplaceSnapshot(null);
            // A failed experimental DDA transfer must not disable the already
            // working WGC GPU-direct path.
            _allowDirectCapture = snapshot.IsDda;
            RequestSnapshotRefresh("GPU compatibility capture", 0);
            if (!SystemParameters.HighContrast && RenderingPolicy.CanHoldTransition(_lastOpticalMonitor == monitor,
                _gpuRenderer.HasPresentedSurface && _glassImage.Source != null, _lastRenderMs - _lastOpticalMs)) return;
            ApplySafeBackdrop("GPU-direct render unavailable; requesting CPU transfer. " + _gpuError);
            return;
        }
        // Limit the expensive CPU blur independently of GPU animation settings.
        if (!force && _settings.RefreshFps != 0 && _lastRenderMs - _lastCpuRenderMs < 1000.0 / 15 && _glassImage.Source == _fallbackCapture.Bitmap)
        {
            if (_fallbackEffect == null) _rootBorder.Background = new SolidColorBrush(GetTint());
            return;
        }
        _lastCpuRenderMs = _lastRenderMs;
        bool fallbackOk = snapshot != null
            ? _fallbackCapture.CaptureSnapshot(snapshot, windowRegion, _settings.BlurRadius * dpiScale)
            : _fallbackCapture.CaptureBehindWindow(_rootBorder, _settings.BlurRadius);
        if (fallbackOk && _fallbackCapture.Bitmap != null)
        {
            _nativeFallback.Clear();
            ReassertTransparentSurface();
            EnsureFallbackEffect();
            _glassImage.Opacity = _fallbackEffect != null ? 1 : 0.65;
            if (_fallbackEffect == null) _rootBorder.Background = new SolidColorBrush(GetTint());
            if (_fallbackEffect != null && !ReferenceEquals(_glassImage.Effect, _fallbackEffect))
                _glassImage.Effect = _fallbackEffect;
            if (!ReferenceEquals(_glassImage.Source, _fallbackCapture.Bitmap))
                _glassImage.Source = _fallbackCapture.Bitmap;
            ApplyFallbackEffectProperties();
            SetBackend(_fallbackEffect != null ? "WPF ShaderEffect (ps_2_0)" : "CPU blur without shader",
                string.Join(" ", new[] { snapshot?.Backend ?? "", _gpuError, _fallbackShaderError }).Trim());
            _lastFrameUtc = DateTimeOffset.UtcNow;
            UpdateFpsSample();
        }
        else ApplySafeBackdrop("GPU/WPF capture failed. " + _gpuError);
    }

    private void CaptureHiddenSnapshot(IntPtr preferredMonitor, string trigger)
    {
        if (_disposed || !_settings.Enabled || SystemParameters.HighContrast || _snapshotCaptureInProgress ||
            _hwnd == IntPtr.Zero || !Win32Interop.IsWindowCaptureHidden(_hwnd)) return;
        IntPtr monitor = preferredMonitor;
        if (monitor == IntPtr.Zero && Win32Interop.GetWindowRect(_hwnd, out var rect))
            monitor = Win32Interop.MonitorAt(rect.Left + (rect.Right - rect.Left) / 2, rect.Top + (rect.Bottom - rect.Top) / 2);
        // SHOWWINDOW and WINDOWPOSCHANGING can both describe the same opening.
        if ((_preShowCapture || ReferenceEquals(_desktopSnapshot, _openingSnapshot)) &&
            _desktopSnapshot is { IsLive: false } recent && recent.AgeSeconds < 0.2 &&
            Win32Interop.TryGetMonitorInfo(monitor, out var info) &&
            recent.Bounds == new PixelRegion(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom)) return;
        // Native pre-show hooks must capture before returning to Windows; all
        // visible refreshes use the worker instead.
        _lastSnapshotAttemptMs = _frameClock.Elapsed.TotalMilliseconds;
        ReplaceSnapshot(null);
        _snapshotCaptureInProgress = true;
        try
        {
            var captured = DesktopSnapshot.TryCapture(_hwnd, monitor, trigger, out string detail);
            _snapshotDetail = detail;
            if (captured != null) PublishSnapshot(captured, false);
        }
        catch (Exception ex) { _snapshotDetail = $"Pre-show capture failed: {ex.Message}"; }
        finally { _snapshotCaptureInProgress = false; }
        _preShowCapture = _desktopSnapshot != null;
        Trace("PRE-SHOW", $"{trigger}; captured={_preShowCapture}; {_snapshotDetail}");
    }

    private void ReplaceSnapshot(DesktopSnapshot? snapshot)
    {
        if (ReferenceEquals(_desktopSnapshot, snapshot)) return;
        var previous = _desktopSnapshot;
        _desktopSnapshot = snapshot;
        previous?.ReleaseGpu();
    }

    private void PublishSnapshot(DesktopSnapshot snapshot, bool unchanged)
    {
        _snapshotCount++;
        _lastSnapshotUtc = DateTimeOffset.UtcNow;
        if (_lastLoggedSnapshotBackend != snapshot.Backend)
        {
            Trace("SOURCE", $"{_lastLoggedSnapshotBackend} -> {snapshot.Backend}; bounds={snapshot.Bounds}; partial={snapshot.IsPartial}");
            _lastLoggedSnapshotBackend = snapshot.Backend;
        }
        if (snapshot.IsLive)
        {
            double now = _frameClock.Elapsed.TotalMilliseconds;
            _liveAcceptedTotal++;
            if (FrameTelemetry.Log.IsEnabled()) FrameTelemetry.Log.SourceAccepted(snapshot.FrameId, Stopwatch.GetTimestamp(), unchanged ? 1 : 0);
            _backgroundUpdates.Enqueue(now);
            TrimBackgroundRate(_backgroundUpdates, now);
            if (!unchanged) _backgroundChanges.Enqueue(now);
            TrimBackgroundRate(_backgroundChanges, now);
        }
        if (unchanged) return;
        ReplaceSnapshot(snapshot);
        _snapshotChanges++;
        _lastSnapshotChangedUtc = _lastSnapshotUtc;
        _forceNextRender = true;
    }

    private static void TrimBackgroundRate(Queue<double> samples, double now)
    {
        while (samples.Count > 0 && now - samples.Peek() >= 1000) samples.Dequeue();
    }

    private bool PreferDda(double now) =>
        DdaRequested && _settings.LiveWindowBackgroundRefresh && _settings.RefreshFps > 0 &&
        _usingGpuPath && _allowDirectCapture && !_ddaRetry.Exhausted && (!_ddaAttempted || _ddaProbe != null || _ddaVerified) &&
        RenderingPolicy.DeferWgc(false, true, now, _ddaPriorityUntil);

    private void BeginSnapshotCapture(IntPtr monitor, PixelRegion windowRegion, string trigger)
    {
        if (_snapshotCaptureInProgress || _hwnd == IntPtr.Zero || SystemParameters.HighContrast) return;
        TryActivateCachedDda(windowRegion);
        if (Win32Interop.IsWindowCaptureHidden(_hwnd) ||
            (!_ddaVerified && PreferDda(_frameClock.Elapsed.TotalMilliseconds)))
        { RequestSnapshotRefresh("await native show / preferred DXGI", 16); return; }
        _lastSnapshotAttemptMs = _frameClock.Elapsed.TotalMilliseconds;
        var display = monitor == _lastMonitor ? _sampledMonitorBounds : default;
        if (display.IsEmpty)
        {
            if (!Win32Interop.TryGetMonitorInfo(monitor, out var info)) return;
            display = new PixelRegion(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
        }
        if (!_ddaVerified && !display.Contains(windowRegion))
        {
            int x = Win32Interop.GetSystemMetrics(76), y = Win32Interop.GetSystemMetrics(77);
            display = new PixelRegion(x, y, x + Win32Interop.GetSystemMetrics(78), y + Win32Interop.GetSystemMetrics(79));
            if (!display.Contains(windowRegion)) { _snapshotDetail = "Launcher extends outside virtual desktop."; return; }
        }
        var region = RenderingPolicy.ClipCapture(windowRegion.Left, windowRegion.Top,
            windowRegion.Right - windowRegion.Left, windowRegion.Bottom - windowRegion.Top,
            RenderingPolicy.SnapshotPaddingPx, display);
        if (_ddaVerified)
        {
            var eligible = EligibleDdaOutputs();
            double motionAge = _frameClock.Elapsed.TotalMilliseconds - _lastMotionMs;
            int padding = (int)Math.Ceiling(Math.Clamp(_settings.BezelWidth * _dpiScale, 6.0, 80.0));
            var stable = RenderingPolicy.StableDdaRegion(windowRegion, display, _ddaCompact ? default : _ddaRequestedRegion, eligible, _physicalOutputs,
                motionAge < 150 ? _motionX : 0, motionAge < 150 ? _motionY : 0);
            var tight = RenderingPolicy.CompactDdaRegion(windowRegion, display, padding, eligible, _physicalOutputs);
            bool compact = motionAge >= 300 && (_settings.DdaCompact || (_settings.DdaAutoCrop && RenderingPolicy.PreferAutomaticCrop(stable, tight, motionAge)));
            region = compact ? tight : stable;
            if (compact && _settings.ExperimentalDirectRoi)
                region = RenderingPolicy.DirectRoiCrop(windowRegion, region, display, padding, eligible, _physicalOutputs);
            _ddaCompact = compact;
            _ddaRequestedRegion = region;
            var request = new DdaStreamRequest(_captureGeneration, windowRegion, region,
                eligible, _physicalOutputs, _settings.RefreshFps, _ddaRefreshRevision, _settings.DdaWait, compact, _settings.DdaSinglePoll, _settings.ExperimentalCompositionPacing, _settings.ExperimentalDirectRoi, _ddaProofModern);
            if (_backgroundCapture.UpdateDdaStream(request))
            {
                _snapshotRefreshPending = false;
                return;
            }
            if (_backgroundCapture.IsBusy) { RequestSnapshotRefresh("waiting for capture worker", 16); return; }
            using var access = _gpuAccess.TryEnterUi();
            if (!access.Acquired || _gpuRenderer.ResetPending) { RequestSnapshotRefresh("waiting for renderer access", 16); return; }
            var ddaDevice = _gpuRenderer.AcquireWindowCaptureDevice((windowRegion.Left + windowRegion.Right) / 2,
                (windowRegion.Top + windowRegion.Bottom) / 2);
            if (ddaDevice == null)
            {
                HandleSnapshotResult(new(null, false, "DXGI renderer device unavailable.", 0, true), _captureGeneration, _hwnd);
                return;
            }
            if (!_backgroundCapture.StartDdaStream(request, ddaDevice))
                RequestSnapshotRefresh("waiting for DXGI stream", 16);
            return;
        }
        if (_backgroundCapture.IsBusy) { RequestSnapshotRefresh("waiting for capture worker", 16); return; }
        using var wgcAccess = _gpuAccess.TryEnterUi();
        if (!wgcAccess.Acquired || _gpuRenderer.ResetPending) { RequestSnapshotRefresh("waiting for renderer access", 16); return; }
        _snapshotCaptureInProgress = true;
        long generation = _captureGeneration;
        IntPtr hwnd = _hwnd;
        try
        {
            var device = _usingGpuPath && _allowDirectCapture ? _gpuRenderer.AcquireWindowCaptureDevice((windowRegion.Left + windowRegion.Right) / 2,
                (windowRegion.Top + windowRegion.Bottom) / 2) : null;
            var task = _backgroundCapture.TryCaptureAsync(hwnd, windowRegion, region, trigger, _desktopSnapshot, _openingSnapshot,
                _settings.LiveWindowBackgroundRefresh && _settings.RefreshFps > 0, device,
                _settings.BackgroundSource == BackgroundSourceMode.MonitorGraphicsCapture ? monitor : IntPtr.Zero,
                _settings.ExperimentalWgcEvents, _settings.ExperimentalWgcModern, _settings.RefreshFps);
            if (task == null) { _snapshotCaptureInProgress = false; return; }
            _ = CompleteSnapshotCaptureAsync(task, generation, hwnd, _window!.Dispatcher);
        }
        catch (Exception ex)
        {
            _snapshotCaptureInProgress = false;
            _snapshotDetail = $"Capture start failed: {ex.Message}";
        }
    }

    private async Task CompleteSnapshotCaptureAsync(Task<BackgroundCaptureResult> task, long generation,
        IntPtr hwnd, Dispatcher dispatcher)
    {
        BackgroundCaptureResult result;
        try { result = await task.ConfigureAwait(false); }
        catch (Exception ex) { result = new BackgroundCaptureResult(null, false, $"Capture failed: {ex.Message}"); }
        if (dispatcher.HasShutdownStarted) { if (!result.Unchanged) result.Snapshot?.ReleaseGpu(); return; }
        await dispatcher.InvokeAsync(() =>
        {
            _snapshotCaptureInProgress = false;
            HandleSnapshotResult(result, generation, hwnd);
        }, DispatcherPriority.Render);
    }

    private void DrainDdaStream()
    {
        var packet = _backgroundCapture.TakeDdaPacket();
        if (packet != null) HandleSnapshotResult(packet.Result, packet.Generation, _hwnd);
    }

    private void HandleSnapshotResult(BackgroundCaptureResult result, long generation, IntPtr hwnd)
    {
            if (_logicalVisible && !_disposed) HookRenderingLoop();
            if (_disposed || _hwnd != hwnd ||
                !RenderingPolicy.CanAcceptCapture(generation, _captureGeneration, _logicalVisible, CanCapture))
            {
                if (!result.Unchanged) result.Snapshot?.ReleaseGpu();
                if (_frameClock.Elapsed.TotalMilliseconds - _lastDiscardMs >= 250)
                {
                    _lastDiscardMs = _frameClock.Elapsed.TotalMilliseconds;
                    Trace("CAPTURE", $"Discarded stale result; requested generation={generation}; requested hwnd=0x{hwnd.ToInt64():X}; visible={_logicalVisible}; CanCapture={CanCapture}; {result.Detail}");
                }
                if (_logicalVisible && !_disposed) _forceNextRender = true;
                return;
            }
            if (result.Snapshot is { IsMonitorWgc: true } && !HasMonitorCaptureExclusion())
            {
                if (!result.Unchanged) result.Snapshot.ReleaseGpu();
                if (_desktopSnapshot?.IsMonitorWgc == true) ReplaceSnapshot(null);
                RequestSnapshotRefresh("monitor WGC exclusion lost", 0);
                return;
            }
            if (result.Snapshot is { } incoming && !incoming.Bounds.Contains(new PixelRegion(_screenX, _screenY, _screenX + _pixelWidth, _screenY + _pixelHeight)))
            {
                if (!result.Unchanged) incoming.ReleaseGpu();
                if (_frameClock.Elapsed.TotalMilliseconds - _lastDiscardMs >= 250)
                {
                    _lastDiscardMs = _frameClock.Elapsed.TotalMilliseconds;
                    Trace("CAPTURE", $"Discarded geometry mismatch; snapshot={incoming.Bounds}; window={_screenX},{_screenY} {_pixelWidth}x{_pixelHeight}");
                }
                // A new crop is composed when its bounds change. Do not invalidate
                // a valid newer worker result just because an older frame arrived.
                if (incoming.IsDda && (_desktopSnapshot == null || !_desktopSnapshot.Bounds.Contains(new PixelRegion(_screenX, _screenY, _screenX + _pixelWidth, _screenY + _pixelHeight))))
                    _ddaRefreshRevision++;
                RequestSnapshotRefresh("latest window bounds", 0);
                return;
            }
            _snapshotDetail = result.Detail;
            _sampleWorkerCount++; _sampleWorkerSum += result.ElapsedMs; _sampleWorkerMax = Math.Max(_sampleWorkerMax, result.ElapsedMs);
            if (result.ElapsedMs > 33) _sampleSlowCount++;
            if ((result.DdaFailed || result.ElapsedMs > 50 || result.Snapshot == null) &&
                (_frameClock.Elapsed.TotalMilliseconds - _lastCaptureWarningMs >= 500 || result.DdaFailed))
            {
                _lastCaptureWarningMs = _frameClock.Elapsed.TotalMilliseconds;
                Trace("CAPTURE", $"result={(result.Snapshot == null ? "missing" : "ready")}; ddaFailed={result.DdaFailed}; elapsed={result.ElapsedMs:F1}ms; failures={_consecutiveCaptureFailures}; {result.Detail}");
            }
            if (_ddaVerified && (result.DdaFailed || (result.Snapshot == null && _consecutiveCaptureFailures >= 4)))
            {
                BlockAdapterTrial("capture failed");
                ClearDdaCache("DXGI capture failure");
                ResetDda(retry: false, reason: "capture failure: " + result.Detail);
                _ddaDetail = "DXGI unavailable; WGC restored. " + result.Detail;
                _consecutiveCaptureFailures = 0;
                _captureFailureSinceMs = double.NaN;
                RequestSnapshotRefresh("DXGI fallback to WGC", 0);
                _forceNextRender = true;
                return;
            }
            if (result.Snapshot != null)
            {
                _lastWorkerMs = result.ElapsedMs;
                _consecutiveCaptureFailures = 0;
                _captureFailureSinceMs = double.NaN;
                if (!result.Unchanged && result.Snapshot.IsDda)
                {
                    double age = result.Snapshot.AgeSeconds * 1000;
                    _deliveryCount++; _deliveryAgeSum += age; _deliveryAgeMax = Math.Max(_deliveryAgeMax, age);
                }
                PublishSnapshot(result.Snapshot, result.Unchanged);
            }
            else
            {
                _consecutiveCaptureFailures++;
                double now = _frameClock.Elapsed.TotalMilliseconds;
                if (double.IsNaN(_captureFailureSinceMs)) _captureFailureSinceMs = now;
                // Keep the last complete frame throughout a short transition.
                // Long failures must not keep showing stale application content.
                if (now - _captureFailureSinceMs > RenderingPolicy.TransitionHoldMs)
                    ReplaceSnapshot(_openingSnapshot);
                _forceNextRender = true;
            }
    }

    private Color GetTint() => _settings.StyleMode == GlassStyleMode.LightFrost
        ? Color.FromRgb(248, 248, 250) : Color.FromRgb(34, 34, 38);

    private void ApplySafeBackdrop(string reason)
    {
        _displayedSnapshot = null;
        _snapshotActive = false;
        _holdingTransition = false;
        if (_glassImage != null) { _glassImage.Source = null; _glassImage.Effect = null; _glassImage.Opacity = 1; }
        if (_rootBorder == null) return;
        var tint = SystemParameters.HighContrast ? SystemColors.WindowColor : GetTint();
        byte alpha = (byte)Math.Round(Math.Clamp(_settings.TintOpacity, 0.35, 0.85) * 255);
        _nativeFallback.Apply(_hwnd, tint, alpha);
        if (_backdropLayer != null) _backdropLayer.Radius = Math.Clamp(_settings.CornerRadius, 4, 30);
        _rootBorder.CornerRadius = new CornerRadius(Math.Clamp(_settings.CornerRadius, 4, 30));
        if (_window != null) _window.Background = Brushes.Transparent;
        bool translucent = _window?.AllowsTransparency == true || _nativeFallback.Mode != "WPF translucent tint";
        tint.A = SystemParameters.HighContrast || !translucent ? (byte)255 : alpha;
        if (_rootBorder.Background is not SolidColorBrush brush || brush.Color != tint)
            _rootBorder.Background = new SolidColorBrush(tint);
        SetBackend(tint.A == 255 ? "Opaque safety tint" : _nativeFallback.Mode,
            reason + " " + _nativeFallback.Detail);
        _presentedFps = 0;
    }

    private void RefreshCaptureAffinity()
    {
        bool previouslyExcluded = _excludeFromCaptureOk;
        _excludeFromCaptureOk = false;
        if (_hwnd == IntPtr.Zero) { _affinityDetail = "No HWND yet."; return; }
        if (!RenderingPolicy.SupportsCaptureExclusion(Environment.OSVersion.Version.Build))
        {
            _affinityDetail = "WDA_EXCLUDEFROMCAPTURE requires Windows 10 build 19041 or newer.";
            return;
        }
        bool success = Win32Interop.SetWindowDisplayAffinity(_hwnd, Win32Interop.WDA_EXCLUDEFROMCAPTURE);
        int error = success ? 0 : Marshal.GetLastWin32Error();
        _excludeFromCaptureOk = success;
        if (success)
        {
            if (Win32Interop.GetWindowDisplayAffinity(_hwnd, out uint value) && value != Win32Interop.WDA_EXCLUDEFROMCAPTURE)
            {
                _excludeFromCaptureOk = false;
                Win32Interop.SetWindowDisplayAffinity(_hwnd, Win32Interop.WDA_NONE);
                _affinityDetail = $"Unexpected display affinity 0x{value:X}.";
            }
            else _affinityDetail = "WDA_EXCLUDEFROMCAPTURE accepted.";
        }
        else _affinityDetail = $"SetWindowDisplayAffinity failed: Win32 {error} (0x{error:X8}).";
        Trace("AFFINITY", $"accepted={_excludeFromCaptureOk}; {_affinityDetail}");
        if (_excludeFromCaptureOk) InvalidateProbe("display affinity accepted");
        else if (previouslyExcluded) InvalidateProbe("display affinity lost");
    }

    private void TryActivateCachedDda(PixelRegion region)
    {
        if (_ddaVerified || _ddaProbe != null || _captureProbe != null || !DdaRequested ||
            !_settings.LiveWindowBackgroundRefresh || _settings.RefreshFps == 0 || !_allowDirectCapture || !_usingGpuPath ||
            !_logicalVisible || _window?.IsVisible != true || Win32Interop.IsWindowCaptureHidden(_hwnd) ||
            !DdaCovers(region) || SystemParameters.HighContrast || CanCapture) return;
        if (!Win32Interop.TrySetDdaExclusion(_hwnd, true))
        {
            ClearDdaCache("cached attribute reapply rejected");
            return;
        }
        _ddaVerified = _ddaAttempted = true;
        _ddaRetry.Complete(DdaProbeOutcome.Passed, _frameClock.Elapsed.TotalMilliseconds);
        _ddaDetail = "Cached launcher marker exclusion reapplied; visual correctness remains experimental.";
        Trace("DDA", $"Cached exclusion activated; actual={_verifiedDdaOutputs.Count}; eligible={EligibleDdaOutputs().Length}; adapter trial={DdaTrialEnabled}");
        _captureGeneration++;
        _backgroundCapture.Stop();
        _consecutiveCaptureFailures = 0;
        _captureFailureSinceMs = double.NaN;
        RequestSnapshotRefresh("cached DXGI exclusion", 0);
    }

    private void TryStartDdaProbe(IntPtr monitor, PixelRegion region)
    {
        string blocked = !DdaRequested ? "DXGI disabled or alternate source selected" :
            !_settings.LiveWindowBackgroundRefresh || _settings.RefreshFps == 0 ? "live capture disabled" :
            _ddaVerified ? "already active" : _ddaProbe != null ? "probe in progress" :
            _ddaAttempted ? "attempt exhausted/rejected; retry or monitor change required" :
            _captureProbe != null ? "GDI probe in progress" : _hostGrid == null ? "no host grid" :
            !_insideVerifiedMonitor ? "window spans unverified outputs" : !_logicalVisible ? "logically hidden" :
            !_usingGpuPath ? "GPU renderer unavailable" : !_allowDirectCapture ? "GPU-direct disabled" :
            _window?.IsVisible != true ? "WPF hidden" : Win32Interop.IsWindowCaptureHidden(_hwnd) ? "native hidden/cloaked" :
            SystemParameters.HighContrast ? "high contrast" : CanCapture ? "other capture exclusion available" :
            !_ddaRetry.Ready(_frameClock.Elapsed.TotalMilliseconds) ? "waiting for stable bounds / retry cooldown" : "";
        if (blocked != "")
        {
            if (_lastDdaBlocked != blocked)
            {
                _lastDdaBlocked = blocked;
                Trace("DDA-GATE", $"Probe not started: {blocked}; attempted={_ddaAttempted}; active={_ddaVerified}; last={_ddaDetail}");
            }
            return;
        }
        using var access = _gpuAccess.TryEnterUi();
        if (!access.Acquired || _gpuRenderer.ResetPending) return;
        _lastDdaBlocked = "";
        _ddaAttempted = true;
        Trace("DDA", $"Probe starting; monitor={DescribeMonitor(monitor)}; bounds={region}");
        if (!RenderingPolicy.SupportsDdaExclusion(Environment.OSVersion.Version.Build))
        { CompleteDdaProbeFailure(DdaProbeOutcome.Rejected, "WCA_EXCLUDED_FROM_DDA requires Windows 10 build 16299 or later."); return; }
        var device = _gpuRenderer.AcquireWindowCaptureDevice((region.Left + region.Right) / 2, (region.Top + region.Bottom) / 2);
        if (device == null)
        {
            CompleteDdaProbeFailure(DdaProbeOutcome.Inconclusive, "No shared GPU device for the DXGI probe.");
            return;
        }
        int probeDeviceGeneration = _gpuRenderer.DeviceInitializations;
        _ddaDetail = "Testing DXGI positive control and exclusion on the actual launcher.";
        try
        {
            _ddaProbe = new DdaExclusionProbe(_hostGrid!, _hwnd, device, _journal, (outcome, detail, modern) =>
            {
                _ddaProbe = null;
                if (outcome != DdaProbeOutcome.Passed)
                {
                    CompleteDdaProbeFailure(outcome, detail);
                    return;
                }
                _ddaDetail = detail;
                _ddaVerified = true;
                _ddaRetry.Complete(outcome, _frameClock.Elapsed.TotalMilliseconds);
                Trace("DDA", $"Probe completed; outcome={outcome}; {detail}");
                if (monitor != _lastMonitor || !_logicalVisible || !DdaRequested || CanCapture ||
                    !_gpuRenderer.IsReady || probeDeviceGeneration != _gpuRenderer.DeviceInitializations)
                { ResetDda(retry: true, reason: "probe completed for obsolete window/monitor/settings"); return; }
                if (!Win32Interop.TryGetMonitorInfo(monitor, out var verified))
                { ResetDda(retry: true, reason: "verified output disappeared"); return; }
                if (_verifiedDdaOutputs.Count > 0 && _ddaProofModern != modern) ClearDdaCache("duplication API changed");
                _verifiedDdaOutputs.Add(new PixelRegion(verified.Monitor.Left, verified.Monitor.Top, verified.Monitor.Right, verified.Monitor.Bottom));
                _ddaProofDeviceGeneration = probeDeviceGeneration; _ddaProofModern = modern;
                _ddaCompatibleOutputs = DdaTrialEnabled ? _gpuRenderer.GetDdaCompatibleOutputs() : Array.Empty<PixelRegion>();
                var eligible = EligibleDdaOutputs();
                Trace("DDA-SCOPE", $"Actual marker proof={_verifiedDdaOutputs.Count}; eligible={eligible.Length}/{_physicalOutputs.Length}; adapter trial={DdaTrialEnabled}; other outputs not individually proven");
                _captureGeneration++;
                _backgroundCapture.Stop();
                _consecutiveCaptureFailures = 0;
                _captureFailureSinceMs = double.NaN;
                RequestSnapshotRefresh("experimental DXGI marker exclusion", 0);
                _api.LogInfo(nameof(GlassController), "DXGI exclusion: " + detail);
                _forceNextRender = true;
            }, _settings.ExperimentalDuplicateOutput1);
        }
        catch (Exception ex)
        {
            device.Dispose();
            CompleteDdaProbeFailure(DdaProbeOutcome.Inconclusive, "DXGI probe startup failed: " + ex.Message);
        }
    }

    private void CompleteDdaProbeFailure(DdaProbeOutcome outcome, string detail)
    {
        _ddaDetail = detail;
        _ddaVerified = false;
        double now = _frameClock.Elapsed.TotalMilliseconds;
        _ddaRetry.Complete(outcome, now);
        _ddaAttempted = _ddaRetry.Exhausted;
        _lastDdaBlocked = "";
        Trace("DDA", $"Probe completed; outcome={outcome}; failures={_ddaRetry.Failures}/{DdaProbeRetry.MaximumFailures}; retryBlocked={_ddaAttempted}; wait={_ddaRetry.WaitMs(now):F0}ms; {detail}");
        _api.LogInfo(nameof(GlassController), "DXGI exclusion: " + detail);
        _forceNextRender = true;
    }

    private void ResetDda(bool retry, string reason = "state invalidated")
    {
        if (_ddaAttempted || _ddaVerified || _ddaProbe != null)
            Trace("DDA", $"Reset; reason={reason}; retry={retry}; attempted={_ddaAttempted}; active={_ddaVerified}; probing={_ddaProbe != null}; last={_ddaDetail}");
        _ddaProbe?.Dispose(); _ddaProbe = null;
        if (_ddaVerified)
        {
            if (retry) _ddaPriorityUntil = _frameClock.Elapsed.TotalMilliseconds + RenderingPolicy.DdaPreferenceMs;
            _ddaVerified = false;
            _ddaRequestedRegion = default; _ddaCompact = false;
            _captureGeneration++;
            _backgroundCapture.Stop();
            if (_desktopSnapshot?.IsDda == true) ReplaceSnapshot(null);
            bool cleared = Win32Interop.TrySetDdaExclusion(_hwnd, false);
            Trace("DDA", $"Clear WCA_EXCLUDED_FROM_DDA accepted={cleared}");
            if (!cleared)
                _api.LogWarn(nameof(GlassController), "Could not clear experimental DXGI exclusion on the launcher HWND.");
        }
        if (retry)
        {
            _ddaAttempted = false;
            _ddaRetry.Reset(_frameClock.Elapsed.TotalMilliseconds);
        }
        _lastDdaBlocked = "";
    }

    private void TryStartProbe(IntPtr monitor)
    {
        if (ExplicitWgc || _probeAttempted || _captureProbe != null || _hostGrid == null || _window?.IsVisible != true ||
            !_insideVerifiedMonitor || !Win32Interop.IsLayered(_hwnd) || SystemParameters.HighContrast)
            return;
        _probeAttempted = true;
        _probeMonitor = monitor;
        _probeDetail = "Checking whether GDI SRCCOPY omits this layered launcher window.";
        _captureProbe = new LayeredCaptureProbe(_hostGrid, (verified, detail) =>
        {
            _captureProbe = null;
            _gdiExclusionVerified = verified && _probeMonitor == _lastMonitor;
            _probeDetail = detail;
            Trace("GDI", $"verified={_gdiExclusionVerified}; {detail}");
            _api.LogInfo(nameof(GlassController), "Layered GDI probe: " + detail);
            if (_gdiExclusionVerified)
            {
                _captureGeneration++;
                _backgroundCapture.Stop();
                _snapshotActive = false;
                _nativeFallback.Clear();
                _gpuRenderer.Reset();
                _usingGpuPath = true;
            }
            _forceNextRender = true;
        });
    }

    private void CancelProbe(bool resetAttempt)
    {
        if (_captureProbe == null) return;
        _captureProbe.Dispose();
        _captureProbe = null;
        if (resetAttempt) { _probeAttempted = false; _probeDetail = "Probe canceled; will retry on next open."; }
    }

    private void InvalidateProbe(string reason = "state invalidated")
    {
        ResetDda(retry: true, reason: reason);
        CancelProbe(resetAttempt: false);
        _probeAttempted = false;
        _gdiExclusionVerified = false;
        _insideVerifiedMonitor = false;
        _probeMonitor = IntPtr.Zero;
        _probeDetail = "Not run for this display.";
    }

    private void SetBackend(string mode, string detail)
    {
        if (!string.Equals(_activeBackend, mode, StringComparison.Ordinal))
        {
            Trace("RENDERER", $"{_activeBackend} -> {mode}; {detail}");
            _api.LogInfo(nameof(GlassController), $"Renderer: {mode}; {detail}");
        }
        _activeBackend = mode;
        _backendDetail = detail;
    }

    private void RecordGpuFrame()
    {
        long frames = _gpuRenderer.PresentedFrames;
        if (frames != _lastPresentedFrames)
        {
            _fpsFrames += (int)Math.Max(0, frames - _lastPresentedFrames);
            long sourceId = _gpuRenderer.LastPresentedFrameId;
            if (sourceId > 0)
            {
                if (sourceId > _lastPresentedSourceId) _uniqueSourceFrames++;
                else _repeatedSourceFrames++;
                _lastPresentedSourceId = Math.Max(sourceId, _lastPresentedSourceId);
            }
            long nowQpc = Stopwatch.GetTimestamp();
            if (_lastPresentationQpc > 0) _presentationIntervals.Add(Stopwatch.GetElapsedTime(_lastPresentationQpc, nowQpc).TotalMilliseconds);
            _lastPresentationQpc = nowQpc;
            if (FrameTelemetry.Log.IsEnabled()) FrameTelemetry.Log.WpfSubmitted(_gpuRenderer.LastPresentedFrameId, nowQpc, frames);
            long present = _gpuRenderer.LastPresentedSourceAt;
            if (present > 0 && present <= nowQpc) _sourceAge.Add(Stopwatch.GetElapsedTime(present, nowQpc).TotalMilliseconds);
            _lastFrameUtc = DateTimeOffset.UtcNow;
            _lastPresentedFrames = frames;
        }
    }

    private void RefreshDisplayRates()
    {
        _displayRates = Win32Interop.DescribeDisplayModes();
        Interlocked.Increment(ref _dwmTopologyRevision);
        Trace("DISPLAY-RATE", _displayRates);
    }

    private int _dwmSampling;
    private void SampleDwm()
    {
        if (Interlocked.CompareExchange(ref _dwmSampling, 1, 0) != 0) return;
        // DWM timing is diagnostic only. Never let a synchronous compositor call block the presentation callback.
        _ = Task.Run(() =>
        {
            long started = Stopwatch.GetTimestamp();
            int revision = Volatile.Read(ref _dwmTopologyRevision);
            try
            {
                if (!Win32Interop.TryGetDwmTiming(out var sample))
                { _lastDwmSampleQpc = 0; Volatile.Write(ref _dwmRate, "DWM timing unavailable"); return; }
                double composeHz = sample.ComposeDenominator == 0 ? 0 : (double)sample.ComposeNumerator / sample.ComposeDenominator;
                double refreshHz = sample.RefreshDenominator == 0 ? 0 : (double)sample.RefreshNumerator / sample.RefreshDenominator;
                long sampledAt = Stopwatch.GetTimestamp();
                double elapsedSeconds = _lastDwmSampleQpc == 0 ? 0 : Stopwatch.GetElapsedTime(_lastDwmSampleQpc, sampledAt).TotalSeconds;
                bool comparable = revision == _lastDwmTopologyRevision && elapsedSeconds > 0;
                string frames = comparable && _lastDwmFrame is ulong frame && sample.Frame >= frame ? ((sample.Frame - frame) / elapsedSeconds).ToString("F1") : "n/a";
                string refreshes = comparable && _lastDwmRefresh is ulong refresh && sample.Refresh >= refresh ? ((sample.Refresh - refresh) / elapsedSeconds).ToString("F1") : "n/a";
                _lastDwmSampleQpc = sampledAt; _lastDwmFrame = sample.Frame; _lastDwmRefresh = sample.Refresh; _lastDwmTopologyRevision = revision;
                Volatile.Write(ref _dwmRate, $"system compose nominal={composeHz:F1}Hz; refresh nominal={refreshHz:F1}Hz; system composition counter/s={frames}; composition refresh counter/s={refreshes}; off-UI query={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}ms");
            }
            catch (Exception ex) { Volatile.Write(ref _dwmRate, "DWM timing unavailable: " + ex.GetType().Name); }
            finally
            {
                double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (elapsed >= 33) _journal.Write("DWM-SLOW", $"off-UI timing query={elapsed:F1}ms");
                Volatile.Write(ref _dwmSampling, 0);
            }
        });
    }

    private void ResetPacingCounters()
    {
        _compositionTicks = _compositionDuplicates = _compositionIdle = _compositionPaced = _compositionRendered = _pulseTicks = 0;
        _lastPulseRequests = _presentationPulse?.Requests ?? 0;
        _lastPulseCoalesced = _presentationPulse?.Coalesced ?? 0;
        _lastDdaDesktopFrames = _backgroundCapture.DdaDesktopFrames;
        _lastDdaAccumulated = _backgroundCapture.DdaAccumulatedFrames;
        _lastDdaTimeouts = _backgroundCapture.DdaTimeouts;
        _lastDdaPointerOnly = _backgroundCapture.DdaPointerOnly;
        _lastDdaRelevant = _backgroundCapture.DdaRelevantFrames;
        _renderNoChange = _renderDeferredCount = _renderHoldCount = 0;
        _renderWallSum = _renderWallMax = 0;
        _deliveryCount = 0; _deliveryAgeSum = _deliveryAgeMax = 0;
        _geometrySamples = _geometryCacheHits = 0;
        _pipelineSamples = 0; _geometryMs = _drainMs = _geometryMax = _drainMax = 0;
        _lastLiveAcceptedTotal = _liveAcceptedTotal;
        _lastStreamPolls = _backgroundCapture.StreamSamples;
        _lastStreamProduced = _backgroundCapture.StreamProduced;
        _lastStreamDropped = _backgroundCapture.StreamDropped;
        _lastGpuGateSkips = _gpuGateSkips;
        _uniqueSourceFrames = _repeatedSourceFrames = 0;
        _previousGpuWork = _gpuRenderer.WorkCounters;
        _previousCaptureWork = _backgroundCapture.DdaCaptureWork;
        _previousWgcWork = _backgroundCapture.WgcCopyWork;
        _previousWgcArrivals = _backgroundCapture.WgcArrivals; _previousWgcFrames = _backgroundCapture.WgcFrames;
        _previousPresentationDeferrals = _gpuRenderer.PresentationDeferrals;
        _previousPreflightSkips = _gpuRenderer.PresentationPreflightSkips;
        _previousAsyncPresented = _gpuRenderer.AsyncPresentedFrames;
        _previousRoiFrames = _backgroundCapture.DirectRoiFrames;
    }

    internal void StartBenchmark(string query, int cycles = 1, bool full = false, bool sources = false, bool optics = false, bool quick = false, bool replaceExisting = false, string? screening = null, string[]? confirmation = null)
    {
        // Run after Flow has finished executing the selected search result.
        Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed) return;
            if (HasBenchmark && !(quick && replaceExisting))
            {
                _api.ShowMsgError("Liquid Glass Pro", "An unfinished benchmark exists. Resume it or explicitly stop it before starting another profile.");
                return;
            }
            _benchmarkQuery = query;
            if (!EnsureBenchmarkUi())
            {
                _api.ShowMsgError("Liquid Glass Pro", "Cannot locate the launcher query box. Benchmark was not started.");
                return;
            }
            if (!_settings.Enabled || _settings.RefreshFps != 60 || !_settings.LiveWindowBackgroundRefresh || (!quick && !sources && !optics && !DdaRequested))
            {
                _benchmarkStatus = quick || sources || optics ? "Requires live background and 60 FPS" : "Requires Auto / DXGI, live background and 60 FPS";
                _api.ShowMsgError("Liquid Glass Pro", _benchmarkStatus);
                return;
            }
            if (quick && replaceExisting && HasBenchmark)
            {
                if (_benchmark != null) CancelBenchmark("replaced by new quick run", true);
                else ClearBenchmarkCheckpoint();
            }
            _benchmarkOriginal = _settings;
            _benchmarkContext = BenchmarkHistory.ContextKey(_settings, sources, optics, quick);
            _benchmark = new PerformanceBenchmark(_frameClock.Elapsed.TotalMilliseconds, cycles, sources, optics, quick, screening, confirmation);
            _benchmarkFull = full;
            _benchmarkWindow = _benchmarkStageWindow = _benchmarkMonitorBounds = default;
            _benchmarkDpi = 0; _benchmarkAdapter = ""; _benchmarkRelocated = false; _benchmarkResults = ""; _benchmarkReport = "Running";
            _benchmarkModeApplied = false;
            _benchmarkStatus = "Preparing benchmark…";
            _benchmark.Pause();
            SaveBenchmarkCheckpoint();
            SelectBenchmarkQuery();
        }));
    }

    internal void StopBenchmark() => RunOnUi(() =>
    {
        if (_benchmark != null) CancelBenchmark("stopped by user", true);
        else { _savedBenchmark = null; ClearBenchmarkCheckpoint(); }
    });

    internal void RequestBenchmarkPause() => RunOnUi(() => PauseBenchmark("paused by user"));

    internal void RequestBenchmarkResume(string query) => Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
    {
        if (_disposed) return;
        if (_benchmark == null && _savedBenchmark is { } saved)
        {
            if (saved.Context != BenchmarkHistory.ContextKey(_settings, saved.State.Sources, saved.State.Optics, saved.State.Quick))
            {
                _api.ShowMsgError("Liquid Glass Pro", "Saved benchmark settings differ. Restore the original settings or stop the saved session.");
                return;
            }
            if (!EnsureBenchmarkUi()) return;
            _benchmark = PerformanceBenchmark.Restore(saved.State, _frameClock.Elapsed.TotalMilliseconds);
            if (_benchmark == null) return;
            _benchmarkOriginal = _settings; _benchmarkContext = saved.Context; _benchmarkFull = saved.Full;
            _benchmarkWindow = saved.Window; _benchmarkStageWindow = saved.StageWindow;
            _benchmarkMonitorBounds = saved.MonitorBounds; _benchmarkDpi = saved.Dpi; _benchmarkAdapter = saved.Adapter;
            _benchmarkRelocated = saved.Relocated; _benchmarkResults = saved.Results;
            _benchmarkModeApplied = false;
        }
        if (_benchmark == null)
        {
            _api.ShowMsgError("Liquid Glass Pro", "No benchmark to resume.");
            return;
        }
        if (_benchmarkContext != BenchmarkHistory.ContextKey(_benchmarkOriginal ?? _settings, _benchmark.Sources, _benchmark.Optics, _benchmark.Quick))
        {
            _api.ShowMsgError("Liquid Glass Pro", "Benchmark settings differ. Restore the original settings or stop the session.");
            return;
        }
        _benchmarkQuery = query;
        SelectBenchmarkQuery();
    }));

    private void SaveBenchmarkCheckpoint()
    {
        if (_benchmark == null || _benchmark.CompletedStages != _benchmark.Index) return;
        _savedBenchmark = BenchmarkHistory.CreateSession(_benchmarkContext, _benchmarkFull,
            _benchmarkWindow, _benchmarkStageWindow, _benchmarkMonitorBounds, _benchmarkDpi,
            _benchmarkRelocated, _benchmarkResults, _benchmark,
            _benchmarkOriginal != null && BenchmarkHistory.ContextKey(_benchmarkOriginal, _benchmark.Sources, _benchmark.Optics, _benchmark.Quick) == _benchmarkContext
                ? _benchmarkOriginal : _savedBenchmark?.OriginalSettings, _benchmarkAdapter);
        _checkpointWriter.Publish(_savedBenchmark);
        _lastCheckpointMs = _frameClock.Elapsed.TotalMilliseconds;
    }

    private void ClearBenchmarkCheckpoint()
    {
        _savedBenchmark = null;
        _checkpointWriter.Publish(null);
    }

    private void SelectBenchmarkQuery()
    {
        _benchmarkAwaitingQuery = true;
        _benchmarkQueryDeadline = _frameClock.Elapsed.TotalMilliseconds + 3000;
        if (_benchmark is { Quick: true } screeningRun) _quickDeadline = _frameClock.Elapsed.TotalMilliseconds + screeningRun.LimitSeconds * 1000;
        try { _api.ChangeQuery(_benchmarkQuery, true); }
        catch (Exception ex)
        {
            PauseBenchmark("could not select benchmark query");
            Trace("BENCHMARK", ex.Message);
            return;
        }
        UpdateBenchmarkUi();
    }

    private PixelRegion BenchmarkBounds => new(_screenX, _screenY, _screenX + _pixelWidth, _screenY + _pixelHeight);

    private bool BenchmarkGeometryCompatible(PixelRegion bounds) =>
        !bounds.IsEmpty && !_sampledMonitorBounds.IsEmpty &&
        (_benchmarkWindow.IsEmpty ||
            (_benchmarkWindow.Right - _benchmarkWindow.Left == bounds.Right - bounds.Left &&
             _benchmarkWindow.Bottom - _benchmarkWindow.Top == bounds.Bottom - bounds.Top &&
             _benchmarkMonitorBounds == _sampledMonitorBounds && Math.Abs(_benchmarkDpi - _dpiScale) < .001));

    private bool EnsureBenchmarkUi()
    {
        if (_window == null || _hostGrid == null) return false;
        if (_benchmarkQueryBox == null)
        {
            _benchmarkQueryBox = _window.FindName("QueryTextBox") as TextBox ??
                FindChildByName<TextBox>(_window, "QueryTextBox");
            if (_benchmarkQueryBox == null) return false;
            _benchmarkQueryBox.TextChanged += OnBenchmarkQueryChanged;
        }
        if (_benchmarkLayer == null)
        {
            _benchmarkLabel = new TextBlock { Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis };
            var badge = new Border
            {
                Child = _benchmarkLabel, Background = new SolidColorBrush(Color.FromArgb(235, 32, 37, 46)),
                Padding = new Thickness(9, 5, 9, 5), CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(8, 8, 14, 8), MaxWidth = 390, IsHitTestVisible = false
            };
            _benchmarkLayer = new ZeroLayoutBackdropLayer { Child = badge, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            Panel.SetZIndex(_benchmarkLayer, 10);
            _hostGrid.Children.Add(_benchmarkLayer);
        }
        return true;
    }

    private void RemoveBenchmarkUi()
    {
        if (_benchmarkQueryBox != null) _benchmarkQueryBox.TextChanged -= OnBenchmarkQueryChanged;
        if (_benchmarkLayer != null) _hostGrid?.Children.Remove(_benchmarkLayer);
        _benchmarkQueryBox = null; _benchmarkLayer = null; _benchmarkLabel = null;
        _benchmarkQuery = _benchmarkStatus = "";
    }

    private void OnBenchmarkQueryChanged(object sender, TextChangedEventArgs e)
    {
        if (_benchmarkQueryCheckQueued || _window == null) return;
        _benchmarkQueryCheckQueued = true;
        // A hide operation may clear the query before the host visibility
        // notification. Inspect final visibility after the input event.
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _benchmarkQueryCheckQueued = false;
            if (!_disposed) UpdateBenchmarkUi();
        }));
    }

    private bool BenchmarkVisible => _logicalVisible && _window?.IsVisible == true &&
        _api.IsMainWindowVisible() && !Win32Interop.IsWindowCaptureHidden(_hwnd);

    private bool BenchmarkQueryMatches => _benchmarkQueryBox != null &&
        PerformanceBenchmark.MatchesQuery(_benchmarkQueryBox.Text, _benchmarkQuery);

    private void PauseBenchmark(string reason = "window hidden", bool restoreRendering = true)
    {
        var benchmark = _benchmark;
        if (benchmark == null) return;
        bool wasArmed = _benchmarkAwaitingQuery;
        _benchmarkAwaitingQuery = false;
        if (benchmark.Paused && !wasArmed) return;
        bool restore = !benchmark.Paused || _benchmarkModeApplied;
        benchmark.Pause();
        _benchmarkModeApplied = false;
        if (restore)
        {
            _benchmarkApplying = true;
            try
            {
                if (restoreRendering) UpdateSettings(_benchmarkOriginal!);
                else _settings = _benchmarkOriginal!;
            }
            finally { _benchmarkApplying = false; }
        }
        if (!ReferenceEquals(_benchmark, benchmark)) return;
        _benchmarkStatus = $"Paused · {benchmark.Index + 1}/{benchmark.TotalStages} · {benchmark.MeasurementRemaining}s left";
        _benchmarkReport = benchmark.TimerStatus(_frameClock.Elapsed.TotalMilliseconds, false, false, null) + $" · Paused ({reason})" + Environment.NewLine + _benchmarkResults;
        if (_benchmarkLayer != null) _benchmarkLayer.Visibility = Visibility.Collapsed;
        SaveBenchmarkCheckpoint();
        Trace("BENCHMARK", $"Paused ({reason}): stage {benchmark.Index + 1}; measured={benchmark.MeasuredSeconds:F1}s; original settings restored.");
        RefreshPausedBenchmark(benchmark);
    }

    private void RefreshPausedBenchmark(PerformanceBenchmark benchmark)
    {
        _window?.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_disposed || !ReferenceEquals(_benchmark, benchmark) || !BenchmarkPaused || !BenchmarkVisible || !BenchmarkQueryMatches) return;
            try { _api.ChangeQuery(_benchmarkQuery, true); }
            catch (Exception ex) { Trace("BENCHMARK", "Pause result refresh failed: " + ex.GetType().Name); }
        }));
    }

    private string _benchmarkResults = "";

    private void UpdateBenchmarkUi()
    {
        if (_benchmarkLayer == null || _benchmarkLabel == null) return;
        bool visible = BenchmarkVisible, matches = BenchmarkQueryMatches;
        var benchmark = _benchmark;
        double now = _frameClock.Elapsed.TotalMilliseconds;
        if (benchmark != null)
        {
            if (benchmark.Quick && (!benchmark.Paused || _benchmarkAwaitingQuery) && now >= _quickDeadline)
            {
                if (benchmark.MeasuredSeconds > 0 && benchmark.CompletedStages == benchmark.Index)
                {
                    benchmark.MarkFallback("quick deadline interrupted stage");
                    _benchmarkResults += $"Timed-out stage {benchmark.Index + 1}/{benchmark.TotalStages}; " + benchmark.CompleteStage() + Environment.NewLine;
                }
                CancelBenchmark(benchmark.CompletedStages == benchmark.TotalStages ? "complete" : "quick time limit", BenchmarkVisible);
                return;
            }
            var action = PerformanceBenchmark.DecideQuery(visible, matches, benchmark.Paused,
                _benchmarkAwaitingQuery, now >= _benchmarkQueryDeadline);
            if (action == PerformanceBenchmark.QueryAction.Pause) PauseBenchmark(visible ? "query changed" : "window hidden");
            else if (action == PerformanceBenchmark.QueryAction.Cancel)
            {
                PauseBenchmark("benchmark query could not be selected");
            }
            else if (action is PerformanceBenchmark.QueryAction.Resume or PerformanceBenchmark.QueryAction.Continue)
            {
                var bounds = BenchmarkBounds;
                bool validGeometry = !bounds.IsEmpty && !_sampledMonitorBounds.IsEmpty;
                bool compatible = BenchmarkGeometryCompatible(bounds);
                bool settled = now - _lastMotionMs >= (benchmark.Quick ? PerformanceBenchmark.QuickGeometrySettleMs : 300);
                if (!_benchmarkAdvanceQueued && !_benchmarkModeApplied && validGeometry && settled && (benchmark.Quick || benchmark.Sources || benchmark.Optics || _ddaVerified))
                {
                    bool adapterChanged = _benchmarkAdapter.Length > 0 && !string.Equals(_benchmarkAdapter, _gpuRenderer.AdapterName, StringComparison.Ordinal);
                    if (!compatible || adapterChanged || (!_benchmarkStageWindow.IsEmpty && _benchmarkStageWindow != bounds))
                    {
                        benchmark.RestartStage(now);
                        Trace("BENCHMARK", "Geometry changed; restarting only the incomplete stage.");
                    }
                    if ((!benchmark.Quick || benchmark.CompletedStages > 0) && !_benchmarkWindow.IsEmpty && (!compatible || adapterChanged || _benchmarkWindow != bounds)) _benchmarkRelocated = true;
                    _benchmarkAdapter = _gpuRenderer.AdapterName;
                    _benchmarkWindow = _benchmarkStageWindow = bounds;
                    _benchmarkMonitorBounds = _sampledMonitorBounds; _benchmarkDpi = _dpiScale;
                    compatible = true;
                    if (!ApplyBenchmarkMode()) return;
                    now = _frameClock.Elapsed.TotalMilliseconds;
                    benchmark.Resume(now);
                    _benchmarkModeApplied = true;
                    _benchmarkAwaitingQuery = false;
                }
                string step = $"{benchmark.Index + 1}/{benchmark.TotalStages} · {benchmark.Current.Name}";
                if (!compatible && _benchmarkModeApplied) _benchmarkStatus = benchmark.Quick ? $"{step} · stabilizing window" : $"{step} · geometry changed; pause and resume to restart stage";
                else if (!validGeometry) _benchmarkStatus = $"{step} · waiting for valid window geometry";
                else if (!_benchmarkModeApplied) _benchmarkStatus = $"{step} · waiting for capture / stable window";
                else if (benchmark.WarmupRemaining(now) > 0) _benchmarkStatus = $"{step} · warmup {benchmark.WarmupRemaining(now)}s";
                else _benchmarkStatus = $"{step} · {benchmark.MeasurementRemaining}s stage left";
            }
            // A matching measurement query is not permission to resume. Only
            // the explicit resume action arms the next warmup.
        }
        string status = _benchmarkStatus;
        if (_benchmark is { } activeRun)
        {
            // Total comes first so narrow windows cannot truncate it. Recompute for every phase, including pause and setup.
            status = activeRun.TimerStatus(now, _benchmarkModeApplied, _benchmarkAwaitingQuery, _quickDeadline) + " · " + status;
            _benchmarkReport = status + Environment.NewLine + _benchmarkResults;
        }
        bool show = visible && matches && status.Length > 0;
        _benchmarkLayer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show && _benchmarkLabel.Text != status) _benchmarkLabel.Text = status;
    }

    private bool ApplyBenchmarkMode()
    {
        if (_benchmark == null || _benchmarkOriginal == null) return false;
        var mode = _benchmark.Current;
        var temporary = _benchmarkOriginal.Copy();
        _benchmark.ApplyCurrentTo(temporary);
        temporary.TraceDispatcherOperations = false;
        _benchmarkApplying = true;
        try { UpdateSettings(temporary); }
        catch (Exception ex)
        {
            _benchmark.Pause(); _benchmarkModeApplied = _benchmarkAwaitingQuery = false;
            _settings = _benchmarkOriginal;
            try { UpdateSettings(_benchmarkOriginal); }
            catch (Exception restoreError) { Trace("BENCHMARK", "Restore failed: " + restoreError.GetType().Name); }
            _benchmarkStatus = "Paused · stage setup failed";
            _benchmarkReport = _benchmarkStatus + Environment.NewLine + _benchmarkResults;
            SaveBenchmarkCheckpoint();
            Trace("BENCHMARK", "Stage setup failed: " + ex.GetType().Name);
            RefreshPausedBenchmark(_benchmark);
            return false;
        }
        finally { _benchmarkApplying = false; }
        Trace("BENCHMARK", $"Start/resume stage {_benchmark.Index + 1}/{_benchmark.TotalStages} {mode.Name}; warmup {_benchmark.WarmupSeconds}s; measured={_benchmark.MeasuredSeconds:F1}s of {_benchmark.MeasurementSeconds}s.");
        return true;
    }

    private void CancelBenchmark(string reason, bool apply)
    {
        if (_benchmark == null) return;
        var original = _benchmarkOriginal!;
        int total = _benchmark.TotalStages;
        bool choiceAvailableForCompletion = false;
        bool exportResults = reason == "complete" || reason == "quick time limit";
        if (exportResults)
        {
            var choice = _benchmarkRelocated ? null : _benchmark.BestChoice();
            if (choice != null)
            {
                choiceAvailableForCompletion = true;
                _savedRecommendation = BenchmarkHistory.CreateRecommendation(_benchmarkContext, choice, _benchmarkAdapter,
                    _benchmarkWindow.Right - _benchmarkWindow.Left, _benchmarkWindow.Bottom - _benchmarkWindow.Top, _benchmarkDpi,
                    _benchmark.KeyRecommendation && _benchmark.RankKey().Length >= 2 ? _benchmark.RankKey().Take(2).Select(r => r.Mode.Name).ToArray() : null);
                Volatile.Write(ref _benchmarkChoice, choice);
                if (!BenchmarkHistory.SaveRecommendation(_journal.RootPath, _savedRecommendation))
                    Trace("BENCHMARK", "Recommendation could not be saved.");
            }
            else if (_benchmark.KeyRecommendation)
            {
                _savedRecommendation = null; Volatile.Write(ref _benchmarkChoice, null);
                BenchmarkHistory.ClearRecommendation(_journal.RootPath);
            }
            _benchmarkResults += (_benchmarkRelocated ? "Recommendation unavailable: window position changed; compare stages only if the background workload was equivalent." : _benchmark.Recommendation()) + Environment.NewLine;
            _lastCompletedBenchmark = $"{DateTimeOffset.UtcNow:O}; {typeof(GlassController).Assembly.GetName().Version}; " +
                $"requested profile={(_benchmark.Quick ? _benchmark.ScreeningProfile + "-" : "")}{(_benchmarkFull ? "full" : "compact")}; actual window={_benchmarkWindow.Right - _benchmarkWindow.Left}x{_benchmarkWindow.Bottom - _benchmarkWindow.Top}; stages={_benchmark.CompletedStages}/{total}; outcome={reason}" +
                Environment.NewLine + _benchmarkResults;
            var export = new BenchmarkHistory.Export(1, DateTimeOffset.UtcNow,
                typeof(GlassController).Assembly.GetName().Version?.ToString() ?? "unknown",
                (_benchmark.Quick ? _benchmark.ScreeningProfile : _benchmark.Optics ? "optics" : _benchmark.Sources ? "sources" : "render") + (_benchmarkFull ? "-full" : "-compact"),
                _benchmarkWindow.Right - _benchmarkWindow.Left, _benchmarkWindow.Bottom - _benchmarkWindow.Top,
                _benchmarkDpi, _benchmarkRelocated, _benchmarkRelocated ? "Unavailable: relocated" : _benchmark.Recommendation(), Stopwatch.Frequency, _benchmark.Measurements, _benchmark.Quick ? CaptureQuickDiagnostics() : null, _benchmark.WarmupSeconds, _benchmark.MeasurementSeconds, total, reason,
                WorkloadKey: $"{_benchmarkContext}|{_benchmarkAdapter}|{_benchmarkWindow}|{_benchmarkMonitorBounds}");
            string comparison = BenchmarkHistory.CompareAndRemember(_journal.RootPath, export);
            export = export with { Comparison = comparison };
            _lastCompletedBenchmark += Environment.NewLine + comparison;
            _benchmarkResults += comparison + Environment.NewLine;
            if (!BenchmarkHistory.Save(_journal.RootPath, _lastCompletedBenchmark))
                Trace("BENCHMARK", "Completed report could not be saved to disk; kept in memory.");
            if (!BenchmarkHistory.SaveExport(_journal.RootPath, export))
                Trace("BENCHMARK", "JSON/CSV export could not be saved completely.");
        }
        int completed = _benchmark.CompletedStages;
        _benchmark = null; _benchmarkOriginal = null; _benchmarkAdvanceQueued = false;
        _savedBenchmark = null; ClearBenchmarkCheckpoint();
        _benchmarkModeApplied = _benchmarkAwaitingQuery = false;
        _settings = original; ResetCompositionClock();
        _benchmarkStatus = reason == "complete" ? $"Total 00:00 · Complete {total}/{total} · {(choiceAvailableForCompletion ? "apply or view report" : "lg test last")}" : exportResults ? $"Time limit · {completed}/{total} · lg test last" : $"Stopped · {reason}";
        _benchmarkReport = _benchmarkStatus + Environment.NewLine + _benchmarkResults;
        Trace("BENCHMARK", $"Finished: {reason}; original settings restored.");
        if (apply) UpdateSettings(original);
        if (exportResults && BenchmarkVisible && BenchmarkQueryMatches)
        {
            try { _api.ChangeQuery(_benchmarkQuery, true); }
            catch (Exception ex) { Trace("BENCHMARK", $"Result refresh failed: {ex.Message}"); }
        }
    }

    private string CaptureQuickDiagnostics()
    {
        try { return GetDiagnostics() + Environment.NewLine + "Quick screening: synchronous GPU memory query omitted to avoid perturbing frame timing; process RAM and GPU pass metrics retained."; }
        catch (Exception ex) { return "Diagnostic snapshot unavailable: " + ex.GetType().Name; }
    }

    private void RecordBenchmark(double now, double seconds, int optical, int accepted,
        (int Count, double P50, double P95, double P99, int Over33, int Over50) intervals, double? ageP95, double[] rawIntervals, double[] rawAges, bool rawIntervalsTruncated, bool rawAgesTruncated, PerformanceBenchmark.WindowMetrics metrics)
    {
        var benchmark = _benchmark;
        if (benchmark == null || benchmark.Paused || !_benchmarkModeApplied || _benchmarkAdvanceQueued ||
            !BenchmarkVisible || !BenchmarkQueryMatches) return;
        if (now - benchmark.StartedAt - seconds * 1000 < benchmark.WarmupSeconds * 1000) return;
        var bounds = BenchmarkBounds;
        bool geometryInvalid = PerformanceBenchmark.GeometryInvalid(BenchmarkGeometryCompatible(bounds), _benchmarkStageWindow == bounds,
            string.Equals(_benchmarkAdapter, _gpuRenderer.AdapterName, StringComparison.Ordinal), now - _lastMotionMs, seconds);
        if (geometryInvalid || (!benchmark.Quick && ((!benchmark.Sources && !benchmark.Optics && !_ddaVerified) || seconds > 2.5)))
        {
            _benchmarkAdvanceQueued = true;
            _window?.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!ReferenceEquals(_benchmark, benchmark)) return;
                _benchmarkAdvanceQueued = false;
                if (benchmark.Paused) return;
                if (!BenchmarkVisible || !BenchmarkQueryMatches) { PauseBenchmark(); return; }
                if (benchmark.Quick)
                {
                    // Discard only the incomplete stage. Keep the original deadline and allow geometry to settle.
                    benchmark.RestartStage(_frameClock.Elapsed.TotalMilliseconds);
                    _benchmarkModeApplied = false;
                    _benchmarkStatus = $"{benchmark.Index + 1}/{benchmark.TotalStages} · stabilizing window";
                    SaveBenchmarkCheckpoint();
                    Trace("BENCHMARK", "Quick stage restarting automatically after geometry instability.");
                    return;
                }
                PauseBenchmark("unstable window or capture");
            }));
            return;
        }
        if (_benchmarkWindow.IsEmpty)
        {
            _benchmarkWindow = bounds; _benchmarkMonitorBounds = _sampledMonitorBounds; _benchmarkDpi = _dpiScale;
        }
        if (benchmark.Current.Async && (_gpuRenderer.AsyncTrialFailed || !_gpuRenderer.AsyncOpticalActive)) benchmark.MarkFallback("async worker unavailable or recovered through synchronous rendering");
        var active = _displayedSnapshot;
        if (_activeBackend != "Direct3D 11 Liquid Glass") benchmark.MarkFallback("non-D3D11 renderer or transition");
        if (!benchmark.CurrentSources && !benchmark.CurrentOptics)
        {
            if (active?.IsDda != true) benchmark.MarkFallback("DXGI unavailable");
            if (benchmark.Current.Roi != (active?.IsDirectRoi == true)) benchmark.MarkFallback("requested direct ROI path not active");
            if (benchmark.Current.Direct != _gpuRenderer.IsDirectSampling) benchmark.MarkFallback("requested direct sampling path not active");
            if (benchmark.Quick && _gpuRenderer.OpticsStatus != (benchmark.Current.CombinedOptimized ? "Optimized" : "Original"))
                benchmark.MarkFallback("requested optics shader not active");
        }
        if (benchmark.CurrentOptics && (active?.IsLive != true || !_activeBackend.StartsWith("Direct3D 11 Liquid Glass", StringComparison.Ordinal) ||
            _gpuRenderer.OpticsStatus != (benchmark.Current.OptimizedOptics == true ? "Optimized" : "Original"))) benchmark.MarkFallback("requested optics path or live capture unavailable");
        if (benchmark.ShortScreening && benchmark.CurrentOptics &&
            (active?.IsDda != true || !_gpuRenderer.IsDirectSampling || active.IsDirectRoi))
            benchmark.MarkFallback("matched optics capture path unavailable");
        if (benchmark.CurrentSources && (active?.IsLive != true || active.IsPartial ||
            (benchmark.Current.Source == BackgroundSourceMode.MonitorGraphicsCapture && !active.IsMonitorWgc) ||
            (benchmark.Current.Source == BackgroundSourceMode.WindowGraphicsCapture && (active.IsMonitorWgc || active.IsDda)) ||
            (benchmark.Current.DuplicateOutput1 && !active.IsDdaModern) ||
            (active.IsDda && active.IsDdaModern != benchmark.Current.DuplicateOutput1) ||
            (!active.IsDda && (active.WgcEvents != benchmark.Current.WgcEvents || active.WgcModern != benchmark.Current.WgcModern)))) benchmark.MarkFallback("requested capture API/options or full live coverage unavailable");
        bool complete = benchmark.Add(now, seconds, optical, accepted, intervals, ageP95,
            _backgroundCapture.DdaDesktopFrames - _lastDdaDesktopFrames, _backgroundCapture.StreamProduced - _lastStreamProduced,
            (int)Math.Clamp(_gpuGateSkips - _lastGpuGateSkips, 0, int.MaxValue), active?.Backend ?? _gpuRenderer.CaptureBackend, rawIntervals, rawAges, rawIntervalsTruncated, rawAgesTruncated, metrics);
        if (!complete)
        {
            if (now - _lastCheckpointMs >= 5000) SaveBenchmarkCheckpoint();
            return;
        }
        string summary = $"stage {benchmark.Index + 1}/{benchmark.TotalStages}; " + benchmark.CompleteStage() + $"; position={bounds.Left},{bounds.Top}; size={bounds.Right-bounds.Left}x{bounds.Bottom-bounds.Top}; dpi={_dpiScale*96:F0}; monitor={_sampledMonitorBounds}";
        Trace("BENCHMARK", summary);
        if (FrameTelemetry.Log.IsEnabled()) FrameTelemetry.Log.StageCompleted(benchmark.Index + 1, Stopwatch.GetTimestamp(), benchmark.Current.Name);
        _benchmarkResults += summary + Environment.NewLine;
        _benchmarkAdvanceQueued = true;
        bool moreStages = benchmark.Advance(now);
        if (moreStages)
        {
            _benchmarkModeApplied = false; _benchmarkStageWindow = default;
            SaveBenchmarkCheckpoint();
        }
        _window?.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!ReferenceEquals(_benchmark, benchmark)) return;
            _benchmarkAdvanceQueued = false;
            if (!moreStages) CancelBenchmark("complete", BenchmarkVisible);
        }));
    }

    private PerformanceBenchmark.WindowMetrics SampleBenchmarkMetrics()
    {
        double? cpu = null; long? workingSet = null, privateBytes = null, gpuLocal = null, gpuNonLocal = null;
        if (_benchmark != null && !_benchmark.Paused)
        {
            try
            {
                using var process = Process.GetCurrentProcess();
                var current = process.TotalProcessorTime;
                if (_previousProcessCpu is { } previous && current >= previous) cpu = (current - previous).TotalMilliseconds;
                _previousProcessCpu = current;
                workingSet = process.WorkingSet64; privateBytes = process.PrivateMemorySize64;
                // QueryVideoMemoryInfo may stall the UI on older drivers. Quick screening avoids that synchronous probe.
                if (!_benchmark.Quick) (gpuLocal, gpuNonLocal) = _gpuRenderer.SampleVideoMemory();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
            { _previousProcessCpu = null; }
        }
        else _previousProcessCpu = null;
        var work = _gpuRenderer.WorkCounters;
        var captureWork = _backgroundCapture.DdaCaptureWork;
        var wgcWork = _backgroundCapture.WgcCopyWork;
        static long Delta(long current, long previous) => Math.Max(0, current - previous);
        double gpuMs = _gpuRenderer.LastGpuPassMs;
        var native = _gpuRenderer.TakeSlowNativeOperation();
        string? asyncStatus = _benchmark?.Current.Async == true ? _gpuRenderer.AsyncDiagnostics : null;
        if (asyncStatus is { Length: > 512 }) asyncStatus = asyncStatus[..512];
        return new(_uniqueSourceFrames, _repeatedSourceFrames, Delta(work.Optical, _previousGpuWork.Optical),
            Delta(_backgroundCapture.StreamDropped, _lastStreamDropped),
            Delta(work.CropCopies, _previousGpuWork.CropCopies), Delta(work.CropBytes, _previousGpuWork.CropBytes),
            Delta(work.SharedCopies, _previousGpuWork.SharedCopies), Delta(work.SharedBytes, _previousGpuWork.SharedBytes),
            cpu, workingSet, privateBytes, double.IsFinite(gpuMs) ? gpuMs : null,
            _presentationPulse?.LastQueueP95Ms, _presentationPulse?.LastCallbackP95Ms,
            _activeBackend, _gpuRenderer.OpticsStatus, Delta(captureWork.Copies, _previousCaptureWork.Copies), Delta(captureWork.Bytes, _previousCaptureWork.Bytes),
            Delta(_backgroundCapture.WgcArrivals, _previousWgcArrivals), Delta(_backgroundCapture.WgcFrames, _previousWgcFrames),
            Delta(wgcWork.Copies, _previousWgcWork.Copies), Delta(wgcWork.Bytes, _previousWgcWork.Bytes), gpuLocal, gpuNonLocal,
            _presentationPulse?.LastQueueMaxMs, _presentationPulse?.LastCallbackMaxMs,
            Delta(_gpuRenderer.PresentationDeferrals, _previousPresentationDeferrals), Delta(_gpuRenderer.PresentationPreflightSkips, _previousPreflightSkips),
            Delta(_gpuRenderer.AsyncPresentedFrames, _previousAsyncPresented), Delta(_backgroundCapture.DirectRoiFrames, _previousRoiFrames),
            _gpuRenderer.TakePresentationWaitMax(), _geometryMax, _drainMax, _renderWallMax, _uiSampleMax, native.Operation, native.Ms,
            asyncStatus);
    }

    private double _uiSampleMax;
    private void UpdateFpsSample()
    {
        double now = _frameClock.Elapsed.TotalMilliseconds;
        if (now - _fpsStart < 1000) return;
        long sampleStarted = Stopwatch.GetTimestamp();
        double seconds = (now - _fpsStart) / 1000;
        // Quick still samples every window, but verbose string logging is kept off its hot path.
        bool periodic = _settings.TraceDispatcherOperations || (_benchmark is { Paused: false, Quick: false }) || now - _lastPeriodicTraceMs >= 5000;
        if (periodic) _lastPeriodicTraceMs = now;
        _presentedFps = _fpsFrames / seconds;
        SampleDwm();
        _lastPacingSample = $"callbacks={_compositionTicks / seconds:F1}/s; unique={(_compositionTicks - _compositionDuplicates) / seconds:F1}/s; duplicate={_compositionDuplicates}; pulse requests={((_presentationPulse?.Requests ?? 0) - _lastPulseRequests) / seconds:F1}/s; pulse UI={_pulseTicks / seconds:F1}/s; coalesced={(_presentationPulse?.Coalesced ?? 0) - _lastPulseCoalesced}; idle={_compositionIdle}; paced={_compositionPaced}; render={_compositionRendered}; noChange={_renderNoChange}; deferred={_renderDeferredCount}; hold={_renderHoldCount}; UI render avg={(_compositionRendered == 0 ? 0 : _renderWallSum / _compositionRendered):F2}ms; max={_renderWallMax:F2}ms; DDA polls={(_backgroundCapture.StreamSamples - _lastStreamPolls) / seconds:F1}/s; produced={(_backgroundCapture.StreamProduced - _lastStreamProduced) / seconds:F1}/s; mailbox drops={_backgroundCapture.StreamDropped - _lastStreamDropped}; GPU gate skips={_gpuGateSkips - _lastGpuGateSkips}; {_presentationPulse?.TakeTimingSample() ?? "pulse inactive"}; DXGI delivery avg={(_deliveryCount == 0 ? 0 : _deliveryAgeSum / _deliveryCount):F2}ms; DXGI delivery max={_deliveryAgeMax:F2}ms; geometry samples={_geometrySamples}; cache hits={_geometryCacheHits}; geometry avg/max={(_pipelineSamples == 0 ? 0 : _geometryMs / _pipelineSamples):F2}/{_geometryMax:F2}ms; drain avg/max={(_pipelineSamples == 0 ? 0 : _drainMs / _pipelineSamples):F2}/{_drainMax:F2}ms";
        if (periodic) Trace("PACING", _lastPacingSample);
        if (periodic) Trace("DWM", _dwmRate);
        var intervalSample = _presentationIntervals.Take(out var rawIntervals, out bool rawIntervalsTruncated);
        var ageSample = _sourceAge.Take(out var rawAges, out bool rawAgesTruncated);
        if (periodic) Trace("FRAME-TIMING", $"optical submissions {FrameIntervalStats.Format(intervalSample)}; primary source age at submission {FrameIntervalStats.Format(ageSample)}; direct samples={_gpuRenderer.DirectSamples}; {_gpuRenderer.DirectViewDiagnostics}; compact={_ddaCompact}; async={_gpuRenderer.AsyncDiagnostics}; compositor clock={_settings.ExperimentalCompositionPacing}");
        if (periodic && _ddaVerified) Trace("DDA-OUTPUTS", _backgroundCapture.DdaInputSample);
        string copyTiming = _gpuRenderer.TakeCopyTiming();
        if (periodic) Trace("GPU-COPY", copyTiming);
        if (periodic) Trace("DDA-INPUT", $"desktop frames/s={(_backgroundCapture.DdaDesktopFrames - _lastDdaDesktopFrames) / seconds:F1}; accumulated={_backgroundCapture.DdaAccumulatedFrames - _lastDdaAccumulated}; timeouts={_backgroundCapture.DdaTimeouts - _lastDdaTimeouts}; pointer-only={_backgroundCapture.DdaPointerOnly - _lastDdaPointerOnly}; relevant frames={_backgroundCapture.DdaRelevantFrames - _lastDdaRelevant}");
        TrimBackgroundRate(_backgroundUpdates, now); TrimBackgroundRate(_backgroundChanges, now);
        var metrics = SampleBenchmarkMetrics();
        RecordBenchmark(now, seconds, _fpsFrames, (int)Math.Clamp(_liveAcceptedTotal - _lastLiveAcceptedTotal, 0, int.MaxValue), intervalSample, ageSample.Count > 0 ? ageSample.P95 : null, rawIntervals, rawAges, rawIntervalsTruncated, rawAgesTruncated, metrics);
        ResetPacingCounters();
        _fpsFrames = 0;
        _fpsStart = now;
        if (periodic) Trace("PERF", $"optical={_presentedFps:F1}fps; accepted={_backgroundUpdates.Count}/s; changed={_backgroundChanges.Count}/s; worker samples={_sampleWorkerCount}; avg={(_sampleWorkerCount == 0 ? 0 : _sampleWorkerSum / _sampleWorkerCount):F1}ms; max={_sampleWorkerMax:F1}ms; slow={_sampleSlowCount}; busy={_snapshotCaptureInProgress}; pendingAge={(_snapshotCaptureInProgress ? now - _lastSnapshotAttemptMs : 0):F1}ms; failures={_consecutiveCaptureFailures}; present deferrals={_gpuRenderer.PresentationDeferrals}; lock={_gpuRenderer.LastPresentationWaitMs:F1}ms; submit={_gpuRenderer.LastSubmitMs:F2}ms; gpuPass={_gpuRenderer.LastGpuPassMs:F2}ms; deviceInits={_gpuRenderer.DeviceInitializations}; deviceReuses={_gpuRenderer.DeviceReuses}; backend={_activeBackend}; source={_desktopSnapshot?.Backend ?? "None"}; ddaAttempted={_ddaAttempted}; ddaActive={_ddaVerified}");
        _sampleWorkerCount = _sampleSlowCount = 0; _sampleWorkerSum = _sampleWorkerMax = 0;
        _uiSampleMax = Stopwatch.GetElapsedTime(sampleStarted).TotalMilliseconds;
        if (_uiSampleMax >= 33) Trace("UI-SLOW", $"FPS/benchmark sample={_uiSampleMax:F1}ms");
    }

    public void RetryRenderer()
    {
        RunOnUi(() =>
        {
            if (!_settings.Enabled) return;
            Trace("COMMAND", "Manual renderer retry");
            Attach();
            _ddaTrialBlocked = false;
            ClearDdaCache("manual retry");
            InvalidateProbe("manual retry");
            _nativeFallback.Clear();
            _captureGeneration++;
            _backgroundCapture.Stop();
            if (_desktopSnapshot?.IsGpu == true) ReplaceSnapshot(null);
            _gpuRenderer.Reset();
            _ddaPriorityUntil = _frameClock.Elapsed.TotalMilliseconds + RenderingPolicy.DdaPreferenceMs;
            _allowDirectCapture = true;
            _gpuError = "";
            _fallbackShaderAttempted = false;
            _fallbackShaderError = "";
            _usingGpuPath = true;
            RefreshCaptureAffinity();
            RequestSnapshotRefresh("retry renderer", 0);
            _forceNextRender = true;
            RenderFrameNow();
        });
    }

    public string GetDiagnostics()
    {
        double now = _frameClock.Elapsed.TotalMilliseconds;
        TrimBackgroundRate(_backgroundUpdates, now);
        TrimBackgroundRate(_backgroundChanges, now);
        string monitor = Win32Interop.TryGetMonitorInfo(_lastMonitor, out var info)
            ? $"{info.Device} [{info.Monitor.Left},{info.Monitor.Top}–{info.Monitor.Right},{info.Monitor.Bottom}]" : "Unknown";
        return string.Join(Environment.NewLine, new[]
        {
            $"Liquid Glass Pro {typeof(GlassController).Assembly.GetName().Version}",
            $"Windows: {Environment.OSVersion.Version}; {RuntimeInformation.ProcessArchitecture}",
            $"WPF render tier: {RenderCapability.Tier >> 16}",
            $"Enabled: {_settings.Enabled}; attached: {_attached}; visible: {_window?.IsVisible}",
            $"Theme: {_api.GetCurrentTheme()?.FileNameWithoutExtension ?? "Unknown"}; expected: {_settings.ActiveThemeFileName}",
            $"Renderer: {_activeBackend}",
            $"Detail: {_backendDetail}",
            $"Benchmark: {_benchmarkReport}",
            $"Last completed benchmark: {Environment.NewLine}{_lastCompletedBenchmark}",
            $"Capture source selection: {_settings.BackgroundSource}; active={_displayedSnapshot?.Backend ?? _gpuRenderer.CaptureBackend}; ddafast={_settings.AllDdaOptimizations}; ddawait={_settings.DdaWait}; ddacrop={_settings.DdaCompact}; autoCrop={_settings.DdaAutoCrop}; singlePoll={_settings.DdaSinglePoll}; ddadirect={_settings.DdaDirect}; asyncgpu={_settings.ExperimentalAsyncOptical}; compclock={_settings.ExperimentalCompositionPacing}; uiprof={_settings.TraceDispatcherOperations}",
            $"Capture exclusion: {_excludeFromCaptureOk}; {_affinityDetail}",
            $"Experimental DXGI exclusion: enabled {_settings.ExperimentalDdaExclusion}; attempted {_ddaAttempted}; probing {_ddaProbe != null}; marker exclusion passed {_ddaVerified}; active {_displayedSnapshot?.IsDda == true}; {_ddaDetail}",
            $"DXGI retry: failures {_ddaRetry.Failures}/{DdaProbeRetry.MaximumFailures}; blocked {_ddaAttempted && !_ddaVerified && _ddaProbe == null}; cooldown/stability wait {_ddaRetry.WaitMs(now):F0}ms; gate {_lastDdaBlocked}; cached actual outputs {_verifiedDdaOutputs.Count}/{_physicalOutputs.Length}; eligible {EligibleDdaOutputs().Length}/{_physicalOutputs.Length}; adapter trial={DdaTrialEnabled}; proof device={_ddaProofDeviceGeneration}",
            $"HWND: 0x{_hwnd.ToInt64():X}; layered: {Win32Interop.IsLayered(_hwnd)}; AllowsTransparency: {_window?.AllowsTransparency}",
            $"Layered GDI: {_gdiExclusionVerified}; single-monitor region: {_insideVerifiedMonitor}; {_probeDetail}",
            $"Static snapshot: {_snapshotActive && _displayedSnapshot is { IsLive: false }}; background source: {_displayedSnapshot?.Backend ?? "None"}; unchanged pixels age: {_displayedSnapshot?.AgeSeconds:F1}s; {_snapshotDetail}",
            $"Consecutive background capture failures: {_consecutiveCaptureFailures}; pre-show backup: {_openingSnapshot != null}; transition hold: {_holdingTransition}",
             $"Background target FPS: {(_settings.LiveWindowBackgroundRefresh ? Math.Clamp(_settings.RefreshFps, 0, RenderingPolicy.MaximumBackgroundFps) : 0)}; accepted/s: {_backgroundUpdates.Count}; changed/s: {_backgroundChanges.Count}; source windows: {_displayedSnapshot?.SourceCount ?? 0}; partial: {_displayedSnapshot?.IsPartial ?? false}; GPU-direct: {_displayedSnapshot?.IsGpu ?? false}; worker ms: {_lastWorkerMs:F1}; present deferrals: {_gpuRenderer.PresentationDeferrals}; consecutive: {_gpuRenderer.ConsecutivePresentationDeferrals}; lock wait ms: {_gpuRenderer.LastPresentationWaitMs:F1}; {_gpuRenderer.PresentationContention}; GPU gate skips={_gpuGateSkips}",
            $"Background captures: {_snapshotCount}; changed: {_snapshotChanges}; last UTC: {_lastSnapshotUtc?.ToString("O") ?? "None"}; last changed: {_lastSnapshotChangedUtc?.ToString("O") ?? "None"}",
            $"DXGI stream: {_backgroundCapture.DdaStreamActive}; DuplicateOutput1 requested={_settings.ExperimentalDuplicateOutput1}; proof={_ddaProofModern}; producer polls: {_backgroundCapture.StreamSamples}; produced frames: {_backgroundCapture.StreamProduced}; mailbox superseded: {_backgroundCapture.StreamDropped}; rejected: {_backgroundCapture.StreamRejected}; recoveries: {_backgroundCapture.DdaRecoveries}; warm allocations/hits: {_backgroundCapture.DdaWarmAllocations}/{_backgroundCapture.DdaWarmHits}; warm frames: {_backgroundCapture.DdaWarmFrames}; retained allocations: {_backgroundCapture.DdaRetainedAllocations}; composition cache hits: {_backgroundCapture.DdaCompositionCacheHits}; native stage: {_backgroundCapture.DdaStage}; in-flight ms: {_backgroundCapture.DdaCallAgeMs:F1}",
            $"Capture worker: {(_backgroundCapture.IsBusy ? "busy" : "idle")}; auto-refresh: {_settings.LiveWindowBackgroundRefresh}; pending: {_snapshotRefreshPending}; generation: {_captureGeneration}",
            $"Visibility: logical {_logicalVisible}; native hidden/cloaked: {Win32Interop.IsWindowCaptureHidden(_hwnd)}; open refresh pending: {_snapshotOpenPending}",
            $"GPU adapter: {_gpuRenderer.AdapterName}; capture: {_gpuRenderer.CaptureBackend}",
            "DirectComposition production backend: unsupported — " + DirectCompositionHostPolicy.UnsupportedReason(_window?.AllowsTransparency == true, false, true, true, _pixelWidth, _pixelHeight),
            $"WGC event scheduling requested={_settings.ExperimentalWgcEvents}; modern options requested={_settings.ExperimentalWgcModern}; {_backgroundCapture.WgcModernDiagnostics}; {_backgroundCapture.WgcCacheDiagnostics}; arrivals={_backgroundCapture.WgcArrivals}; frames={_backgroundCapture.WgcFrames}; copies={_backgroundCapture.WgcCopyWork.Copies}; bytes={_backgroundCapture.WgcCopyWork.Bytes}",
            $"DDA capture copies={_backgroundCapture.DdaCaptureWork.Copies}; bytes={_backgroundCapture.DdaCaptureWork.Bytes}; direct ROI frames={_backgroundCapture.DirectRoiFrames}",
            $"GPU initialized: {_gpuRenderer.IsReady}; D3DImage front buffer: {_gpuRenderer.ImageSource.IsFrontBufferAvailable}; preflight skips={_gpuRenderer.PresentationPreflightSkips}; async={_gpuRenderer.AsyncDiagnostics}",
            $"Frame pacing (last sample): {_lastPacingSample}",
            $"Display modes: {_displayRates}",
             $"Telemetry level: {TelemetryLevel}",
            $"Optics: requested={(_settings.ExperimentalOptimizedOptics ? "Optimized" : "Original")}; actual GPU shader={_gpuRenderer.OpticsStatus}",
            $"DWM timing (system-wide, not plugin scanout): {_dwmRate}",
            "Independently attributable displayed FPS: N/A (WPF D3DImage has no plugin scanout attribution).",
            $"DXGI native acquisitions: desktop={_backgroundCapture.DdaDesktopFrames}; accumulated={_backgroundCapture.DdaAccumulatedFrames}; timeouts={_backgroundCapture.DdaTimeouts}; pointer-only={_backgroundCapture.DdaPointerOnly}; relevant={_backgroundCapture.DdaRelevantFrames}",
            $"GPU device initializations: {_gpuRenderer.DeviceInitializations}; output reuses: {_gpuRenderer.DeviceReuses}; surface allocations: {_gpuRenderer.SurfaceAllocations}; surface cache hits: {_gpuRenderer.SurfaceCacheHits}; capture texture allocations: {_gpuRenderer.CaptureAllocations}; capture texture cache hits: {_gpuRenderer.CaptureCacheHits}; shader CPU submit ms: {_gpuRenderer.LastSubmitMs:F2}; GPU pass ms: {_gpuRenderer.LastGpuPassMs:F2}",
            $"GPU error: {(_gpuError.Length > 0 ? _gpuError : _gpuRenderer.LastFailure)}",
            $"WPF shader error: {_fallbackShaderError}",
            $"Native fallback: {_nativeFallback.Mode}; {_nativeFallback.Detail}",
            $"Monitor: {monitor}; DPI: {_dpiScale * 96:F0} ({_dpiScale * 100:F0}%)",
            $"Window pixels: {_screenX},{_screenY} {_pixelWidth}x{_pixelHeight}",
            $"Image: {_glassImage?.Source?.GetType().Name ?? "None"}; layout: {_glassImage?.ActualWidth:F1}x{_glassImage?.ActualHeight:F1}; opacity: {_glassImage?.Opacity}",
            $"Backdrop host: {_backdropLayer?.ActualWidth:F1}x{_backdropLayer?.ActualHeight:F1}; root DIP: {_rootBorder?.ActualWidth:F1}x{_rootBorder?.ActualHeight:F1}; source DIP: {_glassImage?.Source?.Width:F1}x{_glassImage?.Source?.Height:F1}",
            $"Root background: {_rootBorder?.Background}; content: {_originalChild?.GetType().Name}; content background: {(_originalChild as Panel)?.Background ?? (_originalChild as Control)?.Background}",
            $"Preset: {_settings.Preset}; mode: {_settings.StyleMode}; configured FPS: {_settings.RefreshFps}",
            $"GPU output updates/s (last completed sample): {_presentedFps:F1}; total: {_gpuRenderer.PresentedFrames}",
            $"Last image update (UTC): {_lastFrameUtc?.ToString("O") ?? "None"}",
            $"Blur: {_settings.BlurRadius}; refraction: {_settings.RefractionStrength}; dispersion: {_settings.EdgeDispersion}; tint: {_settings.TintOpacity}; sweep: {_settings.MirrorSweep}"
        });
    }

    private float ComputeSweepPosition()
    {
        if (_settings.MirrorSweep == MirrorSweepMode.Off || _settings.SweepIntensity <= 0.001)
            return -10.0f;

        double speed = Math.Clamp(_settings.SweepSpeed, 0.25, 3.0);

        if (_settings.MirrorSweep == MirrorSweepMode.OnOpen)
        {
            if (!_openSweepClock.IsRunning) return -10.0f;
            double duration = 0.95 / speed;
            double t = _openSweepClock.Elapsed.TotalSeconds / duration;
            if (t >= 1.0)
            {
                _openSweepClock.Stop();
                return -10.0f;
            }
            // Smooth cubic ease-out across the launcher
            double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
            return (float)(-0.32 + eased * 1.64);
        }

        // Continuous Studio Mirror Sweep: 2.5s glide + 2.0s subtle pause
        const double period = 4.5;
        double phase = ((_frameClock.Elapsed.TotalSeconds * speed) % period) / period;
        const double sweepFraction = 0.56;
        if (phase > sweepFraction)
            return -10.0f;

        double u = phase / sweepFraction;
        // Smooth ease-in-out S-curve
        double s = u < 0.5 ? 4.0 * u * u * u : 1.0 - Math.Pow(-2.0 * u + 2.0, 3.0) / 2.0;
        return (float)(-0.35 + s * 1.70);
    }

    private void EnsureFallbackEffect()
    {
        if (_fallbackEffect != null) return;
        if (!_fallbackShaderAttempted && _fallbackPixelShader == null)
        {
            _fallbackShaderAttempted = true;
            _fallbackPixelShader = ShaderCompiler.CompileEmbeddedPixelShader(out var error);
            _fallbackShaderError = error ?? "";
            if (_fallbackPixelShader == null) _api.LogWarn(nameof(GlassController), "WPF shader compilation failed: " + _fallbackShaderError);
        }
        if (_fallbackPixelShader != null)
            _fallbackEffect = new LiquidGlassEffect(_fallbackPixelShader);
    }

    private void ReassertTransparentSurface()
    {
        if (_window != null && _window.Background != Brushes.Transparent)
            _window.Background = Brushes.Transparent;

        if (_rootBorder != null)
        {
            if (!ReferenceEquals(_rootBorder.Background, Brushes.Transparent))
                _rootBorder.Background = Brushes.Transparent;

            if (_rootBorder.BorderThickness != new Thickness(0))
                _rootBorder.BorderThickness = new Thickness(0);

            double r = Math.Clamp(_settings.CornerRadius, 4, 30);
            if (_backdropLayer != null) _backdropLayer.Radius = r;
            if (_hostGrid != null && !_hostGrid.ClipToBounds) _hostGrid.ClipToBounds = true;
            if (Math.Abs(_rootBorder.CornerRadius.TopLeft - r) > 0.1)
                _rootBorder.CornerRadius = new CornerRadius(r);
        }
    }

    private void ApplyVisualProperties()
    {
        if (CanCapture || _snapshotActive) ReassertTransparentSurface();
        if (!_usingGpuPath) ApplyFallbackEffectProperties();
    }

    private void ApplyFallbackEffectProperties()
    {
        if (_fallbackEffect is null || _rootBorder is null) return;

        double w = Math.Max(2, _rootBorder.ActualWidth);
        double h = Math.Max(2, _rootBorder.ActualHeight);
        double r = Math.Min(Math.Clamp(_settings.CornerRadius, 4, 30), Math.Min(w, h) * 0.49);
        double bezelW = Math.Clamp(_settings.BezelWidth, 6, 60);

        double tintOpacity = Math.Clamp(_settings.TintOpacity, 0.04, 0.85);
        if (_settings.AdaptiveContrast)
        {
            double luma = _fallbackCapture.AverageLuminance;
            tintOpacity = _settings.StyleMode == GlassStyleMode.DarkGlass
                ? Math.Max(tintOpacity, 0.30 + luma * 0.34)
                : Math.Max(tintOpacity, 0.42 + (1.0 - luma) * 0.28);
        }

        _fallbackEffect.SizeRadiusConst = new Point4D(w, h, r, 1.0 / bezelW);
        _fallbackEffect.OpticalConst = new Point4D(1.0 / w, 1.0 / h, Math.Clamp(_settings.RefractionStrength, 0, 42), Math.Clamp(_settings.EdgeDispersion, 0, 1.2));
        _fallbackEffect.LightConst = new Point4D(tintOpacity, Math.Clamp(_settings.RimHighlight, 0, 1.5), Math.Clamp(_settings.Vibrancy, 0.7, 1.8), 0);
        _fallbackEffect.TintColor = _settings.StyleMode == GlassStyleMode.LightFrost
            ? Color.FromRgb(248, 248, 250)
            : Color.FromRgb(34, 34, 38);
        _fallbackEffect.MouseConst = new Point4D(0.5, 0.5, 0.0, bezelW);
    }

    private void PlayOpenAnimation()
    {
        _geometryAnimationUntil = _frameClock.Elapsed.TotalMilliseconds + 500;
        if (_rootBorder is null) return;

        if (_rootBorder.RenderTransform is not ScaleTransform st)
        {
            st = new ScaleTransform(1, 1);
            _rootBorder.RenderTransform = st;
            _rootBorder.RenderTransformOrigin = new Point(0.5, 0.5);
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(135);

        st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.98, 1.0, duration) { EasingFunction = ease });
        st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.98, 1.0, duration) { EasingFunction = ease });
        _rootBorder.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.86, 1.0, duration) { EasingFunction = ease });
    }

    private static T? FindChildByName<T>(DependencyObject parent, string name) where T : FrameworkElement
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T fe && fe.Name == name)
                return fe;
            var nested = FindChildByName<T>(child, name);
            if (nested != null)
                return nested;
        }
        return null;
    }

    private static void RunOnUi(Action action)
    {
        var disp = Application.Current?.Dispatcher;
        if (disp is null) return;
        if (disp.CheckAccess())
            action();
        else
            disp.BeginInvoke(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var dispatcher = Application.Current?.Dispatcher;
        void Cleanup()
        {
            try
            {
                DetachInternal();
                _backgroundCapture.Dispose();
                _gpuRenderer.Dispose();
                _fallbackCapture.Dispose();
                _checkpointWriter.Flush(TimeSpan.FromMilliseconds(500));
                Trace("STOP", "Controller disposed.");
            }
            finally { _journal.Dispose(); }
        }
        if (dispatcher == null || dispatcher.HasShutdownStarted)
        {
            Trace("STOP", "Dispatcher unavailable for controller cleanup.");
            _backgroundCapture.Dispose();
            _journal.Dispose();
        }
        else if (dispatcher.CheckAccess()) Cleanup();
        else dispatcher.BeginInvoke((Action)Cleanup);
    }
}

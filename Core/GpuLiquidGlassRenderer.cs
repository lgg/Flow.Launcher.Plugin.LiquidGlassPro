using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Flow.Launcher.Plugin.LiquidGlassPro.Native;
using Flow.Launcher.Plugin.LiquidGlassPro.Shaders;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.Direct3D9;
using Vortice.DXGI;
using Vortice.Mathematics;
using static Vortice.Direct3D11.D3D11;
using static Vortice.Direct3D9.D3D9;
using static Vortice.DXGI.DXGI;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal sealed partial class GpuLiquidGlassRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BlurParamsCB
    {
        public Vector2 TexelSize;
        public Vector2 Direction;
        public float BlurRadiusPx;
        public Vector3 Pad;
        public Vector4 InputUv;
        public Vector2 InputHalfTexel;
        public Vector2 InputPad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LiquidGlassParamsCB
    {
        public Vector2 SizePx;
        public Vector2 PaddingPx;
        public Vector2 CaptureSizePx;
        public float CornerRadiusPx;
        public float BezelWidthPx;
        public float SlabBasePx;
        public float RefractiveIndex;
        public float DispersionGain;
        public float Saturation;
        public float LumaSlope;
        public float LumaIntercept;
        public float RimIntensity;
        public float DimmingAlpha;
        public Vector4 VariantScrim;
        public float SweepPos;
        public float SweepIntensity;
        public float SweepWidth;
        public float SurfaceGloss;
        public Vector4 InputUv;
        public Vector2 InputHalfTexel;
        public Vector2 InputPad;
    }

    private readonly IPublicAPI _api;
    private readonly DiagnosticJournal _journal;
    private D3DImage? _d3dImage;

    private ID3D11Device? _dev11;
    private ID3D11DeviceContext? _ctx11;
    private IDirect3D9Ex? _d3d9;
    private IDirect3DDevice9Ex? _dev9;

    private ID3D11VertexShader? _fullscreenVS;
    private ID3D11PixelShader? _blurPS;
    private ID3D11PixelShader? _liquidGlassPS, _optimizedGlassPS;
    private byte[]? _optimizedGlassBytecode;
    private bool _optimizedCompileAttempted;
    internal bool OptimizedOpticsAvailable => _optimizedGlassPS != null;
    internal string OpticsStatus { get; private set; } = "Original";
    private ID3D11SamplerState? _linearClamp;
    private ID3D11Buffer? _blurCB;
    private ID3D11Buffer? _glassCB;

    // DXGI Desktop Duplication state
    private IDXGIOutputDuplication? _duplication;
    private RawRect _outputBounds;
    private IntPtr _monitor;
    private bool _usingDefaultAdapter, _forceDefaultAdapter;
    private byte[]? _vsBytecode, _blurBytecode, _glassBytecode;
    private int _blurW, _blurH;
    private double _lastSubmitMs;
    private readonly GpuPassTimer _passTimer = new(), _uploadTimer = new(), _sharedCopyTimer = new();
    private readonly FrameIntervalStats _uploadCpu = new(), _sharedCopyCpu = new();
    internal double LastGpuPassMs => _asyncOptical == null ? _passTimer.LastMs : double.NaN;
    internal string TakeCopyTiming() => $"crop upload CPU {_uploadCpu.Describe()}; GPU sampled={_uploadTimer.LastMs:F2}ms; shared copy/flush CPU {_sharedCopyCpu.Describe()}; GPU sampled={_sharedCopyTimer.LastMs:F2}ms";
    internal double LastSubmitMs => _lastSubmitMs;
    internal int DeviceInitializations { get; private set; }
    internal int DeviceReuses { get; private set; }
    private bool _gdiOnly;
    private DesktopSnapshot? _uploadedSnapshot;
    private readonly ResourceViewCache<ID3D11ShaderResourceView> _directViews = new(6, 8_000_000);
    internal string DirectViewDiagnostics => $"SRV cache hits={_directViews.Hits}; misses={_directViews.Misses}; idle renderer texture bytes={_surfaceCache.TotalCost + _fullCaptureCache.TotalCost + _halfCaptureCache.TotalCost}";
    private bool _lastDirectSampling, _directSamplingFailed;
    internal bool IsDirectSampling => _lastDirectSampling;
    internal bool AsyncOpticalActive => _asyncOptical != null && !_asyncFailed;
    internal long DirectSamples { get; private set; }
    private static readonly Vector4 IdentityUv = new(0, 0, 1, 1);
    private void ClearDirectView()
    {
        _directViews.Dispose();
    }
    private ID3D11ShaderResourceView? DirectView(DesktopSnapshot? snapshot, bool enabled)
    {
        var texture = snapshot?.GpuTexture;
        if (!enabled || _directSamplingFailed || snapshot?.IsLive != true || texture == null || snapshot.GpuDevice != _dev11!.NativePointer)
        { ClearDirectView(); return null; }
        try { return _directViews.Get(texture.NativePointer, (long)texture.Description.Width * texture.Description.Height,
            () => _dev11.CreateShaderResourceView(texture)); }
        catch (Exception ex) { _directSamplingFailed = true; _journal.Write("GPU-WARN", $"Direct snapshot SRV unavailable; using copied crop: {ex.Message}"); return null; }
    }
    private long _presentedFrames;
    internal long LastPresentedSourceAt { get; private set; }
    internal long LastPresentedFrameId { get; private set; }
    private long _opticalSubmissions, _cropCopies, _cropBytes, _sharedCopies, _sharedBytes;
    internal (long Optical, long CropCopies, long CropBytes, long SharedCopies, long SharedBytes) WorkCounters =>
        (Interlocked.Read(ref _opticalSubmissions), _cropCopies, _cropBytes, _sharedCopies, _sharedBytes);
    public long PresentedFrames => _presentedFrames;
    public string AdapterName { get; private set; } = "Not initialized";
    public string CaptureBackend { get; private set; } = "None";
    public string LastFailure { get; private set; } = "";
    private bool _blurValid;
    private float _lastBlurPx = -1;
    private float _lastSweepPos = float.NaN;
    private bool _outputValid;
    private bool _privateOpticalPending;
    private float _pendingSweepPos;
    private IntPtr _presentedSurface;
    private bool _windowCaptureProtection;
    internal bool RenderDeferred { get; private set; }
    internal bool HasPresentedSurface => _presentedSurface != IntPtr.Zero;
    internal void InvalidatePresentation() { ClearDeferralBurst(); StopAsyncOptical(); _presentedSurface = IntPtr.Zero; _outputValid = false; _privateOpticalPending = false; }
    internal long PresentationDeferrals { get; private set; }
    internal long PresentationPreflightSkips { get; private set; }
    internal long AsyncPresentedFrames { get; private set; }
    private double _presentationWaitMax;
    private void RecordPresentationWait(double elapsed) { LastPresentationWaitMs = elapsed; _presentationWaitMax = Math.Max(_presentationWaitMax, elapsed); }
    internal double TakePresentationWaitMax() { double value = _presentationWaitMax; _presentationWaitMax = 0; return value; }
    internal int ConsecutivePresentationDeferrals { get; private set; }
    internal double LastPresentationWaitMs { get; private set; }
    private long _deferralStarted;
    private int _maxDeferralBurst;
    private double _maxDeferralAgeMs;
    internal string PresentationContention => $"max burst={_maxDeferralBurst}; max completed burst age={_maxDeferralAgeMs:F1}ms";

    private void RecordPresentationDeferred()
    {
        PresentationDeferrals++;
        if (ConsecutivePresentationDeferrals++ == 0) _deferralStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        _maxDeferralBurst = Math.Max(_maxDeferralBurst, ConsecutivePresentationDeferrals);
    }

    private void ClearDeferralBurst() { ConsecutivePresentationDeferrals = 0; _deferralStarted = 0; }

    private void RecordPresentationAcquired()
    {
        if (ConsecutivePresentationDeferrals > 0 && _deferralStarted != 0)
        {
            double elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(_deferralStarted).TotalMilliseconds;
            _maxDeferralAgeMs = Math.Max(_maxDeferralAgeMs, elapsed);
            if (ConsecutivePresentationDeferrals >= 3) ReportSlowPresentation("lease recovery", elapsed);
        }
        ConsecutivePresentationDeferrals = 0; _deferralStarted = 0;
    }
    private long _lastPresentationWarning = long.MinValue;
    private string? _slowNativeOperation;
    private double _slowNativeMs;
    internal (string? Operation, double? Ms) TakeSlowNativeOperation()
    {
        var result = (_slowNativeOperation, _slowNativeOperation == null ? (double?)null : _slowNativeMs);
        _slowNativeOperation = null; _slowNativeMs = 0;
        return result;
    }
    private void ReportSlowPresentation(string stage, double ms)
    {
        if (stage != "lease recovery" && ms > _slowNativeMs)
        { _slowNativeMs = ms; _slowNativeOperation = stage; }
        long now = Environment.TickCount64;
        if (ms < 16 || (_lastPresentationWarning != long.MinValue && now - _lastPresentationWarning < 500)) return;
        _lastPresentationWarning = now;
        _journal.Write("PRESENT-SLOW", $"{stage}={ms:F1}ms; size={_outW}x{_outH}; deferred={ConsecutivePresentationDeferrals}");
    }
    private bool _lumaPending;
    private bool _lumaDirty;
    private bool _duplicationLost;
    private RawRect[] _dirtyRects = new RawRect[64];
    private OutduplMoveRect[] _moveRects = new OutduplMoveRect[64];
    private byte[] _lastGdiPixels = [];
    private bool _dxgiSupported = true;
    private bool _hasCapture;

    // GDI BitBlt fallback DIB buffer (uploaded directly to GPU texture)
    private IntPtr _memDc;
    private IntPtr _dibBitmap;
    private IntPtr _dibBits;
    private IntPtr _oldBitmap;
    private int _gdiW;
    private int _gdiH;

    // GPU crop + ping-pong blur + shared D3D9 output textures
    private int _capW;
    private int _capH;
    private ID3D11Texture2D? _captureTex;
    private ID3D11ShaderResourceView? _captureSrv;
    private ID3D11Texture2D? _blurHTex;
    private ID3D11RenderTargetView? _blurHRtv;
    private ID3D11ShaderResourceView? _blurHSrv;
    private ID3D11Texture2D? _blurVTex;
    private ID3D11RenderTargetView? _blurVRtv;
    private ID3D11ShaderResourceView? _blurVSrv;

    private int _outW;
    private int _outH;
    private ID3D11Texture2D? _outputTex11;
    private ID3D11RenderTargetView? _outputRtv11;
    private ID3D11Texture2D? _opticalTex;
    private ID3D11RenderTargetView? _opticalRtv;
    private sealed record CachedSurface(ID3D11Texture2D Shared, ID3D11RenderTargetView SharedView,
        ID3D11Texture2D Optical, ID3D11RenderTargetView OpticalView, IDirect3DTexture9 Texture9, IDirect3DSurface9 Surface9) : IDisposable
    {
        public void Dispose()
        {
            Surface9.Dispose(); Texture9.Dispose(); OpticalView.Dispose(); Optical.Dispose();
            SharedView.Dispose(); Shared.Dispose();
        }
    }

    private readonly SizedResourceCache<CachedSurface> _surfaceCache = new(3, 24_000_000);
    private CachedSurface? _pendingSurface;
    private int _pendingWidth, _pendingHeight;
    private sealed record CachedCapture(ID3D11Texture2D? Capture, ID3D11ShaderResourceView? CaptureView,
        ID3D11Texture2D? Horizontal, ID3D11RenderTargetView? HorizontalTarget, ID3D11ShaderResourceView? HorizontalView,
        ID3D11Texture2D? Vertical, ID3D11RenderTargetView? VerticalTarget, ID3D11ShaderResourceView? VerticalView) : IDisposable
    {
        public void Dispose()
        {
            CaptureView?.Dispose(); Capture?.Dispose();
            HorizontalView?.Dispose(); HorizontalTarget?.Dispose(); Horizontal?.Dispose();
            VerticalView?.Dispose(); VerticalTarget?.Dispose(); Vertical?.Dispose();
        }
    }

    private readonly SizedResourceCache<CachedCapture> _fullCaptureCache = new(6, 24_000_000);
    private readonly SizedResourceCache<CachedCapture> _halfCaptureCache = new(6, 24_000_000);
    internal int CaptureAllocations { get; private set; }
    internal int CaptureCacheHits { get; private set; }

    private void CacheCurrentCapture()
    {
        if (_captureTex == null && _blurHTex == null && _blurVTex == null) return;
        // Never cache a partial allocation left by a failed device call.
        if ((_captureTex == null) != (_captureSrv == null) ||
            (_blurHTex != null || _blurVTex != null) &&
            (_blurHTex == null || _blurHRtv == null || _blurHSrv == null ||
             _blurVTex == null || _blurVRtv == null || _blurVSrv == null)) return;
        var cache = _blurW < _capW || _blurH < _capH ? _halfCaptureCache : _fullCaptureCache;
        long bytes = (_captureTex != null ? (long)_capW*_capH*4 : 0) +
            (_blurHTex != null ? (long)_blurW*_blurH*8 : 0);
        cache.Store(_capW, _capH, new(_captureTex, _captureSrv, _blurHTex, _blurHRtv, _blurHSrv, _blurVTex, _blurVRtv, _blurVSrv), bytes);
        _captureTex = null; _captureSrv = null;
        _blurHTex = null; _blurHRtv = null; _blurHSrv = null;
        _blurVTex = null; _blurVRtv = null; _blurVSrv = null;
    }
    internal int SurfaceAllocations { get; private set; }
    internal int SurfaceCacheHits { get; private set; }

    private void CacheCurrentSurface()
    {
        if (_outputTex11 != null && _outputRtv11 != null && _opticalTex != null && _opticalRtv != null &&
            _sharedTex9 != null && _sharedSurf9 != null)
        {
            _surfaceCache.Store(_outW, _outH, new(_outputTex11, _outputRtv11, _opticalTex, _opticalRtv, _sharedTex9, _sharedSurf9), (long)_outW*_outH*8);
            _outputTex11 = null; _outputRtv11 = null; _opticalTex = null; _opticalRtv = null;
            _sharedTex9 = null; _sharedSurf9 = null;
        }
    }
    private ID3D11Texture2D? _stagingLumaTex;
    private IDirect3DTexture9? _sharedTex9;
    private IDirect3DSurface9? _sharedSurf9;

    private double _sampledLuminance = 0.2;

    private int _lastCapLeft = int.MinValue;
    private int _lastCapTop = int.MinValue;
    private int _lastCapW;
    private int _lastCapH;
    private long _lastGdiTickMs;
    private bool _hasCapturedOnce;
    private bool _initialized;
    private bool _failedPermanently;
    private bool _disposed;

    public D3DImage ImageSource => _d3dImage ??= new D3DImage();
    private bool _resetPending;
    internal bool ResetPending => _resetPending;
    public bool IsReady => _initialized && !_failedPermanently && !_resetPending;
    public double AverageLuminance => _sampledLuminance;
    public bool NeedsRecoveryOnOpen => _duplicationLost || _resetPending;

    private readonly GpuAccessGate _gpuAccess;
    public GpuLiquidGlassRenderer(IPublicAPI api, DiagnosticJournal journal, GpuAccessGate? gpuAccess = null)
    {
        _api = api; _journal = journal; _gpuAccess = gpuAccess ?? new GpuAccessGate();
    }

    public bool EnsureInitialized(int monitorPointX, int monitorPointY)
    {
        if (_disposed) return false;
        if (_resetPending) { Reset(); if (_resetPending) return false; }
        if (_failedPermanently) return false;
        if (_initialized) return true;
        _d3dImage ??= new D3DImage();
        _journal.Write("GPU", $"Initialize at {monitorPointX},{monitorPointY}; monitor=0x{_monitor.ToInt64():X}; gdiOnly={_gdiOnly}");

        try
        {
            if (!TryCreateDevicesForPoint(monitorPointX, monitorPointY))
            {
                LastFailure = "D3D11/D3D9Ex device initialization returned false.";
                _failedPermanently = true;
                CleanupResources();
                return false;
            }

            if (!CompileShaders())
            {
                _failedPermanently = true;
                CleanupResources();
                return false;
            }

            _linearClamp = _dev11!.CreateSamplerState(SamplerDescription.LinearClamp);
            _blurCB = _dev11.CreateBuffer((uint)Marshal.SizeOf<BlurParamsCB>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write);
            _glassCB = _dev11.CreateBuffer((uint)Marshal.SizeOf<LiquidGlassParamsCB>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write);

            _initialized = true;
            DeviceInitializations++;
            _journal.Write("GPU", $"Initialized adapter={AdapterName}; DXGI={_dxgiSupported}; defaultAdapter={_usingDefaultAdapter}; D3DImage front={_d3dImage.IsFrontBufferAvailable}");
            return true;
        }
        catch (Exception ex)
        {
            LastFailure = $"GPU init failed: {ex.Message} (0x{ex.HResult:X8})";
            _journal.Write("GPU-ERROR", LastFailure);
            _api.LogError(nameof(GpuLiquidGlassRenderer), LastFailure);
            _failedPermanently = true;
            CleanupResources();
            return false;
        }
    }

    private bool TryCreateDevicesForPoint(int px, int py)
    {
        using var factory = CreateDXGIFactory1<IDXGIFactory1>();
        IDXGIAdapter1? chosenAdapter = null;
        IDXGIOutput? chosenOutput = null;

        for (uint a = 0; !_gdiOnly && !_forceDefaultAdapter && factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            bool keepAdapter = false;
            for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
            {
                var bounds = output.Description.DesktopCoordinates;
                if ((int)output.Description.Rotation <= 1 && px >= bounds.Left && px < bounds.Right && py >= bounds.Top && py < bounds.Bottom)
                {
                    chosenAdapter = adapter;
                    chosenOutput = output;
                    _outputBounds = bounds;
                    keepAdapter = true;
                    break;
                }
                output.Dispose();
            }

            if (keepAdapter) break;
            adapter.Dispose();
        }

        try
        {
            _usingDefaultAdapter = chosenAdapter == null;
            if (chosenAdapter != null)
            {
                D3D11CreateDevice(chosenAdapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport,
                    new[] { FeatureLevel.Level_11_0, FeatureLevel.Level_10_1 }, out _dev11).CheckError();
            }
            else
            {
                D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
                    new[] { FeatureLevel.Level_11_0, FeatureLevel.Level_10_1 }, out _dev11).CheckError();
            }

            _ctx11 = _dev11!.ImmediateContext;
            UpdateAdapterName();

            if (chosenOutput != null)
            {
                try
                {
                    using var output1 = chosenOutput.QueryInterface<IDXGIOutput1>();
                    _duplication = output1.DuplicateOutput(_dev11);
                    _dxgiSupported = true;
                }
                catch (Exception ex)
                {
                    _dxgiSupported = false;
                    LastFailure = $"DXGI Desktop Duplication unavailable ({ex.Message}); using GPU BitBlt upload fallback.";
                    _journal.Write("GPU-WARN", LastFailure);
            _api.LogWarn(nameof(GpuLiquidGlassRenderer), LastFailure);
                }
            }
            else
            {
                _dxgiSupported = false;
            }
        }
        finally
        {
            chosenOutput?.Dispose();
            chosenAdapter?.Dispose();
        }

        CreateMatchingD3D9Device();
        return _dev11 != null && _ctx11 != null && _dev9 != null;
    }

    private void CreateMatchingD3D9Device()
    {
        _dev9?.Dispose(); _dev9 = null;
        _d3d9?.Dispose(); _d3d9 = Direct3DCreate9Ex();
        using var dxgiDevice = _dev11!.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        uint ordinal = AdapterIdentity.FindD3D9Ordinal(adapter.NativePointer, _d3d9.NativePointer);
        var pp = new Vortice.Direct3D9.PresentParameters
        {
            Windowed = true,
            SwapEffect = Vortice.Direct3D9.SwapEffect.Discard,
            BackBufferFormat = Vortice.Direct3D9.Format.Unknown,
            BackBufferCount = 1,
            BackBufferWidth = 1,
            BackBufferHeight = 1
        };
        _dev9 = _d3d9.CreateDeviceEx(ordinal, DeviceType.Hardware, IntPtr.Zero,
            CreateFlags.HardwareVertexProcessing | CreateFlags.Multithreaded | CreateFlags.FpuPreserve, pp);
        _journal.Write("GPU", $"D3D9Ex adapter ordinal={ordinal}; matched DXGI LUID.");
    }

    private void UpdateAdapterName()
    {
        try
        {
            using var device = _dev11!.QueryInterface<IDXGIDevice>();
            using var adapter = device.GetAdapter();
            AdapterName = adapter.Description.Description.TrimEnd('\0');
        }
        catch { AdapterName = _usingDefaultAdapter ? "Default D3D11 adapter" : "Monitor D3D11 adapter"; }
    }

    private bool CompileShaders()
    {
        const string res = "Flow.Launcher.Plugin.LiquidGlassPro.Shaders.LiquidGlassGpu.hlsl";
        string? vsErr = null;
        byte[]? vsBytes = _vsBytecode ??= ShaderCompiler.CompileEmbeddedHlsl(res, "FullscreenVS", "vs_5_0", out vsErr);
        if (vsBytes is null)
        {
            LastFailure = $"VS compile failed: {vsErr}";
            _journal.Write("GPU-ERROR", LastFailure);
            _api.LogError(nameof(GpuLiquidGlassRenderer), LastFailure);
            return false;
        }

        string? blurErr = null;
        byte[]? blurBytes = _blurBytecode ??= ShaderCompiler.CompileEmbeddedHlsl(res, "SeparableBlurPS", "ps_5_0", out blurErr);
        if (blurBytes is null)
        {
            LastFailure = $"BlurPS compile failed: {blurErr}";
            _journal.Write("GPU-ERROR", LastFailure);
            _api.LogError(nameof(GpuLiquidGlassRenderer), LastFailure);
            return false;
        }

        string? glassErr = null;
        byte[]? glassBytes = _glassBytecode ??= ShaderCompiler.CompileEmbeddedHlsl(res, "LiquidGlassPS", "ps_5_0", out glassErr);
        if (glassBytes is null)
        {
            LastFailure = $"LiquidGlassPS compile failed: {glassErr}";
            _journal.Write("GPU-ERROR", LastFailure);
            _api.LogError(nameof(GpuLiquidGlassRenderer), LastFailure);
            return false;
        }

        _fullscreenVS = _dev11!.CreateVertexShader(vsBytes);
        _blurPS = _dev11.CreatePixelShader(blurBytes);
        _liquidGlassPS = _dev11.CreatePixelShader(glassBytes);
        // Original is independently buildable. A failed experiment cannot
        // disable the renderer or replace the reference shader.
        try
        {
            if (!_optimizedCompileAttempted)
            {
                _optimizedCompileAttempted = true;
                _optimizedGlassBytecode = ShaderCompiler.CompileEmbeddedHlsl(res, "LiquidGlassOptimizedPS", "ps_5_0", out var optimizedError);
                if (_optimizedGlassBytecode == null) _journal.Write("GPU-WARN", "Optimized optics unavailable: " + optimizedError);
            }
            if (_optimizedGlassBytecode != null) _optimizedGlassPS = _dev11.CreatePixelShader(_optimizedGlassBytecode);
        }
        catch (Exception ex) { _journal.Write("GPU-WARN", "Optimized optics unavailable: " + ex.Message); }
        return true;
    }

    public void Reset()
    {
        using var access = _gpuAccess.TryEnterUi();
        if (!access.Acquired) { _resetPending = true; StopAsyncOptical(); return; }
        // Do not wait for WPF's compositor when recovering an active surface.
        // Cleanup may nest Lock, but only after this lease has been acquired.
        using var presentation = _d3dImage != null && _dev11 != null
            ? PresentationLock.TryAcquire(_d3dImage, 0) : null;
        if (presentation is { Acquired: false }) { _resetPending = true; StopAsyncOptical(); return; }
        _resetPending = false;
        if (_initialized || _dev11 != null || _failedPermanently)
            _journal.Write("GPU", $"Reset adapter={AdapterName}; monitor=0x{_monitor.ToInt64():X}; source={CaptureBackend}; lastFailure={LastFailure}; presented={PresentedFrames}");
        CleanupResources(presentation?.Acquired == true);
        _failedPermanently = false;
        _monitor = IntPtr.Zero;
        CaptureBackend = "None";
        LastFailure = "";
        _uploadedSnapshot = null;
    }

    private void SelectOutput(IntPtr monitor, bool snapshotMode)
    {
        if (monitor == _monitor && snapshotMode == _gdiOnly) return;
        if (_monitor != IntPtr.Zero && monitor != _monitor) _forceDefaultAdapter = false;
        if (RenderingPolicy.CanReuseSnapshotDevice(_initialized, _failedPermanently, _usingDefaultAdapter, _gdiOnly, snapshotMode))
        {
            DeviceReuses++;
            _journal.Write("GPU", $"Reuse default snapshot device across outputs 0x{_monitor.ToInt64():X} -> 0x{monitor.ToInt64():X}; adapter={AdapterName}");
            _hasCapture = false; _hasCapturedOnce = false; _uploadedSnapshot = null;
            _blurValid = false; _outputValid = false; _privateOpticalPending = false;
        }
        else { Reset(); if (_resetPending) return; }
        _monitor = monitor; _gdiOnly = snapshotMode;
    }

    // Drop the previous opening's contents without destroying the device,
    // compiled shaders or shared presentation allocation. Capture is stopped
    // separately by the controller; no frames are produced while hidden.
    internal void SuspendSnapshot()
    {
        ClearDeferralBurst();
        if (!_gdiOnly) { Reset(); return; }
        StopAsyncOptical();
        _uploadedSnapshot = null;
        using (var access = _gpuAccess.TryEnterUi()) if (access.Acquired) { ClearDirectView(); TrimIdleCaches(); }
        _hasCapture = false; _hasCapturedOnce = false;
        _blurValid = false; _outputValid = false; _privateOpticalPending = false;
        _lumaDirty = true; _sampledLuminance = 0.2;
        CaptureBackend = "Suspended";
        _journal.Write("GPU", "Snapshot rendering suspended; device retained.");
    }

    // DXGI Adapter3 reports process usage on this adapter/node, not plugin-only VRAM.
    // Sample only during benchmark, without blocking the render/capture gate.
    internal unsafe (long? Local, long? NonLocal) SampleVideoMemory()
    {
        using var access = _gpuAccess.TryEnterUi();
        if (!access.Acquired || _dev11 == null) return default;
        IntPtr adapter3 = IntPtr.Zero;
        try
        {
            using var dxgi = _dev11.QueryInterface<IDXGIDevice>();
            using var adapter = dxgi.GetAdapter();
            Guid iid = new("645967A4-1392-4310-A798-8053CE3E93FD");
            if (Marshal.QueryInterface(adapter.NativePointer, ref iid, out adapter3) < 0) return default;
            var query = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, ulong*, int>)(*(IntPtr**)adapter3)[14];
            ulong* info = stackalloc ulong[4];
            long? local = query(adapter3, 0, 0, info) >= 0 && info[1] <= long.MaxValue ? (long)info[1] : null;
            long? nonLocal = query(adapter3, 0, 1, info) >= 0 && info[1] <= long.MaxValue ? (long)info[1] : null;
            return (local, nonLocal);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return default; }
        finally { if (adapter3 != IntPtr.Zero) Marshal.Release(adapter3); }
    }

    internal PixelRegion[] GetDdaCompatibleOutputs()
    {
        if (!IsReady || _dev11 == null) return Array.Empty<PixelRegion>();
        try { return DdaDesktopCapture.GetCompatibleOutputs(_dev11); }
        catch (Exception ex)
        {
            _journal.Write("DDA-WARMUP", $"Compatible output enumeration failed: {ex.Message}");
            return Array.Empty<PixelRegion>();
        }
    }

    internal unsafe ID3D11Device? AcquireWindowCaptureDevice(int x, int y)
    {
        var monitor = Win32Interop.MonitorAt(x, y);
        SelectOutput(monitor, true);
        if (_resetPending || !EnsureInitialized(x, y)) return null;
        try
        {
            if (!_windowCaptureProtection)
            {
                Guid iid = new("9B7E4E00-342C-4106-A19F-4F2704F689F0");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(_ctx11!.NativePointer, ref iid, out var mt));
                try
                {
                    var table = *(IntPtr**)mt;
                    var set = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)table[5];
                    var get = (delegate* unmanaged[Stdcall]<IntPtr, int>)table[6];
                    set(mt, 1);
                    _windowCaptureProtection = get(mt) != 0;
                }
                finally { Marshal.Release(mt); }
            }
            return _windowCaptureProtection ? _dev11!.QueryInterface<ID3D11Device>() : null;
        }
        catch { return null; }
    }

    public bool RenderFrame(
        int winScreenX,
        int winScreenY,
        int winPxW,
        int winPxH,
        double dpiScale,
        float sweepPos,
        PluginSettings settings, bool force = false, bool gdiOnly = false, DesktopSnapshot? snapshot = null, IntPtr physicalMonitor = default, bool asyncAllowed = false, long settingsRevision = 0)
    {
        RenderDeferred = false;
        if (_disposed) return false;
        if (winPxW < 2 || winPxH < 2) return false;
        if (_asyncOptical?.BusyAgeMs >= 500)
        {
            FailAsyncTrial("Worker stalled; retiring without waiting on the UI.", retryable: true);
        }
        if (_retiringAsync is { CleanupComplete: false } retiring && retiring.BusyAgeMs >= 250)
        {
            RenderDeferred = true;
            return _presentedSurface != IntPtr.Zero;
        }

        if (_resetPending)
        {
            Reset();
            if (_resetPending) { RenderDeferred = true; return _presentedSurface != IntPtr.Zero; }
        }
        var monitor = physicalMonitor != IntPtr.Zero ? physicalMonitor : Win32Interop.MonitorAt(winScreenX + winPxW / 2, winScreenY + winPxH / 2);
        SelectOutput(monitor, gdiOnly);
        if (_resetPending) { RenderDeferred = true; return _presentedSurface != IntPtr.Zero; }
        if (_failedPermanently || (!_initialized && !EnsureInitialized(winScreenX + winPxW / 2, winScreenY + winPxH / 2)))
            return false;

        float bezelPx = (float)Math.Clamp(settings.BezelWidth * dpiScale, 6.0, 80.0);
        int pad = (int)Math.Ceiling(bezelPx);
        PixelRegion desktop;
        if (snapshot != null)
        {
            desktop = snapshot.Bounds;
            if (!desktop.Contains(new PixelRegion(winScreenX, winScreenY, winScreenX + winPxW, winScreenY + winPxH))) return false;
        }
        else if (gdiOnly)
        {
            if (!Win32Interop.TryGetMonitorInfo(monitor, out var verified)) return false;
            var bounds = verified.Monitor;
            var display = new PixelRegion(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
            if (!display.Contains(new PixelRegion(winScreenX, winScreenY, winScreenX + winPxW, winScreenY + winPxH)))
                return false;
            desktop = display; // padding must not extend onto an unverified output
        }
        else
        {
            // Only direct desktop capture needs the virtual desktop bounds.
            int virtualLeft = Win32Interop.GetSystemMetrics(76), virtualTop = Win32Interop.GetSystemMetrics(77);
            desktop = new PixelRegion(virtualLeft, virtualTop, virtualLeft + Win32Interop.GetSystemMetrics(78),
                virtualTop + Win32Interop.GetSystemMetrics(79));
        }
        var capture = snapshot != null
            ? RenderingPolicy.FitSnapshotCrop(new PixelRegion(winScreenX, winScreenY, winScreenX + winPxW, winScreenY + winPxH), pad, desktop)
            : RenderingPolicy.ClipCapture(winScreenX, winScreenY, winPxW, winPxH, pad, desktop);
        if (capture.IsEmpty) return false;
        int capLeft = capture.Left, capTop = capture.Top, capRight = capture.Right, capBottom = capture.Bottom;
        int capW = capRight - capLeft, capH = capBottom - capTop;
        int actualPadLeft = winScreenX - capLeft, actualPadTop = winScreenY - capTop;
        bool geometryChanged = capLeft != _lastCapLeft || capTop != _lastCapTop ||
            capW != _lastCapW || capH != _lastCapH;
        float blurPx = (float)Math.Clamp(settings.BlurRadius * dpiScale, 0.0, 36.0);
        var directView = DirectView(snapshot, settings.DdaDirect);
        bool direct = directView != null;
        EnsureCaptureTargets(capW, capH, blurPx, needUpload: !direct, needBlur: false, needLuma: settings.AdaptiveContrast);
        Vector4 inputUv = IdentityUv;
        if (direct)
        {
            var uv = RenderingPolicy.CropUv(capture, snapshot!.Bounds);
            inputUv = new Vector4(uv.X, uv.Y, uv.W, uv.H);
        }
        bool resizeOutput = _outputTex11 == null || _outW != winPxW || _outH != winPxH;
        if (!resizeOutput) DiscardPendingSurface();
        if (geometryChanged || (force && snapshot == null) || !ReferenceEquals(_uploadedSnapshot, snapshot) || direct != _lastDirectSampling)
        {
            _hasCapture = false;
            _hasCapturedOnce = false;
            _outputValid = false; _privateOpticalPending = false;
        }

        // A single duplication output cannot cover a window spanning displays.
        bool useDxgi = !gdiOnly && _dxgiSupported && new PixelRegion(_outputBounds.Left, _outputBounds.Top,
            _outputBounds.Right, _outputBounds.Bottom).Contains(capture);
        long nowMs = Environment.TickCount64;
        bool changed = false;
        bool pollCapture = settings.RefreshFps != 0 || force || geometryChanged || !_hasCapture;
        if (snapshot != null)
        {
            if (!_hasCapture || !ReferenceEquals(_uploadedSnapshot, snapshot))
            {
                long uploadStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                if (direct)
                {
                    _hasCapture = true; _hasCapturedOnce = false; CaptureBackend = snapshot.Backend;
                    changed = true; DirectSamples++;
                }
                else changed = UploadSnapshot(snapshot, capture);
                double uploadMs = System.Diagnostics.Stopwatch.GetElapsedTime(uploadStarted).TotalMilliseconds;
                if (!direct) _uploadCpu.Add(uploadMs);
                ReportSlowPresentation("snapshot upload", uploadMs);
                if (!changed) return false;
            }
        }
        else if (pollCapture && useDxgi)
        {
            changed = CaptureViaDxgi(capLeft, capTop, capW, capH);
            if (!_hasCapture && !changed)
                changed = CaptureGdiIfChanged(capLeft, capTop, capW, capH, true);
            if (!_dxgiSupported) useDxgi = false;
        }
        if (snapshot == null && pollCapture && !useDxgi && (!_hasCapture || geometryChanged || force || nowMs - _lastGdiTickMs >= 33))
        {
            changed |= CaptureGdiIfChanged(capLeft, capTop, capW, capH, geometryChanged || !_hasCapture);
            _lastGdiTickMs = nowMs;
        }
        _uploadedSnapshot = snapshot; _lastDirectSampling = direct;
        _lastCapLeft = capLeft; _lastCapTop = capTop;
        _lastCapW = capW; _lastCapH = capH;
        if (!_hasCapture) { if (string.IsNullOrEmpty(LastFailure)) LastFailure = "No desktop capture frame available (DXGI / BitBlt)."; return false; }

        long lumaStart = System.Diagnostics.Stopwatch.GetTimestamp();
        bool lumaChanged = TryReadLuminance() && settings.AdaptiveContrast;
        ReportSlowPresentation("luminance readback", System.Diagnostics.Stopwatch.GetElapsedTime(lumaStart).TotalMilliseconds);
        if (settings.AdaptiveContrast)
        {
            _lumaDirty |= changed || force;
            if (!_lumaPending && _lumaDirty)
            {
                QueueLuminance(direct ? snapshot!.GpuTexture : null, direct ? capture.Left - snapshot!.Bounds.Left : 0,
                    direct ? capture.Top - snapshot!.Bounds.Top : 0);
                _lumaDirty = !_lumaPending;
            }
        }
        else _lumaDirty = false;

        bool asyncReady = asyncAllowed && direct && snapshot?.IsDda == true && _windowCaptureProtection && !resizeOutput &&
            _presentedSurface != IntPtr.Zero && _d3dImage?.IsFrontBufferAvailable == true && settings.RefreshFps > 0;
        if (settings.ExperimentalAsyncOptical)
            _asyncEligibility = asyncReady ? "eligible" : !asyncAllowed ? "window moving" : !direct ? "direct sampling unavailable" :
                snapshot?.IsDda != true ? "DXGI unavailable" : !_windowCaptureProtection ? "device protection unavailable" :
                resizeOutput ? "surface resizing" : _presentedSurface == IntPtr.Zero ? "no presented surface" :
                _d3dImage?.IsFrontBufferAvailable != true ? "front buffer unavailable" : "refresh disabled";
        if (settings.ExperimentalAsyncOptical && asyncReady)
        {
            var key = new AsyncFrameKey(new PixelRegion(winScreenX, winScreenY, winScreenX + winPxW, winScreenY + winPxH), settingsRevision);
            var glass = BuildGlassParams(winPxW, winPxH, actualPadLeft, actualPadTop, capW, capH, dpiScale, bezelPx, sweepPos, settings,
                blurPx > .25f ? IdentityUv : inputUv, blurPx > .25f ? new Vector2(.5f / _blurW, .5f / _blurH) : new Vector2(.5f / capW, .5f / capH), _sampledLuminance);
            if (TryRenderAsync(key, snapshot!, capture, blurPx, inputUv, glass, settings.ExperimentalOptimizedOptics, out bool asyncResult)) return asyncResult;
        }
        else { StopAsyncOptical(); if (!settings.ExperimentalAsyncOptical) ResetAsyncTrial(); }
        if (blurPx > .25f) EnsureBlurTargets();
        bool blurChanged = !_blurValid || changed || Math.Abs(blurPx - _lastBlurPx) > 0.001f;
        bool opticalChanged = resizeOutput || !_outputValid || blurChanged || force || lumaChanged || sweepPos != _lastSweepPos;
        if (!opticalChanged) return true;

        // Render into a private GPU texture. On a steady-size frame the
        // compositor lock is needed only for the final copy and dirty rect.
        bool reusePending = RenderingPolicy.CanReusePrivateOptical(_privateOpticalPending, resizeOutput, blurChanged,
            force, lumaChanged, geometryChanged, _pendingSweepPos, sweepPos);
        var d3dImg = _d3dImage ??= new D3DImage();
        // During sustained contention, avoid issuing private optical work until WPF can accept it.
        using var preflight = RenderingPolicy.PreflightPresentation(resizeOutput, _presentedSurface != IntPtr.Zero, ConsecutivePresentationDeferrals)
            ? AcquirePresentation(d3dImg, snapshot?.IsDda == true) : null;
        if (preflight is { Acquired: false })
        {
            PresentationPreflightSkips++;
            RenderDeferred = true; RecordPresentationDeferred();
            _outputValid = false;
            return _presentedSurface != IntPtr.Zero;
        }
        if (resizeOutput)
        {
            try
            {
                PrepareOutputSurface(winPxW, winPxH);
                RenderOptical(_pendingSurface!.OpticalView);
                // The new surface has never been attached to WPF; no
                // compositor lease is required for rendering or copying it.
                CopyToShared(_pendingSurface.Optical, _pendingSurface.Shared, winPxW, winPxH);
            }
            catch (Exception ex) when (!_usingDefaultAdapter)
            {
                LastFailure = $"Shared surface unavailable on display adapter: {ex.Message}; retrying matched default adapter.";
                _journal.Write("GPU-WARN", LastFailure);
                _forceDefaultAdapter = true;
                Reset();
                RenderDeferred = true;
                return _presentedSurface != IntPtr.Zero;
            }
        }
        else if (!reusePending) RenderOptical();
        using var lease = preflight ?? AcquirePresentation(d3dImg, snapshot?.IsDda == true);
        if (!lease.Acquired)
        {
            RenderDeferred = true; RecordPresentationDeferred();
            if (resizeOutput) _privateOpticalPending = false;
            // Steady-size private optical passes have already completed their
            // blur submission; a deferred shared-surface lease need not rerun it.
            _outputValid = false;
            return _presentedSurface != IntPtr.Zero;
        }
        RecordPresentationAcquired();
        {
            if (resizeOutput)
            {
                var ready = _pendingSurface!;
                // Change back buffer directly from old to initialized new.
                // Keep old native resources until SetBackBuffer succeeds.
                d3dImg.SetBackBuffer(D3DResourceType.IDirect3DSurface9, ready.Surface9.NativePointer, true);
                CommitPendingSurface();
                _presentedSurface = _sharedSurf9!.NativePointer;
            }
            else
            {
                long copyStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                CopyToShared(_opticalTex!);
                ReportSlowPresentation("shared copy and flush", System.Diagnostics.Stopwatch.GetElapsedTime(copyStarted).TotalMilliseconds);
                if (_presentedSurface != _sharedSurf9!.NativePointer)
                {
                    d3dImg.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _sharedSurf9.NativePointer, true);
                    _presentedSurface = _sharedSurf9.NativePointer;
                }
            }
            long dirtyStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            d3dImg.AddDirtyRect(new Int32Rect(0, 0, winPxW, winPxH));
            ReportSlowPresentation("WPF AddDirtyRect", System.Diagnostics.Stopwatch.GetElapsedTime(dirtyStarted).TotalMilliseconds);
        }
        _presentedFrames++; LastPresentedSourceAt = snapshot?.SourcePresentAt ?? 0;
        LastPresentedFrameId = snapshot?.FrameId ?? 0;
        _privateOpticalPending = false;
        _blurValid = true; _outputValid = true;
        _lastBlurPx = blurPx; _lastSweepPos = sweepPos;
        return true;

        void RenderOptical(ID3D11RenderTargetView? target = null)
        {
            var submission = System.Diagnostics.Stopwatch.StartNew();
            _passTimer.Begin(_dev11!, _ctx11!);
            try
            {
                RunGpuPasses(winPxW, winPxH, actualPadLeft, actualPadTop, capW, capH,
                    dpiScale, bezelPx, sweepPos, settings, blurChanged, directView ?? _captureSrv!, inputUv, target);
            }
            finally { _passTimer.End(_ctx11!); }
            _lastSubmitMs = submission.Elapsed.TotalMilliseconds;
            Interlocked.Increment(ref _opticalSubmissions);
            if (FrameTelemetry.Log.IsEnabled()) FrameTelemetry.Log.OpticalSubmitted(snapshot?.FrameId ?? 0, System.Diagnostics.Stopwatch.GetTimestamp(), 0);
            ReportSlowPresentation("optical submission", _lastSubmitMs);
            _blurValid = true;
            _lastBlurPx = blurPx;
            _privateOpticalPending = true; _pendingSweepPos = sweepPos;
        }
    }

    private PresentationLock AcquirePresentation(D3DImage image, bool dda)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        var lease = PresentationLock.TryAcquire(image, RenderingPolicy.PresentationWaitMs(ConsecutivePresentationDeferrals, dda),
            ms => ReportSlowPresentation("WPF Unlock", ms));
        RecordPresentationWait(System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        ReportSlowPresentation("TryLock", LastPresentationWaitMs);
        return lease;
    }

    private void CopyToShared(ID3D11Texture2D source, ID3D11Texture2D? destination = null, int width = 0, int height = 0)
    {
        if (destination == null) { destination = _outputTex11!; width = _outW; height = _outH; }
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        bool measureGpu = _asyncOptical == null && (_retiringAsync == null || _retiringAsync.CleanupComplete);
        if (measureGpu) _sharedCopyTimer.Begin(_dev11!, _ctx11!);
        try { _ctx11!.CopyResource(destination, source); _sharedCopies++; _sharedBytes += (long)width * height * 4; }
        finally { if (measureGpu) _sharedCopyTimer.End(_ctx11!); }
        _ctx11!.Flush();
        _sharedCopyCpu.Add(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    private unsafe bool UploadSnapshot(DesktopSnapshot snapshot, PixelRegion region)
    {
        if (_captureTex == null || _ctx11 == null || !snapshot.Bounds.Contains(region)) return false;
        if (snapshot.IsGpu)
        {
            if (snapshot.GpuTexture == null || snapshot.GpuDevice != _dev11!.NativePointer) return false;
            int x = region.Left - snapshot.Bounds.Left, y = region.Top - snapshot.Bounds.Top;
            _uploadTimer.Begin(_dev11!, _ctx11);
            try
            {
                _ctx11.CopySubresourceRegion(_captureTex, 0, 0, 0, 0, snapshot.GpuTexture, 0,
                    new Box(x, y, 0, x + region.Right - region.Left, y + region.Bottom - region.Top, 1));
            }
            finally { _uploadTimer.End(_ctx11); }
        }
        else
        {
            int offset = checked((region.Top - snapshot.Bounds.Top) * snapshot.Stride + (region.Left - snapshot.Bounds.Left) * 4);
            fixed (byte* pixels = snapshot.Pixels)
                _ctx11.UpdateSubresource(_captureTex, 0, null, (IntPtr)(pixels + offset), (uint)snapshot.Stride, 0);
        }
        _cropCopies++; _cropBytes += (long)(region.Right-region.Left)*(region.Bottom-region.Top)*4;
        _hasCapture = true;
        _hasCapturedOnce = false;
        CaptureBackend = snapshot.Backend;
        return true;
    }

    private bool CaptureViaDxgi(int capLeft, int capTop, int capW, int capH)
    {
        if (_duplication is null || _ctx11 is null || _captureTex is null) return false;
        var res = _duplication.AcquireNextFrame(0, out var info, out var resource);
        if (res.Success && resource != null)
        {
            try
            {
                if (_hasCapture && !_hasCapturedOnce && info.LastPresentTime == 0) return false; // pointer-only update
                using var frame = resource.QueryInterface<ID3D11Texture2D>();
                var fd = frame.Description;
                int x = capLeft - _outputBounds.Left, y = capTop - _outputBounds.Top;
                if (x < 0 || y < 0 || x + capW > (int)fd.Width || y + capH > (int)fd.Height)
                {
                    _dxgiSupported = false;
                    return false;
                }
                if (_hasCapture && !_hasCapturedOnce && !RegionMayHaveChanged(info.TotalMetadataBufferSize, new PixelRegion(x, y, x + capW, y + capH)))
                    return false;
                var box = new Box(x, y, 0, x + capW, y + capH, 1);
                _ctx11.CopySubresourceRegion(_captureTex, 0, 0, 0, 0, frame, 0, box);
                CaptureBackend = "DXGI Desktop Duplication";
                _hasCapture = true;
                _hasCapturedOnce = false;
                return true;
            }
            finally
            {
                resource.Dispose();
                try { _duplication.ReleaseFrame(); } catch { _dxgiSupported = false; _duplicationLost = true; }
                if (!_dxgiSupported) { _duplication.Dispose(); _duplication = null; _duplicationLost = true; }
            }
        }
        if (res.Success && resource == null)
        {
            try { _duplication?.ReleaseFrame(); } catch { }
        }
        if (res != Vortice.DXGI.ResultCode.WaitTimeout)
        {
            _dxgiSupported = false;
            _duplicationLost = true;
            _duplication?.Dispose(); _duplication = null;
            LastFailure = $"DXGI acquire failed: {res}";
            _hasCapture = false; _hasCapturedOnce = false;
        }
        return false;
    }

    // Dirty/move rectangles describe changes since the last acquired frame. If metadata
    // is missing, invalid or unavailable, copy conservatively rather than risk stale glass.
    private unsafe bool RegionMayHaveChanged(uint metadataBytes, PixelRegion region)
    {
        if (_duplication is null || metadataBytes == 0 || metadataBytes > 16 * 1024 * 1024) return true;
        int maxMoves = (int)metadataBytes / sizeof(OutduplMoveRect) + 1;
        int maxDirty = (int)metadataBytes / sizeof(RawRect) + 1;
        if (_moveRects.Length < maxMoves) _moveRects = new OutduplMoveRect[maxMoves];
        if (_dirtyRects.Length < maxDirty) _dirtyRects = new RawRect[maxDirty];

        if (!_duplication.GetFrameMoveRects((uint)(_moveRects.Length * sizeof(OutduplMoveRect)), _moveRects, out uint moveBytes).Success)
            return true;
        if (!_duplication.GetFrameDirtyRects((uint)(_dirtyRects.Length * sizeof(RawRect)), _dirtyRects, out uint dirtyBytes).Success)
            return true;
        int moveCount = (int)(moveBytes / sizeof(OutduplMoveRect));
        int dirtyCount = (int)(dirtyBytes / sizeof(RawRect));
        if (moveCount > _moveRects.Length || dirtyCount > _dirtyRects.Length) return true;

        for (int i = 0; i < moveCount; i++)
        {
            var d = _moveRects[i].DestinationRect;
            if (region.Intersects(new PixelRegion(d.Left, d.Top, d.Right, d.Bottom))) return true;
        }
        for (int i = 0; i < dirtyCount; i++)
        {
            var d = _dirtyRects[i];
            if (region.Intersects(new PixelRegion(d.Left, d.Top, d.Right, d.Bottom))) return true;
        }
        return false;
    }

    private bool CaptureGdiIfChanged(int x, int y, int w, int h, bool force)
    {
        if (!CaptureViaGdiUpload(x, y, w, h, force, out bool changed)) return false;
        CaptureBackend = "GDI BitBlt (SRCCOPY)";
        _hasCapture = true;
        _hasCapturedOnce = true;
        return changed;
    }

    private unsafe bool CaptureViaGdiUpload(int capLeft, int capTop, int capW, int capH, bool force, out bool changed)
    {
        changed = false;
        if (_ctx11 is null || _captureTex is null) return false;

        EnsureGdiBuffers(capW, capH);
        if (_memDc == IntPtr.Zero || _dibBits == IntPtr.Zero) return false;

        new Span<byte>((void*)_dibBits, checked(capW * capH * 4)).Clear();
        IntPtr screenDc = Win32Interop.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return false;
        try
        {
            if (!Win32Interop.CopyDesktopRegion(_memDc, screenDc, capLeft, capTop, capW, capH))
                return false;
        }
        finally
        {
            Win32Interop.ReleaseDC(IntPtr.Zero, screenDc);
        }

        int count = checked(capW * capH * 4);
        var pixels = new ReadOnlySpan<byte>((void*)_dibBits, count);
        if (!force && _hasCapturedOnce && pixels.SequenceEqual(_lastGdiPixels)) return true;
        if (_lastGdiPixels.Length != count) _lastGdiPixels = new byte[count];
        pixels.CopyTo(_lastGdiPixels);
        _ctx11.UpdateSubresource(_captureTex, 0, null, _dibBits, (uint)(capW * 4), 0);
        changed = true;
        return true;
    }

    private void RunGpuPasses(
        int winW, int winH,
        int padLeft, int padTop,
        int capW, int capH,
        double dpiScale,
        float bezelPx,
        float sweepPos,
        PluginSettings settings, bool updateBlur, ID3D11ShaderResourceView input, Vector4 inputUv, ID3D11RenderTargetView? target = null)
    {
        var ctx = _ctx11!;
        ctx.IASetInputLayout(null);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(_fullscreenVS);
        ctx.PSSetSampler(0, _linearClamp);

        float blurPx = (float)Math.Clamp(settings.BlurRadius * dpiScale, 0.0, 36.0);

        if (updateBlur && blurPx > 0.25f)
        {
            // Pass 1: Horizontal Gaussian Blur -> _blurHRtv
            UpdateBlurCB(1.0f / capW, 1.0f / capH, 1.0f, 0.0f, blurPx, inputUv, new Vector2(.5f / capW, .5f / capH));
            ctx.RSSetViewport(0, 0, _blurW, _blurH);
            ctx.OMSetRenderTargets(_blurHRtv!);
            ctx.PSSetShader(_blurPS);
            ctx.PSSetConstantBuffer(0, _blurCB);
            ctx.PSSetShaderResource(0, input);
            ctx.Draw(3, 0);

            // Unbind SRV before using as RTV
            ctx.PSSetShaderResource(0, null!);

            // Pass 2: Vertical Gaussian Blur -> _blurVRtv
            UpdateBlurCB(1.0f / capW, 1.0f / capH, 0.0f, 1.0f, blurPx, IdentityUv, new Vector2(.5f / _blurW, .5f / _blurH));
            ctx.OMSetRenderTargets(_blurVRtv!);
            ctx.PSSetShaderResource(0, _blurHSrv!);
            ctx.Draw(3, 0);
            ctx.PSSetShaderResource(0, null!);

        }

        // Pass 3: full-resolution private optical target, copied to the shared surface under its presentation lease.
        UpdateGlassCB(winW, winH, padLeft, padTop, capW, capH, dpiScale, bezelPx, sweepPos, settings,
            blurPx > 0.25f ? IdentityUv : inputUv, blurPx > 0.25f ? new Vector2(.5f / _blurW, .5f / _blurH) : new Vector2(.5f / capW, .5f / capH));
        ctx.RSSetViewport(0, 0, winW, winH);
        ctx.OMSetRenderTargets(target ?? _opticalRtv!);
        bool optimized = settings.ExperimentalOptimizedOptics && _optimizedGlassPS != null;
        ctx.PSSetShader(optimized ? _optimizedGlassPS : _liquidGlassPS);
        OpticsStatus = optimized ? "Optimized" : settings.ExperimentalOptimizedOptics ? "Original (optimized unavailable)" : "Original";
        ctx.PSSetConstantBuffer(0, _glassCB);
        ctx.PSSetShaderResource(0, blurPx > 0.25f ? _blurVSrv! : input);
        ctx.Draw(3, 0);

        ctx.PSSetShaderResource(0, null!);
        ctx.OMSetRenderTargets((ID3D11RenderTargetView)null!);
    }

    private void UpdateBlurCB(float invW, float invH, float dirX, float dirY, float blurPx, Vector4 inputUv, Vector2 halfTexel)
    {
        var cb = new BlurParamsCB
        {
            TexelSize = new Vector2(invW, invH),
            Direction = new Vector2(dirX, dirY),
            BlurRadiusPx = blurPx, InputUv = inputUv, InputHalfTexel = halfTexel
        };
        WriteConstants(_ctx11!, _blurCB!, cb);
    }

    private void UpdateGlassCB(
        int winW, int winH,
        int padLeft, int padTop,
        int capW, int capH,
        double dpiScale,
        float bezelPx,
        float sweepPos,
        PluginSettings settings, Vector4 inputUv, Vector2 halfTexel)
    {
        var cb = BuildGlassParams(winW, winH, padLeft, padTop, capW, capH, dpiScale, bezelPx, sweepPos, settings, inputUv, halfTexel, _sampledLuminance);
        WriteConstants(_ctx11!, _glassCB!, cb);
    }

    private static void WriteConstants<T>(ID3D11DeviceContext context, ID3D11Buffer buffer, T constants) where T : struct
    {
        var mapped = context.Map(buffer, 0, MapMode.WriteDiscard);
        try { Marshal.StructureToPtr(constants, mapped.DataPointer, false); }
        finally { context.Unmap(buffer, 0); }
    }

    private static LiquidGlassParamsCB BuildGlassParams(int winW, int winH, int padLeft, int padTop, int capW, int capH,
        double dpiScale, float bezelPx, float sweepPos, PluginSettings settings, Vector4 inputUv, Vector2 halfTexel, double sampledLuminance)
    {
        bool isLight = settings.StyleMode == GlassStyleMode.LightFrost;
        float tintAlpha = (float)Math.Clamp(settings.TintOpacity, 0.04, 0.85);
        if (settings.AdaptiveContrast)
        {
            if (isLight)
                tintAlpha = Math.Max(tintAlpha, (float)(0.42 + (1.0 - sampledLuminance) * 0.28));
            else
                tintAlpha = Math.Max(tintAlpha, (float)(0.30 + sampledLuminance * 0.34));
        }

        // Neutral Regular Dark (#222226) or Regular Light (#F8F8FA)
        Vector4 scrim = isLight
            ? new Vector4(248f / 255f, 248f / 255f, 250f / 255f, Math.Clamp(tintAlpha, 0.05f, 0.82f))
            : new Vector4(34f / 255f, 34f / 255f, 38f / 255f, Math.Clamp(tintAlpha, 0.05f, 0.78f));

        float lumaSlope = isLight ? 0.78f : 0.58f;
        float lumaIntercept = isLight ? 0.18f : (34f / 255f);

        float slabBase = (float)Math.Clamp(settings.RefractionStrength * 0.45 * dpiScale, 0.0, 24.0);
        float effBezel = (float)Math.Clamp(bezelPx * (0.4 + settings.RefractionStrength / 26.0), 4.0, 64.0);

        var cb = new LiquidGlassParamsCB
        {
            SizePx = new Vector2(winW, winH),
            PaddingPx = new Vector2(padLeft, padTop),
            CaptureSizePx = new Vector2(capW, capH),
            CornerRadiusPx = (float)(settings.CornerRadius * dpiScale),
            BezelWidthPx = effBezel,
            SlabBasePx = slabBase,
            RefractiveIndex = 1.5168f,
            DispersionGain = (float)Math.Clamp(settings.EdgeDispersion * 22.0, 0.0, 20.0),
            Saturation = (float)Math.Clamp(settings.Vibrancy, 0.7, 1.8),
            LumaSlope = lumaSlope,
            LumaIntercept = lumaIntercept,
            RimIntensity = (float)Math.Clamp(settings.RimHighlight * 1.4, 0.0, 2.2),
            DimmingAlpha = 0.0f,
            VariantScrim = scrim,
            SweepPos = sweepPos,
            SweepIntensity = settings.MirrorSweep == MirrorSweepMode.Off ? 0.0f : (float)Math.Clamp(settings.SweepIntensity, 0.0, 0.55),
            SweepWidth = 0.22f,
            SurfaceGloss = (float)Math.Clamp(settings.SurfaceGloss, 0.0, 0.40),
            InputUv = inputUv, InputHalfTexel = halfTexel
        };

        return cb;
    }

    public bool HasPendingLuminance => _lumaPending;

    private void QueueLuminance(ID3D11Texture2D? direct = null, int offsetX = 0, int offsetY = 0)
    {
        var source = direct ?? _captureTex;
        if (_ctx11 is null || source is null || _stagingLumaTex is null) return;
        int x = offsetX + _capW / 2, y = offsetY + _capH / 2;
        var box = new Box(x, y, 0, x + 1, y + 1, 1);
        _ctx11.CopySubresourceRegion(_stagingLumaTex, 0, 0, 0, 0, source, 0, box);
        _lumaPending = true;
    }

    private unsafe bool TryReadLuminance()
    {
        if (!_lumaPending || _ctx11 is null || _stagingLumaTex is null) return false;
        var result = _ctx11.Map(_stagingLumaTex, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait, out var mapped);
        if (!result.Success)
        {
            // DXGI_ERROR_WAS_STILL_DRAWING is expected for a pending GPU readback.
            if (result.Code == unchecked((int)0x887A000A)) return false;
            result.CheckError();
            return false;
        }
        try
        {
            byte* px = (byte*)mapped.DataPointer;
            double luma = (0.2126 * px[2] + 0.7152 * px[1] + 0.0722 * px[0]) / 255.0;
            bool changed = Math.Abs(luma - _sampledLuminance) > 0.001;
            _sampledLuminance = luma;
            return changed;
        }
        finally
        {
            _ctx11.Unmap(_stagingLumaTex, 0);
            _lumaPending = false;
        }
    }

    private Texture2DDescription CaptureDescription(int w, int h) => new()
    {
        Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1,
        Format = Vortice.DXGI.Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
        Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget
    };

    private void EnsureCaptureTargets(int capW, int capH, float blurPx,
        bool needUpload = true, bool needBlur = true, bool needLuma = true)
    {
        int blurW = RenderingPolicy.BlurTargetSize(capW, blurPx), blurH = RenderingPolicy.BlurTargetSize(capH, blurPx);
        if (_capW != capW || _capH != capH || _blurW != blurW || _blurH != blurH)
        {
            CacheCurrentCapture();
            _captureSrv?.Dispose(); _captureSrv = null; _captureTex?.Dispose(); _captureTex = null;
            _blurHSrv?.Dispose(); _blurHSrv = null; _blurHRtv?.Dispose(); _blurHRtv = null; _blurHTex?.Dispose(); _blurHTex = null;
            _blurVSrv?.Dispose(); _blurVSrv = null; _blurVRtv?.Dispose(); _blurVRtv = null; _blurVTex?.Dispose(); _blurVTex = null;
            _capW = capW; _capH = capH; _blurW = blurW; _blurH = blurH;
            _hasCapture = _hasCapturedOnce = _blurValid = _outputValid = _privateOpticalPending = false;
            var cache = blurW < capW || blurH < capH ? _halfCaptureCache : _fullCaptureCache;
            if (cache.Take(capW, capH) is { } cached)
            {
                _captureTex = cached.Capture; _captureSrv = cached.CaptureView;
                _blurHTex = cached.Horizontal; _blurHRtv = cached.HorizontalTarget; _blurHSrv = cached.HorizontalView;
                _blurVTex = cached.Vertical; _blurVRtv = cached.VerticalTarget; _blurVSrv = cached.VerticalView;
                CaptureCacheHits++;
            }
        }
        if (needUpload && _captureTex == null)
        {
            _captureTex = _dev11!.CreateTexture2D(CaptureDescription(capW, capH));
            _captureSrv = _dev11.CreateShaderResourceView(_captureTex);
            _hasCapture = false; CaptureAllocations++;
        }
        if (needBlur && blurPx > .25f) EnsureBlurTargets();
        if (needLuma && _stagingLumaTex == null)
        {
            _stagingLumaTex = _dev11!.CreateTexture2D(new Texture2DDescription
            {
                Width = 1, Height = 1, MipLevels = 1, ArraySize = 1,
                Format = Vortice.DXGI.Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read
            });
        }
    }

    private void EnsureBlurTargets()
    {
        if (_blurHTex != null && _blurVTex != null && _blurHRtv != null && _blurHSrv != null && _blurVRtv != null && _blurVSrv != null) return;
        var desc = CaptureDescription(_blurW, _blurH);
        _blurHTex = _dev11!.CreateTexture2D(desc);
        _blurHRtv = _dev11.CreateRenderTargetView(_blurHTex);
        _blurHSrv = _dev11.CreateShaderResourceView(_blurHTex);
        _blurVTex = _dev11.CreateTexture2D(desc);
        _blurVRtv = _dev11.CreateRenderTargetView(_blurVTex);
        _blurVSrv = _dev11.CreateShaderResourceView(_blurVTex);
        _blurValid = false;
        CaptureAllocations++;
    }

    private void TrimIdleCaches()
    {
        var memory = GC.GetGCMemoryInfo();
        bool pressure = memory.HighMemoryLoadThresholdBytes > 0 && memory.MemoryLoadBytes >= memory.HighMemoryLoadThresholdBytes;
        _surfaceCache.TrimTo(pressure ? 0 : 8_000_000);
        _fullCaptureCache.TrimTo(pressure ? 0 : 8_000_000);
        _halfCaptureCache.TrimTo(pressure ? 0 : 8_000_000);
    }

    private void DiscardPendingSurface()
    {
        _pendingSurface?.Dispose(); _pendingSurface = null;
        _pendingWidth = _pendingHeight = 0;
    }

    private void PrepareOutputSurface(int width, int height)
    {
        if (_pendingSurface != null && _pendingWidth == width && _pendingHeight == height) return;
        DiscardPendingSurface();
        if (!RenderingPolicy.IsFrameSizeValid(width, height))
            throw new InvalidOperationException("Presentation surface exceeds supported size.");
        _journal.Write("GPU", $"Prepare shared presentation surface {_outW}x{_outH} -> {width}x{height}");
        var cached = _surfaceCache.Take(width, height);
        if (cached != null) { _pendingSurface = cached; SurfaceCacheHits++; }
        else
        {
            ID3D11Texture2D? shared = null, optical = null;
            ID3D11RenderTargetView? sharedView = null, opticalView = null;
            IDirect3DTexture9? texture9 = null;
            IDirect3DSurface9? surface9 = null;
            try
            {
                var desc = CaptureDescription(width, height);
                desc.MiscFlags = ResourceOptionFlags.Shared;
                shared = _dev11!.CreateTexture2D(desc);
                sharedView = _dev11.CreateRenderTargetView(shared);
                desc.MiscFlags = ResourceOptionFlags.None;
                optical = _dev11.CreateTexture2D(desc);
                opticalView = _dev11.CreateRenderTargetView(optical);
                _ctx11!.ClearRenderTargetView(sharedView, new Vortice.Mathematics.Color4(0f,0f,0f,0f));
                _ctx11.Flush();
                using var resource = shared.QueryInterface<IDXGIResource>();
                IntPtr handle = resource.SharedHandle;
                texture9 = _dev9!.CreateTexture((uint)width, (uint)height, 1, Vortice.Direct3D9.Usage.RenderTarget,
                    Vortice.Direct3D9.Format.A8R8G8B8, Pool.Default, ref handle);
                surface9 = texture9.GetSurfaceLevel(0);
                _pendingSurface = new(shared, sharedView, optical, opticalView, texture9, surface9);
                shared = optical = null; sharedView = opticalView = null; texture9 = null; surface9 = null;
                SurfaceAllocations++;
            }
            finally
            {
                surface9?.Dispose(); texture9?.Dispose(); opticalView?.Dispose(); optical?.Dispose();
                sharedView?.Dispose(); shared?.Dispose();
            }
        }
        _pendingWidth = width; _pendingHeight = height;
    }

    private void CommitPendingSurface()
    {
        var ready = _pendingSurface ?? throw new InvalidOperationException("No prepared presentation surface.");
        CacheCurrentSurface();
        _sharedSurf9?.Dispose(); _sharedTex9?.Dispose(); _opticalRtv?.Dispose(); _opticalTex?.Dispose();
        _outputRtv11?.Dispose(); _outputTex11?.Dispose();
        _outputTex11 = ready.Shared; _outputRtv11 = ready.SharedView;
        _opticalTex = ready.Optical; _opticalRtv = ready.OpticalView;
        _sharedTex9 = ready.Texture9; _sharedSurf9 = ready.Surface9;
        _outW = _pendingWidth; _outH = _pendingHeight;
        _pendingSurface = null; _pendingWidth = _pendingHeight = 0;
    }

    private void EnsureGdiBuffers(int w, int h)
    {
        if (_memDc != IntPtr.Zero && _dibBits != IntPtr.Zero && _gdiW == w && _gdiH == h) return;
        ReleaseGdiBuffers();

        _gdiW = w;
        _gdiH = h;

        IntPtr screenDc = Win32Interop.GetDC(IntPtr.Zero);
        try
        {
            _memDc = Win32Interop.CreateCompatibleDC(screenDc);
            var bmi = new Win32Interop.BITMAPINFO();
            bmi.bmiHeader.biSize = (uint)Marshal.SizeOf<Win32Interop.BITMAPINFOHEADER>();
            bmi.bmiHeader.biWidth = w;
            bmi.bmiHeader.biHeight = -h;
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = 0;

            _dibBitmap = Win32Interop.CreateDIBSection(_memDc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
            if (_dibBitmap != IntPtr.Zero)
                _oldBitmap = Win32Interop.SelectObject(_memDc, _dibBitmap);
        }
        finally
        {
            Win32Interop.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void ReleaseGdiBuffers()
    {
        if (_memDc != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero) { Win32Interop.SelectObject(_memDc, _oldBitmap); _oldBitmap = IntPtr.Zero; }
            if (_dibBitmap != IntPtr.Zero) { Win32Interop.DeleteObject(_dibBitmap); _dibBitmap = IntPtr.Zero; }
            Win32Interop.DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }
        _dibBits = IntPtr.Zero;
    }

    private void CleanupResources(bool presentationLocked = false)
    {
        _presentedSurface = IntPtr.Zero;
        DiscardPendingSurface();
        _surfaceCache.Dispose(); _fullCaptureCache.Dispose(); _halfCaptureCache.Dispose();
        _windowCaptureProtection = false; RenderDeferred = false; _privateOpticalPending = false;
        StopAsyncOptical(); ResetAsyncTrial();
        ClearDirectView(); _lastDirectSampling = _directSamplingFailed = false;
        ConsecutivePresentationDeferrals = 0; _deferralStarted = 0;
        ReleaseGdiBuffers();

        if (_d3dImage != null && _d3dImage.CheckAccess())
        {
            try
            {
                if (presentationLocked) _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
                else
                {
                    using var lease = PresentationLock.TryAcquire(_d3dImage, 0);
                    if (lease.Acquired) _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
                    // If WPF is still using the back buffer, it holds its own COM
                    // reference. Drop our D3DImage rather than block the UI.
                    else _d3dImage = null;
                }
            }
            catch { }
        }

        _sharedSurf9?.Dispose(); _sharedSurf9 = null;
        _sharedTex9?.Dispose(); _sharedTex9 = null;
        _opticalRtv?.Dispose(); _opticalRtv = null;
        _opticalTex?.Dispose(); _opticalTex = null;
        _outputRtv11?.Dispose(); _outputRtv11 = null;
        _outputTex11?.Dispose(); _outputTex11 = null;
        _stagingLumaTex?.Dispose(); _stagingLumaTex = null;

        _captureSrv?.Dispose(); _captureSrv = null;
        _captureTex?.Dispose(); _captureTex = null;
        _blurHSrv?.Dispose(); _blurHSrv = null;
        _blurHRtv?.Dispose(); _blurHRtv = null;
        _blurHTex?.Dispose(); _blurHTex = null;
        _blurVSrv?.Dispose(); _blurVSrv = null;
        _blurVRtv?.Dispose(); _blurVRtv = null;
        _blurVTex?.Dispose(); _blurVTex = null;
        _hasCapture = false; _hasCapturedOnce = false; _lumaPending = false;
        _blurValid = false; _outputValid = false; _lumaDirty = false; _duplicationLost = false;
        _lastGdiPixels = []; _lastGdiTickMs = 0; _sampledLuminance = 0.2;
        _dxgiSupported = false; _outputBounds = default;
        _dirtyRects = new RawRect[64]; _moveRects = new OutduplMoveRect[64];

        _duplication?.Dispose(); _duplication = null;
        _blurCB?.Dispose(); _blurCB = null;
        _glassCB?.Dispose(); _glassCB = null;
        _linearClamp?.Dispose(); _linearClamp = null;
        _fullscreenVS?.Dispose(); _fullscreenVS = null;
        _blurPS?.Dispose(); _blurPS = null;
        _liquidGlassPS?.Dispose(); _liquidGlassPS = null;
        _optimizedGlassPS?.Dispose(); _optimizedGlassPS = null;

        _passTimer.Dispose(); _uploadTimer.Dispose(); _sharedCopyTimer.Dispose();
        _uploadCpu.Take(); _sharedCopyCpu.Take();
        _uploadedSnapshot = null; _capW = _capH = _blurW = _blurH = _outW = _outH = 0;
        OpticsStatus = "Original";
        _dev9?.Dispose(); _dev9 = null;
        _d3d9?.Dispose(); _d3d9 = null;
        _ctx11?.Dispose(); _ctx11 = null;
        _dev11?.Dispose(); _dev11 = null;
        _initialized = false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CleanupResources();
    }
}

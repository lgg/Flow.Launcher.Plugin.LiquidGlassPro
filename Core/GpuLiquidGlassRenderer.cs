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

internal sealed class GpuLiquidGlassRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BlurParamsCB
    {
        public Vector2 TexelSize;
        public Vector2 Direction;
        public float BlurRadiusPx;
        public Vector3 Pad;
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
    }

    private readonly IPublicAPI _api;
    private D3DImage? _d3dImage;

    private ID3D11Device? _dev11;
    private ID3D11DeviceContext? _ctx11;
    private IDirect3D9Ex? _d3d9;
    private IDirect3DDevice9Ex? _dev9;

    private ID3D11VertexShader? _fullscreenVS;
    private ID3D11PixelShader? _blurPS;
    private ID3D11PixelShader? _liquidGlassPS;
    private ID3D11SamplerState? _linearClamp;
    private ID3D11Buffer? _blurCB;
    private ID3D11Buffer? _glassCB;

    // DXGI Desktop Duplication state
    private IDXGIOutputDuplication? _duplication;
    private RawRect _outputBounds;
    private ID3D11Texture2D? _desktopCacheTex;
    private int _desktopCacheW;
    private int _desktopCacheH;
    private bool _dxgiSupported = true;
    private bool _hasCachedDesktopFrame;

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
    private ID3D11Texture2D? _stagingLumaTex;
    private IDirect3DTexture9? _sharedTex9;
    private IDirect3DSurface9? _sharedSurf9;

    private double _sampledLuminance = 0.2;
    private long _frameCounter;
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
    public bool IsReady => _initialized && !_failedPermanently;
    public double AverageLuminance => _sampledLuminance;

    public GpuLiquidGlassRenderer(IPublicAPI api)
    {
        _api = api;
    }

    public bool EnsureInitialized(int monitorPointX, int monitorPointY)
    {
        if (_disposed || _failedPermanently) return false;
        if (_initialized) return true;
        _d3dImage ??= new D3DImage();

        try
        {
            if (!TryCreateDevicesForPoint(monitorPointX, monitorPointY))
            {
                _failedPermanently = true;
                return false;
            }

            if (!CompileShaders())
            {
                _failedPermanently = true;
                return false;
            }

            _linearClamp = _dev11!.CreateSamplerState(SamplerDescription.LinearClamp);
            _blurCB = _dev11.CreateBuffer((uint)Marshal.SizeOf<BlurParamsCB>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write);
            _glassCB = _dev11.CreateBuffer((uint)Marshal.SizeOf<LiquidGlassParamsCB>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write);

            _initialized = true;
            return true;
        }
        catch (Exception ex)
        {
            _api.LogError(nameof(GpuLiquidGlassRenderer), $"GPU init failed: {ex.Message}");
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

        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            bool keepAdapter = false;
            for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
            {
                var bounds = output.Description.DesktopCoordinates;
                if (px >= bounds.Left && px < bounds.Right && py >= bounds.Top && py < bounds.Bottom)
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
                    _api.LogWarn(nameof(GpuLiquidGlassRenderer), $"DXGI Desktop Duplication unavailable ({ex.Message}); using GPU BitBlt upload fallback.");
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

        _d3d9 = Direct3DCreate9Ex();
        var pp = new Vortice.Direct3D9.PresentParameters
        {
            Windowed = true,
            SwapEffect = Vortice.Direct3D9.SwapEffect.Discard,
            BackBufferFormat = Vortice.Direct3D9.Format.Unknown,
            BackBufferCount = 1,
            BackBufferWidth = 1,
            BackBufferHeight = 1
        };
        _dev9 = _d3d9.CreateDeviceEx(0, DeviceType.Hardware, IntPtr.Zero,
            CreateFlags.HardwareVertexProcessing | CreateFlags.Multithreaded | CreateFlags.FpuPreserve, pp);

        return _dev11 != null && _ctx11 != null && _dev9 != null;
    }

    private bool CompileShaders()
    {
        const string res = "Flow.Launcher.Plugin.LiquidGlassPro.Shaders.LiquidGlassGpu.hlsl";
        byte[]? vsBytes = ShaderCompiler.CompileEmbeddedHlsl(res, "FullscreenVS", "vs_5_0", out string? vsErr);
        if (vsBytes is null)
        {
            _api.LogError(nameof(GpuLiquidGlassRenderer), $"VS compile failed: {vsErr}");
            return false;
        }

        byte[]? blurBytes = ShaderCompiler.CompileEmbeddedHlsl(res, "SeparableBlurPS", "ps_5_0", out string? blurErr);
        if (blurBytes is null)
        {
            _api.LogError(nameof(GpuLiquidGlassRenderer), $"BlurPS compile failed: {blurErr}");
            return false;
        }

        byte[]? glassBytes = ShaderCompiler.CompileEmbeddedHlsl(res, "LiquidGlassPS", "ps_5_0", out string? glassErr);
        if (glassBytes is null)
        {
            _api.LogError(nameof(GpuLiquidGlassRenderer), $"LiquidGlassPS compile failed: {glassErr}");
            return false;
        }

        _fullscreenVS = _dev11!.CreateVertexShader(vsBytes);
        _blurPS = _dev11.CreatePixelShader(blurBytes);
        _liquidGlassPS = _dev11.CreatePixelShader(glassBytes);
        return true;
    }

    public bool RenderFrame(
        int winScreenX,
        int winScreenY,
        int winPxW,
        int winPxH,
        double dpiScale,
        float sweepPos,
        PluginSettings settings)
    {
        if (_disposed || _failedPermanently) return false;
        if (winPxW < 2 || winPxH < 2) return false;

        if (!_initialized && !EnsureInitialized(winScreenX + winPxW / 2, winScreenY + winPxH / 2))
            return false;

        float bezelPx = (float)Math.Clamp(settings.BezelWidth * dpiScale, 6.0, 80.0);
        int padDesired = (int)Math.Ceiling(bezelPx);

        int capLeft = winScreenX - padDesired;
        int capTop = winScreenY - padDesired;
        int capRight = winScreenX + winPxW + padDesired;
        int capBottom = winScreenY + winPxH + padDesired;

        // Clamp capture region to desktop output bounds when using DXGI duplication
        if (_dxgiSupported && _outputBounds.Right > _outputBounds.Left)
        {
            capLeft = Math.Max(capLeft, _outputBounds.Left);
            capTop = Math.Max(capTop, _outputBounds.Top);
            capRight = Math.Min(capRight, _outputBounds.Right);
            capBottom = Math.Min(capBottom, _outputBounds.Bottom);
        }

        int capW = Math.Max(4, capRight - capLeft);
        int capH = Math.Max(4, capBottom - capTop);
        int actualPadLeft = Math.Max(0, winScreenX - capLeft);
        int actualPadTop = Math.Max(0, winScreenY - capTop);

        EnsureCaptureTargets(capW, capH);
        EnsureOutputTargets(winPxW, winPxH);

        bool geometryChanged = capLeft != _lastCapLeft || capTop != _lastCapTop || capW != _lastCapW || capH != _lastCapH;
        long nowMs = Environment.TickCount64;

        bool captured;
        if (_dxgiSupported)
        {
            captured = CaptureViaDxgi(capLeft, capTop, capW, capH);
        }
        else if (!_hasCapturedOnce || geometryChanged || (nowMs - _lastGdiTickMs) >= 33)
        {
            captured = CaptureViaGdiUpload(capLeft, capTop, capW, capH);
            if (captured)
            {
                _hasCapturedOnce = true;
                _lastGdiTickMs = nowMs;
            }
        }
        else
        {
            // Reuse GPU backdrop texture between 30Hz GDI captures so mirror sweep animates at locked VSync!
            captured = true;
        }

        _lastCapLeft = capLeft;
        _lastCapTop = capTop;
        _lastCapW = capW;
        _lastCapH = capH;

        if (!captured)
            return false;

        RunGpuPasses(winPxW, winPxH, actualPadLeft, actualPadTop, capW, capH, dpiScale, bezelPx, sweepPos, settings);

        // Periodically sample average luminance on tiny staging copy if adaptive contrast is enabled
        if (settings.AdaptiveContrast && (_frameCounter++ % 6 == 0))
            UpdateAverageLuminance();

        var d3dImg = _d3dImage ??= new D3DImage();
        d3dImg.Lock();
        try
        {
            d3dImg.AddDirtyRect(new Int32Rect(0, 0, winPxW, winPxH));
        }
        finally
        {
            d3dImg.Unlock();
        }

        return true;
    }

    private bool CaptureViaDxgi(int capLeft, int capTop, int capW, int capH)
    {
        if (_duplication is null || _dev11 is null || _ctx11 is null || _captureTex is null)
            return false;

        var res = _duplication.AcquireNextFrame(0, out _, out var desktopResource);
        if (res.Success && desktopResource != null)
        {
            try
            {
                using var frameTex = desktopResource.QueryInterface<ID3D11Texture2D>();
                var fd = frameTex.Description;
                EnsureDesktopCache((int)fd.Width, (int)fd.Height, fd.Format);
                _ctx11.CopyResource(_desktopCacheTex!, frameTex);
                _hasCachedDesktopFrame = true;
            }
            finally
            {
                desktopResource.Dispose();
                try { _duplication.ReleaseFrame(); } catch { }
            }
        }
        else if (res != Vortice.DXGI.ResultCode.WaitTimeout)
        {
            // Access lost or display mode changed -> try re-creating duplication once or fall back to GDI upload
            if (res == Vortice.DXGI.ResultCode.AccessLost || res == Vortice.DXGI.ResultCode.InvalidCall)
            {
                _dxgiSupported = false;
                _duplication.Dispose();
                _duplication = null;
                return CaptureViaGdiUpload(capLeft, capTop, capW, capH);
            }
        }

        if (!_hasCachedDesktopFrame || _desktopCacheTex is null)
            return false;

        int relLeft = Math.Clamp(capLeft - _outputBounds.Left, 0, Math.Max(0, _desktopCacheW - 1));
        int relTop = Math.Clamp(capTop - _outputBounds.Top, 0, Math.Max(0, _desktopCacheH - 1));
        int copyW = Math.Min(capW, _desktopCacheW - relLeft);
        int copyH = Math.Min(capH, _desktopCacheH - relTop);
        if (copyW <= 0 || copyH <= 0) return false;

        var srcBox = new Box(relLeft, relTop, 0, relLeft + copyW, relTop + copyH, 1);
        _ctx11.CopySubresourceRegion(_captureTex, 0, 0, 0, 0, _desktopCacheTex, 0, srcBox);
        return true;
    }

    private unsafe bool CaptureViaGdiUpload(int capLeft, int capTop, int capW, int capH)
    {
        if (_ctx11 is null || _captureTex is null) return false;

        EnsureGdiBuffers(capW, capH);
        if (_memDc == IntPtr.Zero || _dibBits == IntPtr.Zero) return false;

        IntPtr screenDc = Win32Interop.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return false;
        try
        {
            if (!Win32Interop.BitBlt(_memDc, 0, 0, capW, capH, screenDc, capLeft, capTop, Win32Interop.SRCCOPY))
                return false;
        }
        finally
        {
            Win32Interop.ReleaseDC(IntPtr.Zero, screenDc);
        }

        _ctx11.UpdateSubresource(_captureTex, 0, null, _dibBits, (uint)(capW * 4), 0);
        return true;
    }

    private void RunGpuPasses(
        int winW, int winH,
        int padLeft, int padTop,
        int capW, int capH,
        double dpiScale,
        float bezelPx,
        float sweepPos,
        PluginSettings settings)
    {
        var ctx = _ctx11!;
        ctx.IASetInputLayout(null);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(_fullscreenVS);
        ctx.PSSetSampler(0, _linearClamp);

        float blurPx = (float)Math.Clamp(settings.BlurRadius * dpiScale, 0.0, 36.0);

        // Pass 1: Horizontal Gaussian Blur -> _blurHRtv
        UpdateBlurCB(1.0f / capW, 1.0f / capH, 1.0f, 0.0f, blurPx);
        ctx.RSSetViewport(0, 0, capW, capH);
        ctx.OMSetRenderTargets(_blurHRtv!);
        ctx.PSSetShader(_blurPS);
        ctx.PSSetConstantBuffer(0, _blurCB);
        ctx.PSSetShaderResource(0, _captureSrv!);
        ctx.Draw(3, 0);

        // Unbind SRV before using as RTV
        ctx.PSSetShaderResource(0, null!);

        // Pass 2: Vertical Gaussian Blur -> _blurVRtv
        UpdateBlurCB(1.0f / capW, 1.0f / capH, 0.0f, 1.0f, blurPx);
        ctx.OMSetRenderTargets(_blurVRtv!);
        ctx.PSSetShaderResource(0, _blurHSrv!);
        ctx.Draw(3, 0);
        ctx.PSSetShaderResource(0, null!);

        // Pass 3: Apple Liquid Glass Optical Shader -> _outputRtv11 (shared with D3D9Ex -> D3DImage)
        UpdateGlassCB(winW, winH, padLeft, padTop, capW, capH, dpiScale, bezelPx, sweepPos, settings);
        ctx.RSSetViewport(0, 0, winW, winH);
        ctx.OMSetRenderTargets(_outputRtv11!);
        ctx.PSSetShader(_liquidGlassPS);
        ctx.PSSetConstantBuffer(0, _glassCB);
        ctx.PSSetShaderResource(0, _blurVSrv!);
        ctx.Draw(3, 0);

        ctx.PSSetShaderResource(0, null!);
        ctx.OMSetRenderTargets((ID3D11RenderTargetView)null!);
        ctx.Flush();
    }

    private void UpdateBlurCB(float invW, float invH, float dirX, float dirY, float blurPx)
    {
        var cb = new BlurParamsCB
        {
            TexelSize = new Vector2(invW, invH),
            Direction = new Vector2(dirX, dirY),
            BlurRadiusPx = blurPx
        };
        var mapped = _ctx11!.Map(_blurCB!, 0, MapMode.WriteDiscard);
        Marshal.StructureToPtr(cb, mapped.DataPointer, false);
        _ctx11.Unmap(_blurCB!, 0);
    }

    private void UpdateGlassCB(
        int winW, int winH,
        int padLeft, int padTop,
        int capW, int capH,
        double dpiScale,
        float bezelPx,
        float sweepPos,
        PluginSettings settings)
    {
        bool isLight = settings.StyleMode == GlassStyleMode.LightFrost;
        float tintAlpha = (float)Math.Clamp(settings.TintOpacity, 0.04, 0.85);
        if (settings.AdaptiveContrast)
        {
            if (isLight)
                tintAlpha = Math.Max(tintAlpha, (float)(0.42 + (1.0 - _sampledLuminance) * 0.28));
            else
                tintAlpha = Math.Max(tintAlpha, (float)(0.30 + _sampledLuminance * 0.34));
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
            SurfaceGloss = (float)Math.Clamp(settings.SurfaceGloss, 0.0, 0.40)
        };

        var mapped = _ctx11!.Map(_glassCB!, 0, MapMode.WriteDiscard);
        Marshal.StructureToPtr(cb, mapped.DataPointer, false);
        _ctx11.Unmap(_glassCB!, 0);
    }

    private unsafe void UpdateAverageLuminance()
    {
        if (_ctx11 is null || _outputTex11 is null || _stagingLumaTex is null) return;
        try
        {
            // Sample center pixel from output or blurV (1x1 copy from _blurVTex center)
            var box = new Box(_capW / 2, _capH / 2, 0, _capW / 2 + 1, _capH / 2 + 1, 1);
            _ctx11.CopySubresourceRegion(_stagingLumaTex, 0, 0, 0, 0, _captureTex!, 0, box);
            var mapped = _ctx11.Map(_stagingLumaTex, 0, MapMode.Read);
            try
            {
                byte* px = (byte*)mapped.DataPointer;
                double b = px[0] / 255.0;
                double g = px[1] / 255.0;
                double r = px[2] / 255.0;
                double luma = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                _sampledLuminance = _sampledLuminance * 0.6 + luma * 0.4;
            }
            finally
            {
                _ctx11.Unmap(_stagingLumaTex, 0);
            }
        }
        catch { }
    }

    private void EnsureDesktopCache(int w, int h, Vortice.DXGI.Format fmt)
    {
        if (_desktopCacheTex != null && _desktopCacheW == w && _desktopCacheH == h) return;
        _desktopCacheTex?.Dispose();
        _desktopCacheW = w;
        _desktopCacheH = h;
        _desktopCacheTex = _dev11!.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = fmt,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.None
        });
    }

    private void EnsureCaptureTargets(int capW, int capH)
    {
        if (_captureTex != null && _capW == capW && _capH == capH) return;

        _captureSrv?.Dispose(); _captureTex?.Dispose();
        _blurHSrv?.Dispose(); _blurHRtv?.Dispose(); _blurHTex?.Dispose();
        _blurVSrv?.Dispose(); _blurVRtv?.Dispose(); _blurVTex?.Dispose();

        _capW = capW;
        _capH = capH;

        var desc = new Texture2DDescription
        {
            Width = (uint)capW,
            Height = (uint)capH,
            MipLevels = 1,
            ArraySize = 1,
            Format = Vortice.DXGI.Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget
        };

        _captureTex = _dev11!.CreateTexture2D(desc);
        _captureSrv = _dev11.CreateShaderResourceView(_captureTex);

        _blurHTex = _dev11.CreateTexture2D(desc);
        _blurHRtv = _dev11.CreateRenderTargetView(_blurHTex);
        _blurHSrv = _dev11.CreateShaderResourceView(_blurHTex);

        _blurVTex = _dev11.CreateTexture2D(desc);
        _blurVRtv = _dev11.CreateRenderTargetView(_blurVTex);
        _blurVSrv = _dev11.CreateShaderResourceView(_blurVTex);

        if (_stagingLumaTex is null)
        {
            _stagingLumaTex = _dev11.CreateTexture2D(new Texture2DDescription
            {
                Width = 1,
                Height = 1,
                MipLevels = 1,
                ArraySize = 1,
                Format = Vortice.DXGI.Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                CPUAccessFlags = CpuAccessFlags.Read
            });
        }
    }

    private void EnsureOutputTargets(int winW, int winH)
    {
        if (_outputTex11 != null && _outW == winW && _outH == winH) return;

        var d3dImg = _d3dImage ??= new D3DImage();
        d3dImg.Lock();
        try
        {
            d3dImg.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
        }
        finally
        {
            d3dImg.Unlock();
        }

        _sharedSurf9?.Dispose(); _sharedSurf9 = null;
        _sharedTex9?.Dispose(); _sharedTex9 = null;
        _outputRtv11?.Dispose(); _outputRtv11 = null;
        _outputTex11?.Dispose(); _outputTex11 = null;

        _outW = winW;
        _outH = winH;

        _outputTex11 = _dev11!.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)winW,
            Height = (uint)winH,
            MipLevels = 1,
            ArraySize = 1,
            Format = Vortice.DXGI.Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            MiscFlags = ResourceOptionFlags.Shared
        });
        _outputRtv11 = _dev11.CreateRenderTargetView(_outputTex11);

        using var dxgiRes = _outputTex11.QueryInterface<IDXGIResource>();
        IntPtr sharedHandle = dxgiRes.SharedHandle;

        try
        {
            _sharedTex9 = _dev9!.CreateTexture((uint)winW, (uint)winH, 1, Vortice.Direct3D9.Usage.RenderTarget,
                Vortice.Direct3D9.Format.A8R8G8B8, Pool.Default, ref sharedHandle);
            _sharedSurf9 = _sharedTex9.GetSurfaceLevel(0);
        }
        catch (Exception ex) when (_dxgiSupported)
        {
            // On hybrid-GPU laptops where the display adapter != D3D9 adapter 0, fall back to default D3D11 device + BitBlt GPU upload.
            _api.LogWarn(nameof(GpuLiquidGlassRenderer), $"Shared handle across adapters failed ({ex.Message}); switching D3D11 to primary adapter.");
            _dxgiSupported = false;
            _duplication?.Dispose(); _duplication = null;
            _desktopCacheTex?.Dispose(); _desktopCacheTex = null;
            _sharedSurf9?.Dispose(); _sharedSurf9 = null;
            _sharedTex9?.Dispose(); _sharedTex9 = null;
            _outputRtv11?.Dispose(); _outputRtv11 = null;
            _outputTex11?.Dispose(); _outputTex11 = null;
            _captureSrv?.Dispose(); _captureSrv = null;
            _captureTex?.Dispose(); _captureTex = null;
            _blurHSrv?.Dispose(); _blurHSrv = null; _blurHRtv?.Dispose(); _blurHRtv = null; _blurHTex?.Dispose(); _blurHTex = null;
            _blurVSrv?.Dispose(); _blurVSrv = null; _blurVRtv?.Dispose(); _blurVRtv = null; _blurVTex?.Dispose(); _blurVTex = null;
            _stagingLumaTex?.Dispose(); _stagingLumaTex = null;
            _blurCB?.Dispose(); _blurCB = null;
            _glassCB?.Dispose(); _glassCB = null;
            _linearClamp?.Dispose(); _linearClamp = null;
            _fullscreenVS?.Dispose(); _fullscreenVS = null;
            _blurPS?.Dispose(); _blurPS = null;
            _liquidGlassPS?.Dispose(); _liquidGlassPS = null;
            _ctx11?.Dispose(); _ctx11 = null;
            _dev11?.Dispose(); _dev11 = null;

            D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
                new[] { FeatureLevel.Level_11_0, FeatureLevel.Level_10_1 }, out _dev11).CheckError();
            _ctx11 = _dev11!.ImmediateContext;
            CompileShaders();
            _linearClamp = _dev11.CreateSamplerState(SamplerDescription.LinearClamp);
            _blurCB = _dev11.CreateBuffer((uint)Marshal.SizeOf<BlurParamsCB>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write);
            _glassCB = _dev11.CreateBuffer((uint)Marshal.SizeOf<LiquidGlassParamsCB>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write);
            EnsureCaptureTargets(_capW, _capH);
            EnsureOutputTargets(winW, winH);
            return;
        }

        d3dImg.Lock();
        try
        {
            d3dImg.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _sharedSurf9.NativePointer, true);
        }
        finally
        {
            d3dImg.Unlock();
        }
    }

    private void EnsureGdiBuffers(int w, int h)
    {
        if (_memDc != IntPtr.Zero && _gdiW == w && _gdiH == h) return;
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

    private void CleanupResources()
    {
        ReleaseGdiBuffers();

        if (_d3dImage != null && _d3dImage.CheckAccess())
        {
            try
            {
                _d3dImage.Lock();
                _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
                _d3dImage.Unlock();
            }
            catch { }
        }

        _sharedSurf9?.Dispose(); _sharedSurf9 = null;
        _sharedTex9?.Dispose(); _sharedTex9 = null;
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
        _desktopCacheTex?.Dispose(); _desktopCacheTex = null;

        _duplication?.Dispose(); _duplication = null;
        _blurCB?.Dispose(); _blurCB = null;
        _glassCB?.Dispose(); _glassCB = null;
        _linearClamp?.Dispose(); _linearClamp = null;
        _fullscreenVS?.Dispose(); _fullscreenVS = null;
        _blurPS?.Dispose(); _blurPS = null;
        _liquidGlassPS?.Dispose(); _liquidGlassPS = null;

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

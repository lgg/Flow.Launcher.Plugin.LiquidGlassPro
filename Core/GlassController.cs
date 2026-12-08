using System;
using System.Diagnostics;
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
    private PluginSettings _settings;
    private readonly GpuLiquidGlassRenderer _gpuRenderer;
    private readonly BackdropCapture _fallbackCapture = new();

    private Window? _window;
    private IntPtr _hwnd;
    private Border? _rootBorder;
    private Brush? _originalBorderBackground;
    private Thickness? _originalBorderThickness;
    private CornerRadius? _originalCornerRadius;
    private Grid? _hostGrid;
    private ZeroLayoutBackdropLayer? _backdropLayer;
    private UIElement? _originalChild;
    private Image? _glassImage;

    // Fallback ShaderEffect path if GPU D3D11/D3D9Ex is unavailable
    private LiquidGlassEffect? _fallbackEffect;
    private PixelShader? _fallbackPixelShader;
    private bool _usingGpuPath = true;
    private IntPtr _lastMonitor;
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

    public GlassController(IPublicAPI api, PluginSettings settings)
    {
        _api = api;
        _settings = settings;
        _gpuRenderer = new GpuLiquidGlassRenderer(api);
    }

    public bool IsAttached => _attached;

    public void UpdateSettings(PluginSettings settings)
    {
        _settings = settings;
        _forceNextRender = true;
        RunOnUi(() =>
        {
            if (!_settings.Enabled)
            {
                Detach();
                return;
            }

            if (!_attached)
                Attach();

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
                _api.LogWarn(nameof(GlassController), "MainWindow not found yet; will retry on visibility change.");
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
            _hwnd = new WindowInteropHelper(win).Handle;

            if (win.Content is not Border rootBorder)
            {
                _api.LogWarn(nameof(GlassController), $"Unexpected MainWindow.Content type: {win.Content?.GetType().FullName ?? "null"}");
                return;
            }

            HookDisplayMessages();
            _rootBorder = rootBorder;
            _originalBorderBackground = rootBorder.Background;
            _originalBorderThickness = rootBorder.BorderThickness;
            _originalCornerRadius = rootBorder.CornerRadius;

            if (rootBorder.Child is Grid existingHost && existingHost.Name == RootHostName)
            {
                _hostGrid = existingHost;
                _glassImage = FindChildByName<Image>(existingHost, GlassImageName);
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
                    ClipToBounds = false
                };

                _glassImage = new Image
                {
                    Name = GlassImageName,
                    Stretch = Stretch.Fill,
                    IsHitTestVisible = false,
                    SnapsToDevicePixels = true
                };
                RenderOptions.SetBitmapScalingMode(_glassImage, BitmapScalingMode.HighQuality);

                // ZeroLayoutBackdropLayer ensures the glass image NEVER inflates MainWindow's SizeToContent="Height"!
                _backdropLayer = new ZeroLayoutBackdropLayer
                {
                    Child = _glassImage,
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

            if (_hwnd != IntPtr.Zero)
            {
                _excludeFromCaptureOk = Win32Interop.SetWindowDisplayAffinity(_hwnd, Win32Interop.WDA_EXCLUDEFROMCAPTURE);
                if (!_excludeFromCaptureOk)
                {
                    _api.LogWarn(nameof(GlassController), "WDA_EXCLUDEFROMCAPTURE unavailable; using DWM Acrylic fallback.");
                    EnableDwmFallback(win);
                }
            }

            HookWindowEvents(win);
            _gpuRenderer.ImageSource.IsFrontBufferAvailableChanged += OnFrontBufferChanged;
            _attached = true;
            _usingGpuPath = true;
            _forceNextRender = true;

            ApplyVisualProperties();
            if (win.IsVisible)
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

            if (isVisible)
            {
                if (!_attached)
                    Attach();

                ReassertTransparentSurface();
                if (_hwnd != IntPtr.Zero)
                    _excludeFromCaptureOk = Win32Interop.SetWindowDisplayAffinity(_hwnd, Win32Interop.WDA_EXCLUDEFROMCAPTURE);

                if (!_usingGpuPath || _gpuRenderer.NeedsRecoveryOnOpen) { _gpuRenderer.Reset(); _usingGpuPath = true; }
                _forceNextRender = true;
                _openSweepClock.Restart();
                HookRenderingLoop();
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
                UnhookRenderingLoop();
            }
        });
    }

    public void ReassertAfterThemeChange()
    {
        if (_disposed || !_settings.Enabled) return;
        RunOnUi(() =>
        {
            if (!_attached)
                Attach();
            ReassertTransparentSurface();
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
        UnhookRenderingLoop();
        if (_attached) _gpuRenderer.ImageSource.IsFrontBufferAvailableChanged -= OnFrontBufferChanged;
        _windowSource?.RemoveHook(OnDisplayMessage);
        _windowSource = null;
        _gpuRenderer.Reset();
        _lastMonitor = IntPtr.Zero;

        if (_window != null)
        {
            UnhookWindowEvents(_window);
            if (_hwnd != IntPtr.Zero && _excludeFromCaptureOk)
            {
                Win32Interop.SetWindowDisplayAffinity(_hwnd, Win32Interop.WDA_NONE);
            }
            if (_hwnd != IntPtr.Zero)
            {
                int none = Win32Interop.DWMSBT_NONE;
                Win32Interop.DwmSetWindowAttribute(_hwnd, Win32Interop.DWMWA_SYSTEMBACKDROP_TYPE, ref none, sizeof(int));
            }
        }

        if (_rootBorder != null)
        {
            if (_hostGrid != null && _rootBorder.Child == _hostGrid)
            {
                if (_originalChild != null)
                    _hostGrid.Children.Remove(_originalChild);
                _rootBorder.Child = _originalChild;
            }

            if (_originalBorderBackground != null)
                _rootBorder.Background = _originalBorderBackground;
            if (_originalBorderThickness.HasValue)
                _rootBorder.BorderThickness = _originalBorderThickness.Value;
            if (_originalCornerRadius.HasValue)
                _rootBorder.CornerRadius = _originalCornerRadius.Value;
        }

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
        win.LocationChanged += OnWindowGeometryChanged;
        win.SourceInitialized += OnWindowSourceInitialized;
        if (_rootBorder != null)
            _rootBorder.SizeChanged += OnWindowGeometryChanged;
    }

    private void UnhookWindowEvents(Window win)
    {
        win.SizeChanged -= OnWindowGeometryChanged;
        win.LocationChanged -= OnWindowGeometryChanged;
        win.SourceInitialized -= OnWindowSourceInitialized;
        if (_rootBorder != null)
            _rootBorder.SizeChanged -= OnWindowGeometryChanged;
    }

    private void OnWindowSourceInitialized(object? sender, EventArgs e)
    {
        if (_window is null) return;
        _hwnd = new WindowInteropHelper(_window).Handle;
        HookDisplayMessages();
        if (_hwnd != IntPtr.Zero)
            _excludeFromCaptureOk = Win32Interop.SetWindowDisplayAffinity(_hwnd, Win32Interop.WDA_EXCLUDEFROMCAPTURE);
    }

    private void OnFrontBufferChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        if (_gpuRenderer.ImageSource.IsFrontBufferAvailable) _forceNextRender = true;
    }

    private void HookDisplayMessages()
    {
        if (_hwnd == IntPtr.Zero || _windowSource != null) return;
        _windowSource = HwndSource.FromHwnd(_hwnd);
        _windowSource?.AddHook(OnDisplayMessage);
    }

    private IntPtr OnDisplayMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x007E || (msg == 0x0219 && wParam.ToInt64() == 7)) // display change / device nodes changed
        {
            _gpuRenderer.Reset();
            _usingGpuPath = true;
            _lastMonitor = IntPtr.Zero;
            if (_hwnd != IntPtr.Zero) _excludeFromCaptureOk = Win32Interop.SetWindowDisplayAffinity(_hwnd, Win32Interop.WDA_EXCLUDEFROMCAPTURE);
            _forceNextRender = true;
        }
        else if (msg == 0x02E0) // DPI changed
            _forceNextRender = true;
        return IntPtr.Zero;
    }

    private void OnWindowGeometryChanged(object? sender, EventArgs e)
    {
        ReassertTransparentSurface();
        _geometryDirty = true;
    }

    private void HookRenderingLoop()
    {
        if (_renderingHooked) return;
        CompositionTarget.Rendering += OnCompositionRendering;
        _renderingHooked = true;
    }

    private void UnhookRenderingLoop()
    {
        if (!_renderingHooked) return;
        CompositionTarget.Rendering -= OnCompositionRendering;
        _renderingHooked = false;
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (_disposed || !_attached || _window is null || !_window.IsVisible)
        {
            UnhookRenderingLoop();
            return;
        }

        if (!_excludeFromCaptureOk && !_forceNextRender && !_geometryDirty) return;

        // Apply the same frame limit to every animation. 0 means update on demand.
        int fps = RenderingPolicy.EffectiveFps(_settings.RefreshFps, _usingGpuPath, _gpuRenderer.HasPendingLuminance);
        if (!RenderingPolicy.ShouldRender(fps, _forceNextRender || (fps == 0 && _geometryDirty), _frameClock.Elapsed.TotalMilliseconds - _lastRenderMs)) return;
        RenderFrameNow();
    }

    private void RenderFrameNow()
    {
        if (_disposed || !_attached || _window is null || _rootBorder is null || !_window.IsVisible || _glassImage is null)
            return;

        if (!_excludeFromCaptureOk)
        {
            _forceNextRender = false;
            _geometryDirty = false;
            ApplyVisualProperties();
            ApplySafeBackdrop();
            return;
        }

        ReassertTransparentSurface();
        _lastRenderMs = _frameClock.Elapsed.TotalMilliseconds;
        bool force = _forceNextRender || _geometryDirty;
        _forceNextRender = false;
        _geometryDirty = false;

        if (_rootBorder.ActualWidth < 2 || _rootBorder.ActualHeight < 2)
            return;

        Point tl, br;
        try
        {
            tl = _rootBorder.PointToScreen(new Point(0, 0));
            br = _rootBorder.PointToScreen(new Point(_rootBorder.ActualWidth, _rootBorder.ActualHeight));
        }
        catch
        {
            return;
        }

        int screenX = (int)Math.Round(tl.X);
        int screenY = (int)Math.Round(tl.Y);
        int pxW = Math.Max(2, (int)Math.Round(br.X - tl.X));
        int pxH = Math.Max(2, (int)Math.Round(br.Y - tl.Y));
        double dpiScale = pxW / Math.Max(1.0, _rootBorder.ActualWidth);

        var monitor = Win32Interop.MonitorAt(screenX + pxW / 2, screenY + pxH / 2);
        if (monitor != _lastMonitor)
        {
            _lastMonitor = monitor;
            _usingGpuPath = true;
            force = true;
        }

        if (_usingGpuPath)
        {
            float sweepPos = _settings.RefreshFps == 0 ? -10.0f : ComputeSweepPosition();
            bool gpuOk = false;
            try
            {
                gpuOk = _gpuRenderer.RenderFrame(screenX, screenY, pxW, pxH, dpiScale, sweepPos, _settings, force);
            }
            catch (Exception ex)
            {
                _api.LogError(nameof(GlassController), $"GPU render exception: {ex.Message}");
                _gpuRenderer.Reset();
                _usingGpuPath = false;
            }

            if (gpuOk)
            {
                if (_glassImage.Effect != null)
                    _glassImage.Effect = null;
                if (!ReferenceEquals(_glassImage.Source, _gpuRenderer.ImageSource))
                    _glassImage.Source = _gpuRenderer.ImageSource;
                return;
            }

            if (!_gpuRenderer.IsReady)
            {
                _usingGpuPath = false;
                _api.LogWarn(nameof(GlassController), "Switching to ps_2_0 ShaderEffect fallback.");
            }
            // A missing first frame must not leave the launcher blank.
        }

        // Limit the expensive CPU blur independently of GPU animation settings.
        if (_settings.RefreshFps != 0 && _lastRenderMs - _lastCpuRenderMs < 1000.0 / 15 && _glassImage.Source == _fallbackCapture.Bitmap) return;
        _lastCpuRenderMs = _lastRenderMs;
        if (_fallbackCapture.CaptureBehindWindow(_rootBorder, _settings.BlurRadius) && _fallbackCapture.Bitmap != null)
        {
            EnsureFallbackEffect();
            if (_fallbackEffect != null && !ReferenceEquals(_glassImage.Effect, _fallbackEffect))
                _glassImage.Effect = _fallbackEffect;
            if (!ReferenceEquals(_glassImage.Source, _fallbackCapture.Bitmap))
                _glassImage.Source = _fallbackCapture.Bitmap;
            ApplyFallbackEffectProperties();
        }
        else ApplySafeBackdrop();
    }

    private void ApplySafeBackdrop()
    {
        if (_glassImage != null) { _glassImage.Source = null; _glassImage.Effect = null; }
        if (_rootBorder != null)
        {
            // DWM system backdrop is not available on all Windows 10 builds.
            _rootBorder.Background = new SolidColorBrush(_settings.StyleMode == GlassStyleMode.LightFrost
                ? Color.FromRgb(248, 248, 250) : Color.FromRgb(34, 34, 38));
        }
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
        _fallbackPixelShader ??= ShaderCompiler.CompileEmbeddedPixelShader(out _);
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
            if (Math.Abs(_rootBorder.CornerRadius.TopLeft - r) > 0.1)
                _rootBorder.CornerRadius = new CornerRadius(r);
        }
    }

    private void ApplyVisualProperties()
    {
        ReassertTransparentSurface();
        if (!_usingGpuPath)
            ApplyFallbackEffectProperties();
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

    private void EnableDwmFallback(Window win)
    {
        if (_hwnd == IntPtr.Zero)
            _hwnd = new WindowInteropHelper(win).Handle;
        if (_hwnd != IntPtr.Zero)
        {
            int acrylic = Win32Interop.DWMSBT_TRANSIENTWINDOW;
            Win32Interop.DwmSetWindowAttribute(_hwnd, Win32Interop.DWMWA_SYSTEMBACKDROP_TYPE, ref acrylic, sizeof(int));
        }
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
        RunOnUi(() =>
        {
            DetachInternal();
            _gpuRenderer.Dispose();
            _fallbackCapture.Dispose();
        });
    }
}

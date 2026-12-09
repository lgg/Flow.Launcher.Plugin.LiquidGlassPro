using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        bool modern = args.Contains("--composition", StringComparer.Ordinal);
        var status = new TextBlock { Text = "Starting isolated native child…", Margin = new Thickness(8) };
        var root = new DockPanel();
        var input = new TextBox { Text = "WPF input remains outside native airspace", Margin = new Thickness(8) };
        DockPanel.SetDock(input, Dock.Top); root.Children.Add(input);
        DockPanel.SetDock(status, Dock.Bottom); root.Children.Add(status);
        var host = new ProbeHost(message => status.Text = message, modern);
        root.Children.Add(host);
        var window = new Window { Title = "DirectComposition — isolated WPF host experiment", Width = 780, Height = 560,
            Content = root, AllowsTransparency = false };
        window.Closed += (_, _) => host.Dispose();
        new Application().Run(window);
    }
}
internal sealed class ProbeHost(Action<string> report, bool modern) : HwndHost
{
    private IntPtr _hwnd, _probe;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private DispatcherTimer? _timer;
    private int _width, _height, _presented, _deferred;
    private double _lastReport;
    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        // No HWND is injected into Flow; this child occupies an isolated layout region.
        _hwnd = CreateWindowExW(0x00200000, "static", "", 0x5E000000, 0, 0, 1, 1, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += Tick; _timer.Start();
        return new HandleRef(this, _hwnd);
    }
    private void Tick(object? sender, EventArgs e)
    {
        if (!IsVisible || !IsWindowVisible(_hwnd) || !GetClientRect(_hwnd, out var rect) || rect.Right < 16 || rect.Bottom < 16) return;
        try
        {
            var reason = DirectCompositionHostPolicy.UnsupportedReason(Window.GetWindow(this)?.AllowsTransparency != false,
                isolated: true, overlapping: false, axisAligned: true, width: rect.Right, height: rect.Bottom);
            if (reason != null) { Fail(reason); return; }
            if (_probe == IntPtr.Zero || _width != rect.Right || _height != rect.Bottom)
            {
                ReleaseProbe(); _width = rect.Right; _height = rect.Bottom;
                _probe = LGProbeCreateEx(_hwnd, _width, _height, 0, modern ? 1 : 0);
                if (_probe == IntPtr.Zero) { Fail($"Requested {(modern ? "Windows 11 Composition API" : "DXGI composition")} unavailable; WPF input is unaffected."); return; }
            }
            int result = LGProbeRender(_probe, (float)_clock.Elapsed.TotalSeconds);
            if (result < 0) { Fail("Native present failed; probe stopped."); return; }
            if (result == 0) _presented++; else _deferred++;
            if (_clock.Elapsed.TotalSeconds - _lastReport >= 1)
            {
                double now = _clock.Elapsed.TotalSeconds;
                report($"{(modern ? "Composition API" : "DXGI")} child {_width}×{_height}: {_presented / (now - _lastReport):F1} Present/s; {_deferred} deferred. Not scanout FPS.");
                _lastReport = now; _presented = _deferred = 0;
            }
        }
        catch (Exception ex) { Fail(ex.Message); }
    }
    private void Fail(string message) { _timer?.Stop(); ReleaseProbe(); report(message); }
    private void ReleaseProbe() { if (_probe != IntPtr.Zero) { LGProbeDestroy(_probe); _probe = IntPtr.Zero; } }
    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _timer?.Stop(); if (_timer is not null) _timer.Tick -= Tick; _timer = null;
        ReleaseProbe(); DestroyWindow(hwnd.Handle); _hwnd = IntPtr.Zero;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)] private static extern IntPtr CreateWindowExW(int ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr module, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("DirectCompositionNative.dll", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr LGProbeCreateEx(IntPtr hwnd, int width, int height, int optimized, int compositionApi);
    [DllImport("DirectCompositionNative.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int LGProbeRender(IntPtr probe, float seconds);
    [DllImport("DirectCompositionNative.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void LGProbeDestroy(IntPtr probe);
}

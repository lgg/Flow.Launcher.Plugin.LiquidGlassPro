using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Flow.Launcher.Plugin.LiquidGlassPro.Native;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// Verify the actual WPF HWND, not an unrelated layered test window. No capture
// backend is allowed to read the launcher unless exclusion was demonstrated.
internal sealed class LayeredCaptureProbe : IDisposable
{
    private readonly Grid _host;
    private readonly Grid _marker = new() { Width = 24, Height = 12, Margin = new Thickness(12),
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false, SnapsToDevicePixels = true };
    private readonly Border _a = new() { Background = new SolidColorBrush(Color.FromRgb(241, 53, 177)) };
    private readonly Border _b = new() { Background = new SolidColorBrush(Color.FromRgb(39, 219, 101)) };
    private readonly DispatcherTimer _timer;
    private readonly Action<bool, string> _completed;
    private bool _disposed;

    public LayeredCaptureProbe(Grid host, Action<bool, string> completed)
    {
        _host = host;
        _completed = completed;
        _marker.ColumnDefinitions.Add(new ColumnDefinition());
        _marker.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(_b, 1);
        _marker.Children.Add(_a); _marker.Children.Add(_b);
        Panel.SetZIndex(_marker, int.MaxValue);
        _host.Children.Add(_marker);
        _timer = new DispatcherTimer(DispatcherPriority.Background, host.Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += OnTick;
        _timer.Start();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        bool verified = false;
        string detail = "Probe inconclusive: capture did not prove that SRCCOPY omits this layered window.";
        try
        {
            if (_marker.IsVisible && _a.ActualWidth >= 2 && _b.ActualWidth >= 2)
            {
                verified = CheckMarker(_a, 0xB135F1) && CheckMarker(_b, 0x65DB27);
                if (verified) detail = "Both visible markers appeared in CAPTUREBLT and were absent in SRCCOPY.";
            }
        }
        catch (Exception ex) { detail = $"Probe failed: {ex.Message}"; }
        Dispose();
        _completed(verified, detail);
    }

    private static bool CheckMarker(Border marker, uint expected)
    {
        var p = marker.PointToScreen(new Point(marker.ActualWidth / 2, marker.ActualHeight / 2));
        int x = (int)Math.Round(p.X), y = (int)Math.Round(p.Y);
        return Win32Interop.TryReadDesktopPixel(x, y, true, out uint full) &&
            Win32Interop.TryReadDesktopPixel(x, y, false, out uint plain) &&
            Matches(full, expected) && !Matches(plain, expected);
    }

    private static bool Matches(uint color, uint expected)
    {
        for (int shift = 0; shift < 24; shift += 8)
            if (Math.Abs((int)((color >> shift) & 255) - (int)((expected >> shift) & 255)) > 8) return false;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop(); _timer.Tick -= OnTick;
        _host.Children.Remove(_marker);
    }
}

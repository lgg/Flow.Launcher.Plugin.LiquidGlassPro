using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Vortice.Direct3D11;
using Flow.Launcher.Plugin.LiquidGlassPro.Native;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// Test the actual visible WPF launcher, first with normal DDA capture and
// then with WCA exclusion. Do not trust the setter's return value alone.
internal sealed class DdaExclusionProbe : IDisposable
{
    private const uint ExpectedA = 0xB135F1, ExpectedB = 0x65DB27;
    private readonly Grid _host;
    private readonly IntPtr _hwnd;
    private readonly ID3D11Device _device;
    private readonly Action<bool, string> _completed;
    private readonly DiagnosticJournal _journal;
    private readonly Grid _marker = new() { Width = 24, Height = 12, Margin = new Thickness(12),
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false, SnapsToDevicePixels = true };
    private readonly Border _a = new() { Background = new SolidColorBrush(Color.FromRgb(241, 53, 177)) };
    private readonly Border _b = new() { Background = new SolidColorBrush(Color.FromRgb(39, 219, 101)) };
    private readonly DispatcherTimer _timer;
    private bool _disposed, _ownsAttribute;
    private (int X, int Y, int Bx, int By) _position;
    private (uint A, uint B) _baseline;
    private int _baselineSamples;
    private int _phase;

    internal DdaExclusionProbe(Grid host, IntPtr hwnd, ID3D11Device device, DiagnosticJournal journal, Action<bool, string> completed)
    {
        _host = host; _hwnd = hwnd; _device = device; _completed = completed; _journal = journal;
        _marker.ColumnDefinitions.Add(new ColumnDefinition());
        _marker.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(_b, 1);
        _marker.Children.Add(_a); _marker.Children.Add(_b);
        Panel.SetZIndex(_marker, int.MaxValue);
        _host.Children.Add(_marker);
        _timer = new DispatcherTimer(DispatcherPriority.Background, host.Dispatcher) { Interval = TimeSpan.FromMilliseconds(220) };
        _timer.Tick += Tick;
        _timer.Start();
    }

    private bool TryPosition(out (int X, int Y, int Bx, int By) position)
    {
        position = default;
        if (_disposed || !_marker.IsVisible || Win32Interop.IsWindowCaptureHidden(_hwnd) ||
            _a.ActualWidth < 2 || _b.ActualWidth < 2) return false;
        var a = _a.PointToScreen(new Point(_a.ActualWidth / 2, _a.ActualHeight / 2));
        var b = _b.PointToScreen(new Point(_b.ActualWidth / 2, _b.ActualHeight / 2));
        position = ((int)Math.Round(a.X), (int)Math.Round(a.Y), (int)Math.Round(b.X), (int)Math.Round(b.Y));
        return true;
    }

    private async void Tick(object? sender, EventArgs e)
    {
        _timer.Stop();
        try
        {
            if (!TryPosition(out var position) || (_phase == 1 && position != _position))
            { Finish(false, "DXGI probe canceled: launcher moved or became hidden."); return; }
            if (_phase == 0) _position = position;
            // Each worker owns a separate COM reference. Closing the launcher
            // can cancel the UI probe without invalidating an in-flight read.
            using var device = _device.QueryInterface<ID3D11Device>();
            bool exclusionPhase = _phase == 1;
            _journal.Write("DDA-PROBE", $"Sampling phase={_phase}; hwnd=0x{_hwnd.ToInt64():X}; points={position}");
            var sample = await Task.Run(() => DdaDesktopCapture.ReadMarkerPair(device, position.X, position.Y,
                position.Bx, position.By, ExpectedA, ExpectedB, exclusionPhase));
            if (_disposed) { _journal.Write("DDA-PROBE", $"Discarded completed phase={_phase} after cancellation"); return; }
            _journal.Write("DDA-PROBE", $"Phase={_phase}; samples={sample.Samples}; colors={sample.A:X6}/{sample.B:X6}; matched={sample.Matched}");
            if (!TryPosition(out var current) || current != position)
            { Finish(false, "DXGI probe canceled: launcher moved during sampling."); return; }
            if (_phase == 0)
            {
                _baseline = (sample.A, sample.B);
                _baselineSamples = sample.Samples;
                if (!sample.Matched)
                { Finish(false, $"DXGI baseline inconclusive after {sample.Samples} desktop frames: {sample.A:X6}/{sample.B:X6}; expected both visible markers."); return; }
                bool accepted = Win32Interop.TrySetDdaExclusion(_hwnd, true);
                _journal.Write("DDA-PROBE", $"Set WCA_EXCLUDED_FROM_DDA accepted={accepted}");
                if (!accepted)
                { Finish(false, "WCA_EXCLUDED_FROM_DDA setter rejected this HWND."); return; }
                _ownsAttribute = true; _phase = 1;
                _timer.Start();
                return;
            }
            bool verified = sample.Matched && RenderingPolicy.DdaMarkerExcluded(_baseline.A, sample.A, ExpectedA) &&
                RenderingPolicy.DdaMarkerExcluded(_baseline.B, sample.B, ExpectedB);
            bool darkSample = RenderingPolicy.MatchesColor(sample.A, 0, 3) || RenderingPolicy.MatchesColor(sample.B, 0, 3);
            string outcome = !verified ? "exclusion not proven (marker retained or no fresh desktop frame)." :
                darkSample ? "both markers absent; black/near-black sample accepted for visual trial; clean background unverified." :
                "both markers absent; experimental capture enabled; clean background requires visual validation.";
            Finish(verified, $"DXGI baseline {_baseline.A:X6}/{_baseline.B:X6} ({_baselineSamples} frames); excluded {sample.A:X6}/{sample.B:X6} ({sample.Samples} frames); " + outcome);
        }
        catch (Exception ex) { if (!_disposed) Finish(false, $"DXGI probe failed: {ex.Message} (0x{ex.HResult:X8})."); }
    }

    private void Finish(bool verified, string detail)
    {
        if (_disposed) return;
        _journal.Write("DDA-PROBE", $"Finished passed={verified}; {detail}");
        if (verified) _ownsAttribute = false; // controller now owns the attribute
        Dispose();
        _completed(verified, detail);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop(); _timer.Tick -= Tick;
        _host.Children.Remove(_marker);
        if (_ownsAttribute) { bool cleared = Win32Interop.TrySetDdaExclusion(_hwnd, false); _journal.Write("DDA-PROBE", $"Restore WCA accepted={cleared}; phase={_phase}"); _ownsAttribute = false; }
        _device.Dispose();
    }
}

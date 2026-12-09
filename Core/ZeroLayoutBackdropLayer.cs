using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

/// <summary>
/// Wraps the backdrop Image so it never influences FlowMainWindow's SizeToContent="Height" measurement.
/// Always arranges the backdrop to match the host Grid's exact rendered bounds.
/// </summary>
internal sealed class ZeroLayoutBackdropLayer : Decorator
{
    internal static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(ZeroLayoutBackdropLayer),
        new FrameworkPropertyMetadata(20.0, FrameworkPropertyMetadataOptions.AffectsArrange));

    internal double Radius { get => (double)GetValue(RadiusProperty); set { if (Radius != value) SetValue(RadiusProperty, value); } }

    protected override Size MeasureOverride(Size constraint)
    {
        // BackdropImage has no intrinsic desired size and cannot grow the host.
        Child?.Measure(constraint);
        return new Size(0, 0);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var rect = new Rect(0, 0, arrangeSize.Width, arrangeSize.Height);
        double radius = Math.Clamp(Radius, 0, Math.Min(arrangeSize.Width, arrangeSize.Height) / 2);
        if (Clip is not RectangleGeometry geometry || geometry.Rect != rect || geometry.RadiusX != radius)
        {
            var clip = new RectangleGeometry(rect, radius, radius);
            clip.Freeze();
            Clip = clip;
        }
        Child?.Arrange(rect);
        return arrangeSize;
    }
}

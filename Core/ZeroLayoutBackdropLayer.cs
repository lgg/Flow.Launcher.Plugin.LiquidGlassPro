using System.Windows;
using System.Windows.Controls;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

/// <summary>
/// Wraps the backdrop Image so it never influences FlowMainWindow's SizeToContent="Height" measurement.
/// Always arranges the backdrop to match the host Grid's exact rendered bounds.
/// </summary>
internal sealed class ZeroLayoutBackdropLayer : Decorator
{
    protected override Size MeasureOverride(Size constraint)
    {
        // BackdropImage has no intrinsic desired size and cannot grow the host.
        Child?.Measure(constraint);
        return new Size(0, 0);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        Child?.Arrange(new Rect(0, 0, arrangeSize.Width, arrangeSize.Height));
        return arrangeSize;
    }
}

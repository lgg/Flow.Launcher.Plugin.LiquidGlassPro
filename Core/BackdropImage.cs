using System.Windows;
using System.Windows.Media;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

/// <summary>
/// A stretch-to-fill drawing surface whose source dimensions never participate
/// in WPF layout. D3DImage/BitmapSource content is drawn into the arranged rect.
/// </summary>
internal sealed class BackdropImage : FrameworkElement
{
    internal static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(BackdropImage),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    internal ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, 0);

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (Source != null && RenderSize.Width > 0 && RenderSize.Height > 0)
            drawingContext.DrawImage(Source, new Rect(RenderSize));
    }
}

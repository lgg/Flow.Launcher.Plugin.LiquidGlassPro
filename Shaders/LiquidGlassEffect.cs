using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Shaders;

public sealed class LiquidGlassEffect : ShaderEffect
{
    public static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty(nameof(Input), typeof(LiquidGlassEffect), 0);

    public static readonly DependencyProperty SizeRadiusConstProperty =
        DependencyProperty.Register(nameof(SizeRadiusConst), typeof(Point4D), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(new Point4D(600, 64, 24, 0), PixelShaderConstantCallback(0)));

    public static readonly DependencyProperty OpticalConstProperty =
        DependencyProperty.Register(nameof(OpticalConst), typeof(Point4D), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(new Point4D(10, 14, 0.28, 28), PixelShaderConstantCallback(1)));

    public static readonly DependencyProperty LightConstProperty =
        DependencyProperty.Register(nameof(LightConst), typeof(Point4D), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(new Point4D(0.28, 0.52, 1.25, 0.35), PixelShaderConstantCallback(2)));

    public static readonly DependencyProperty TintColorProperty =
        DependencyProperty.Register(nameof(TintColor), typeof(Color), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(Color.FromArgb(255, 22, 26, 36), PixelShaderConstantCallback(3)));

    public static readonly DependencyProperty MouseConstProperty =
        DependencyProperty.Register(nameof(MouseConst), typeof(Point4D), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(new Point4D(0.5, 0.5, 0, 0.45), PixelShaderConstantCallback(4)));

    public LiquidGlassEffect(PixelShader shader)
    {
        PixelShader = shader;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(SizeRadiusConstProperty);
        UpdateShaderValue(OpticalConstProperty);
        UpdateShaderValue(LightConstProperty);
        UpdateShaderValue(TintColorProperty);
        UpdateShaderValue(MouseConstProperty);
    }

    public Brush Input
    {
        get => (Brush)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    public Point4D SizeRadiusConst
    {
        get => (Point4D)GetValue(SizeRadiusConstProperty);
        set => SetValue(SizeRadiusConstProperty, value);
    }

    public Point4D OpticalConst
    {
        get => (Point4D)GetValue(OpticalConstProperty);
        set => SetValue(OpticalConstProperty, value);
    }

    public Point4D LightConst
    {
        get => (Point4D)GetValue(LightConstProperty);
        set => SetValue(LightConstProperty, value);
    }

    public Color TintColor
    {
        get => (Color)GetValue(TintColorProperty);
        set => SetValue(TintColorProperty, value);
    }

    public Point4D MouseConst
    {
        get => (Point4D)GetValue(MouseConstProperty);
        set => SetValue(MouseConstProperty, value);
    }
}

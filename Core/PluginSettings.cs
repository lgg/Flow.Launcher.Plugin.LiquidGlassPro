using System.Text.Json.Serialization;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

public enum GlassStyleMode
{
    DarkGlass = 0,
    LightFrost = 1
}

public enum GlassPreset
{
    Custom = 0,
    CrystalDark = 1,
    FrostedObsidian = 2,
    ArcticFrost = 3,
    PrismEdge = 4
}

public sealed class PluginSettings
{
    public bool Enabled { get; set; } = true;
    public GlassPreset Preset { get; set; } = GlassPreset.CrystalDark;
    public GlassStyleMode StyleMode { get; set; } = GlassStyleMode.DarkGlass;

    public double CornerRadius { get; set; } = 20.0;
    public double BlurRadius { get; set; } = 12.0;
    public double RefractionStrength { get; set; } = 16.0;
    public double EdgeDispersion { get; set; } = 0.28;
    public double BezelWidth { get; set; } = 24.0;
    public double TintOpacity { get; set; } = 0.44;
    public double RimHighlight { get; set; } = 0.72;
    public double InnerGlow { get; set; } = 0.40;
    public double Vibrancy { get; set; } = 1.28;
    public double CursorSheen { get; set; } = 0.0;
    public bool AdaptiveContrast { get; set; } = true;
    public bool SmoothOpenAnimation { get; set; } = true;
    public int RefreshFps { get; set; } = 60;
    public bool AutoSyncTheme { get; set; } = true;

    public string DarkTintHex { get; set; } = "#222226";
    public string LightTintHex { get; set; } = "#F8F8FA";

    [JsonIgnore]
    public string ActiveThemeFileName =>
        StyleMode == GlassStyleMode.LightFrost ? "Liquid Glass Pro Light" : "Liquid Glass Pro";

    public void ApplyPreset(GlassPreset preset)
    {
        Preset = preset;
        switch (preset)
        {
            // Apple Regular Dark (calibrated from Control Center optical spec)
            case GlassPreset.CrystalDark:
                StyleMode = GlassStyleMode.DarkGlass;
                CornerRadius = 20;
                BlurRadius = 12.0;
                RefractionStrength = 16.0;
                EdgeDispersion = 0.28;
                BezelWidth = 24.0;
                TintOpacity = 0.44;
                RimHighlight = 0.72;
                Vibrancy = 1.28;
                AdaptiveContrast = true;
                DarkTintHex = "#222226";
                break;

            // Apple Clear Dark (crisp low-blur refractive crystal)
            case GlassPreset.FrostedObsidian:
                StyleMode = GlassStyleMode.DarkGlass;
                CornerRadius = 22;
                BlurRadius = 3.5;
                RefractionStrength = 20.0;
                EdgeDispersion = 0.36;
                BezelWidth = 28.0;
                TintOpacity = 0.28;
                RimHighlight = 0.85;
                Vibrancy = 1.35;
                AdaptiveContrast = true;
                DarkTintHex = "#1C1C20";
                break;

            // Apple Regular Light (Arctic Frost)
            case GlassPreset.ArcticFrost:
                StyleMode = GlassStyleMode.LightFrost;
                CornerRadius = 20;
                BlurRadius = 12.0;
                RefractionStrength = 16.0;
                EdgeDispersion = 0.24;
                BezelWidth = 24.0;
                TintOpacity = 0.56;
                RimHighlight = 0.78;
                Vibrancy = 1.22;
                AdaptiveContrast = true;
                LightTintHex = "#F8F8FA";
                break;

            // Hero Prism Edge (exaggerated Cauchy dispersion & deep bezel lens)
            case GlassPreset.PrismEdge:
                StyleMode = GlassStyleMode.DarkGlass;
                CornerRadius = 22;
                BlurRadius = 8.0;
                RefractionStrength = 24.0;
                EdgeDispersion = 0.54;
                BezelWidth = 30.0;
                TintOpacity = 0.34;
                RimHighlight = 0.90;
                Vibrancy = 1.40;
                AdaptiveContrast = true;
                DarkTintHex = "#222226";
                break;
        }
    }
}

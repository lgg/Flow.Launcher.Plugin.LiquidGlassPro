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
    PrismEdge = 4,
    Eco = 5
}

public enum MirrorSweepMode
{
    Off = 0,
    OnOpen = 1,
    Continuous = 2
}

public enum BackgroundSourceMode
{
    Auto = 0,
    WindowGraphicsCapture = 1,
    MonitorGraphicsCapture = 2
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
    public double TintOpacity { get; set; } = 0.40;
    public double RimHighlight { get; set; } = 0.85;
    public double InnerGlow { get; set; } = 0.40;
    public double Vibrancy { get; set; } = 1.30;
    public double CursorSheen { get; set; } = 0.0;

    // Studio diagonal glass sheen + sweeping mirror light beam
    public MirrorSweepMode MirrorSweep { get; set; } = MirrorSweepMode.Continuous;
    public double SweepSpeed { get; set; } = 1.0;
    public double SweepIntensity { get; set; } = 0.24;
    public double SurfaceGloss { get; set; } = 0.16;

    public bool AdaptiveContrast { get; set; } = true;
    public bool SmoothOpenAnimation { get; set; } = true;
    public int RefreshFps { get; set; } = 60;
    public bool LiveWindowBackgroundRefresh { get; set; } = true;
    public BackgroundSourceMode BackgroundSource { get; set; } = BackgroundSourceMode.Auto;
    public bool ExperimentalDdaExclusion { get; set; } = true;
    public bool DdaAdapterWideTrial { get; set; } = true;
    public bool DdaLowLatency { get; set; } = true;
    public bool? DdaWaitOverride { get; set; }
    public bool? DdaCompactOverride { get; set; }
    public bool DdaAutoCrop { get; set; }
    public bool DdaSinglePoll { get; set; }
    public bool ExperimentalWgcEvents { get; set; }
    public bool ExperimentalWgcModern { get; set; }
    public bool ExperimentalDuplicateOutput1 { get; set; }
    public bool ExperimentalDirectRoi { get; set; }
    public bool? DdaDirectOverride { get; set; }
    [JsonIgnore] public bool DdaWait { get => DdaWaitOverride ?? false; set => DdaWaitOverride = value; }
    [JsonIgnore] public bool DdaCompact { get => DdaCompactOverride ?? DdaLowLatency; set => DdaCompactOverride = value; }
    [JsonIgnore] public bool DdaDirect { get => DdaDirectOverride ?? DdaLowLatency; set => DdaDirectOverride = value; }
    [JsonIgnore] public bool AllDdaOptimizations => DdaWait && DdaCompact && DdaDirect;
    public void SetDdaOptimizations(bool enabled)
    {
        DdaLowLatency = enabled;
        DdaWait = DdaCompact = DdaDirect = enabled;
    }
    internal void ApplyBalancedDxgi()
    {
        BackgroundSource = BackgroundSourceMode.Auto;
        ExperimentalDdaExclusion = true;
        DdaWait = false; DdaCompact = true; DdaDirect = true; DdaAutoCrop = false; DdaSinglePoll = true;
        ExperimentalCompositionPacing = false; ExperimentalAsyncOptical = false; ExperimentalDirectRoi = false;
        ExperimentalDuplicateOutput1 = false; ExperimentalOptimizedOptics = true; ExperimentalWgcEvents = true;
        ExperimentalWgcModern = false;
    }
    internal PluginSettings Copy() => (PluginSettings)MemberwiseClone();
    internal void CopyBenchmarkOptionsFrom(PluginSettings other)
    {
        BackgroundSource = other.BackgroundSource;
        ExperimentalDdaExclusion = other.ExperimentalDdaExclusion;
        DdaWaitOverride = other.DdaWaitOverride; DdaCompactOverride = other.DdaCompactOverride; DdaDirectOverride = other.DdaDirectOverride;
        DdaAutoCrop = other.DdaAutoCrop; DdaSinglePoll = other.DdaSinglePoll;
        ExperimentalDirectRoi = other.ExperimentalDirectRoi; ExperimentalCompositionPacing = other.ExperimentalCompositionPacing;
        ExperimentalAsyncOptical = other.ExperimentalAsyncOptical; ExperimentalOptimizedOptics = other.ExperimentalOptimizedOptics;
        ExperimentalWgcEvents = other.ExperimentalWgcEvents; ExperimentalWgcModern = other.ExperimentalWgcModern;
        ExperimentalDuplicateOutput1 = other.ExperimentalDuplicateOutput1;
    }
    public bool ExperimentalAsyncOptical { get; set; } = false;
    public bool ExperimentalOptimizedOptics { get; set; } = false;
    public bool ExperimentalCompositionPacing { get; set; } = false;
    public bool TraceDispatcherOperations { get; set; } = false;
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
            case GlassPreset.CrystalDark:
                StyleMode = GlassStyleMode.DarkGlass;
                CornerRadius = 20;
                BlurRadius = 12.0;
                RefractionStrength = 16.0;
                EdgeDispersion = 0.28;
                BezelWidth = 24.0;
                TintOpacity = 0.40;
                RimHighlight = 0.85;
                Vibrancy = 1.30;
                SurfaceGloss = 0.16;
                SweepIntensity = 0.24;
                AdaptiveContrast = true;
                DarkTintHex = "#222226";
                break;

            case GlassPreset.FrostedObsidian:
                StyleMode = GlassStyleMode.DarkGlass;
                CornerRadius = 22;
                BlurRadius = 3.5;
                RefractionStrength = 20.0;
                EdgeDispersion = 0.36;
                BezelWidth = 28.0;
                TintOpacity = 0.26;
                RimHighlight = 0.95;
                Vibrancy = 1.36;
                SurfaceGloss = 0.18;
                SweepIntensity = 0.28;
                AdaptiveContrast = true;
                DarkTintHex = "#1C1C20";
                break;

            case GlassPreset.ArcticFrost:
                StyleMode = GlassStyleMode.LightFrost;
                CornerRadius = 20;
                BlurRadius = 12.0;
                RefractionStrength = 16.0;
                EdgeDispersion = 0.24;
                BezelWidth = 24.0;
                TintOpacity = 0.54;
                RimHighlight = 0.88;
                Vibrancy = 1.24;
                SurfaceGloss = 0.16;
                SweepIntensity = 0.18;
                AdaptiveContrast = true;
                LightTintHex = "#F8F8FA";
                break;

            case GlassPreset.Eco:
                ApplyPreset(GlassPreset.CrystalDark);
                Preset = GlassPreset.Eco;
                RefreshFps = 15;
                LiveWindowBackgroundRefresh = false;
                MirrorSweep = MirrorSweepMode.Off;
                SmoothOpenAnimation = false;
                BlurRadius = 8.0;
                break;

            case GlassPreset.PrismEdge:
                StyleMode = GlassStyleMode.DarkGlass;
                CornerRadius = 22;
                BlurRadius = 8.0;
                RefractionStrength = 24.0;
                EdgeDispersion = 0.54;
                BezelWidth = 30.0;
                TintOpacity = 0.32;
                RimHighlight = 1.05;
                Vibrancy = 1.42;
                SurfaceGloss = 0.20;
                SweepIntensity = 0.32;
                AdaptiveContrast = true;
                DarkTintHex = "#222226";
                break;
        }
    }
}

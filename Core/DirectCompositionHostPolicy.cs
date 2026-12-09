namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal static class DirectCompositionHostPolicy
{
    // Native child HWNDs cannot interleave with WPF visuals in the same airspace.
    // The test host is deliberately opaque and reserves a separate layout region.
    internal static string? UnsupportedReason(bool layered, bool isolated, bool overlapping, bool axisAligned, int width, int height)
    {
        if (layered) return "Layered/per-pixel-transparent WPF window";
        if (!isolated || overlapping) return "Native child airspace conflicts with WPF content or hit testing";
        if (!axisAligned) return "Native child cannot follow transformed WPF clipping";
        if (width < 16 || height < 16 || width > 4096 || height > 4096) return "Physical child dimensions outside probe budget";
        return null;
    }
}

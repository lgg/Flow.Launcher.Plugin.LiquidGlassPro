namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal readonly record struct PixelRegion(int Left, int Top, int Right, int Bottom)
{
    public bool IsEmpty => Right <= Left || Bottom <= Top;
    public bool Contains(PixelRegion other) => !other.IsEmpty && !IsEmpty &&
        other.Left >= Left && other.Top >= Top && other.Right <= Right && other.Bottom <= Bottom;
    public bool Intersects(PixelRegion other) => !IsEmpty && !other.IsEmpty &&
        Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom;
}

internal static class RenderingPolicy
{
    internal static PixelRegion ClipCapture(int x, int y, int width, int height, int padding, PixelRegion desktop) =>
        new(Math.Max(desktop.Left, x - padding), Math.Max(desktop.Top, y - padding),
            Math.Min(desktop.Right, x + width + padding), Math.Min(desktop.Bottom, y + height + padding));

    internal static int EffectiveFps(int requested, bool gpu, bool pendingReadback)
    {
        int fps = Math.Clamp(requested, 0, 120);
        if (fps == 0) return gpu && pendingReadback ? 15 : 0;
        return gpu ? fps : Math.Min(fps, 15);
    }

    internal static bool ShouldRender(int fps, bool force, double elapsedMs) =>
        force || (fps > 0 && elapsedMs >= 1000.0 / fps - 0.5);
}

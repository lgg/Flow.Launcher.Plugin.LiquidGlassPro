namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// Callbacks only signal; all frame acquisition and disposal stays on the owner worker.
internal sealed class WgcArrivalLatch
{
    private long _signaled, _consumed;
    internal long Signals => Interlocked.Read(ref _signaled);
    internal bool Pending => Signals != Interlocked.Read(ref _consumed);
    internal void Signal() => Interlocked.Increment(ref _signaled);
    internal bool Consume()
    {
        long current = Signals;
        return Interlocked.Exchange(ref _consumed, current) != current;
    }
    internal const long MaxSourceBytes = 256L * 1024 * 1024;
    internal static long SourceBudgetBytes(int width, int height, bool gpuDirect)
        => RenderingPolicy.IsFrameSizeValid(width, height) ? (long)width * height * (gpuDirect ? 12 : 20) : -1;
    internal static bool ValidDirtyRect(int x, int y, int width, int height, int frameWidth, int frameHeight)
        => x >= 0 && y >= 0 && width > 0 && height > 0 && (long)x + width <= frameWidth && (long)y + height <= frameHeight;
    internal static bool ShouldRequest(bool enabled, bool pending, bool forced, double ageMs, bool hasFrame)
        => !enabled || pending || forced || !hasFrame || ageMs >= 125;
}

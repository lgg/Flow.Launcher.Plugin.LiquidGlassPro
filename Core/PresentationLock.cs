using System;
using System.Windows;
using System.Windows.Interop;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// WPF's D3DImage.LockImpl increments its nesting count even when TryLock
// times out. Each completed TryLock call therefore requires one Unlock.
internal sealed class PresentationLock : IDisposable
{
    private Action? _unlock;
    internal bool Acquired { get; }

    private PresentationLock(bool acquired, Action unlock)
    {
        Acquired = acquired;
        _unlock = unlock;
    }

    internal static PresentationLock TryAcquire(D3DImage image, int timeoutMs, Action<double>? unlocked = null) =>
        TryAcquire(() => image.TryLock(new Duration(TimeSpan.FromMilliseconds(timeoutMs))), () =>
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            try { image.Unlock(); }
            finally { unlocked?.Invoke(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds); }
        });

    internal static PresentationLock TryAcquire(Func<bool> tryLock, Action unlock) =>
        new(tryLock(), unlock);

    public void Dispose()
    {
        var unlock = _unlock;
        _unlock = null;
        unlock?.Invoke();
    }
}

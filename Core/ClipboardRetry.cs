using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal static class ClipboardRetry
{
    private const int CannotOpenClipboard = unchecked((int)0x800401D0);
    private const int MaxAttempts = 8;

    // Keep retries on the caller's STA dispatcher and yield between attempts.
    // Other errors are surfaced immediately, not hidden by repeated retries.
    internal static async Task CopyAsync(Action copy, CancellationToken cancellationToken,
        Func<int, CancellationToken, Task>? wait = null)
    {
        wait ??= (milliseconds, token) => Task.Delay(milliseconds, token);
        for (int attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { copy(); return; }
            catch (ExternalException ex) when (ex.HResult == CannotOpenClipboard && attempt + 1 < MaxAttempts)
            {
                await wait(Math.Min(200, 30 * (attempt + 1)), cancellationToken);
            }
        }
    }
}

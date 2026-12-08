using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal sealed class CaptureDeadlineWaiter : IDisposable
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long dueTime, int period, IntPtr callback,
        IntPtr argument, [MarshalAs(UnmanagedType.Bool)] bool resume);
    private readonly SafeWaitHandle? _timer;
    private sealed class TimerHandle : WaitHandle
    {
        internal TimerHandle(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }
    private readonly TimerHandle? _wait;
    internal bool HighResolution => _wait != null;
    internal CaptureDeadlineWaiter()
    {
        if (!OperatingSystem.IsWindows()) return;
        var timer = CreateWaitableTimerExW(IntPtr.Zero, null, 2, 0x00100002);
        if (timer.IsInvalid) { timer.Dispose(); return; }
        _timer = timer;
        _wait = new TimerHandle(timer);
    }
    internal void Wait(double milliseconds)
    {
        milliseconds = Math.Clamp(milliseconds, 0.1, 16);
        long due = -(long)Math.Ceiling(milliseconds * 10000);
        if (_wait != null && _timer != null && SetWaitableTimer(_timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            _wait.WaitOne(32);
        else Thread.Sleep(Math.Max(1, (int)Math.Ceiling(milliseconds)));
    }
    public void Dispose()
    {
        _wait?.Dispose();
    }
}

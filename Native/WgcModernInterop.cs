using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using WinRT;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Native;

// ABI from Windows.Graphics.Capture metadata (26100): IInspectable slots 0–5.
// QueryInterface avoids a dependency on the newer host WinRT projection.
internal static unsafe class WgcModernInterop
{
    private static readonly Guid Session4 = new("ae99813c-c257-5759-8ed0-668c9b557ed4");
    private static readonly Guid Session5 = new("67c0ea62-1f85-5061-925a-239be0ac09cb");
    private static readonly Guid Frame2 = new("37869cfa-2b48-5ebf-9afb-dffd805defdb");
    internal readonly record struct Options(bool DirtyReportOnly, bool MinimumInterval)
    {
        public override string ToString() => $"dirty report-only={DirtyReportOnly}; min interval={MinimumInterval}";
    }
    internal static Options Configure(GraphicsCaptureSession session, int fps)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)) return default;
        IntPtr abi = MarshalInspectable<GraphicsCaptureSession>.FromManaged(session);
        try
        {
            bool dirty = false, interval = false;
            Guid iid = Session4;
            if (Marshal.QueryInterface(abi, ref iid, out var p) >= 0)
            {
                try
                {
                    var set = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)(*(IntPtr**)p)[7];
                    var get = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)p)[6];
                    int mode = -1;
                    dirty = set(p, 0) >= 0 && get(p, &mode) >= 0 && mode == 0; // ReportOnly: full surface valid
                }
                finally { Marshal.Release(p); }
            }
            iid = Session5;
            if (Marshal.QueryInterface(abi, ref iid, out p) >= 0)
            {
                try
                {
                    var set = (delegate* unmanaged[Stdcall]<IntPtr, long, int>)(*(IntPtr**)p)[7];
                    var get = (delegate* unmanaged[Stdcall]<IntPtr, long*, int>)(*(IntPtr**)p)[6];
                    long ticks = (TimeSpan.TicksPerSecond + Math.Clamp(fps, 1, 120) - 1) / Math.Clamp(fps, 1, 120);
                    long actual = 0;
                    interval = set(p, ticks) >= 0 && get(p, &actual) >= 0 && actual >= ticks;
                }
                finally { Marshal.Release(p); }
            }
            return new(dirty, interval);
        }
        finally { if (abi != IntPtr.Zero) Marshal.Release(abi); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int X, Y, Width, Height; }

    // ReportOnly keeps the entire surface valid. Metadata is observational:
    // skipped pool frames make cross-frame dirty coverage unprovable.
    internal static int? DirtyRectCount(Direct3D11CaptureFrame frame, int width, int height)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)) return null;
        IntPtr abi = MarshalInspectable<Direct3D11CaptureFrame>.FromManaged(frame);
        IntPtr p = IntPtr.Zero, vector = IntPtr.Zero;
        try
        {
            Guid iid = Frame2;
            if (Marshal.QueryInterface(abi, ref iid, out p) < 0) return null;
            var v = *(IntPtr**)p;
            int mode = -1;
            var getMode = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)v[7];
            var getRects = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)v[6];
            if (getMode(p, &mode) < 0 || mode != 0 || getRects(p, &vector) < 0 || vector == IntPtr.Zero) return null;
            var vv = *(IntPtr**)vector;
            var getSize = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)vv[7];
            var getMany = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, Rect*, uint*, int>)vv[9];
            uint size = 0;
            if (getSize(vector, &size) < 0 || size > 4096) return null;
            Rect* batch = stackalloc Rect[64];
            for (uint start = 0; start < size;)
            {
                uint requested = Math.Min(64u, size - start), actual = 0;
                if (getMany(vector, start, requested, batch, &actual) < 0 || actual != requested) return null;
                for (uint i = 0; i < actual; i++)
                {
                    Rect rect = batch[i];
                    if (rect.X < 0 || rect.Y < 0 || rect.Width <= 0 || rect.Height <= 0 ||
                        (long)rect.X + rect.Width > width || (long)rect.Y + rect.Height > height) return null;
                }
                start += actual;
            }
            return (int)size;
        }
        finally
        {
            if (vector != IntPtr.Zero) Marshal.Release(vector);
            if (p != IntPtr.Zero) Marshal.Release(p);
            if (abi != IntPtr.Zero) Marshal.Release(abi);
        }
    }
}

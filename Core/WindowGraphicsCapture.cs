using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinRT;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Flow.Launcher.Plugin.LiquidGlassPro.Native;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// Captures the first opaque top-level window covering the launcher, not the
// desktop output. A partial overlap is deliberately not treated as a full
// backdrop. All session operations are serialized by BackgroundCaptureService.
internal sealed class WindowGraphicsCapture
{
    private IntPtr _target;
    private IDirect3DDevice? _device;
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private SizeInt32 _size;
    private byte[]? _pixels;

    private readonly record struct Target(IntPtr Hwnd, PixelRegion Visible, PixelRegion Window);

    private static PixelRegion Region(Win32Interop.RECT r) => new(r.Left, r.Top, r.Right, r.Bottom);

    private static Target? FindTarget(IntPtr launcher, PixelRegion required)
    {
        if (!Win32Interop.IsWindow(launcher)) return null;
        Win32Interop.GetWindowThreadProcessId(launcher, out uint ownProcess);
        IntPtr hwnd = launcher;
        for (int i = 0; i < 512; i++)
        {
            hwnd = Win32Interop.GetWindow(hwnd, 2); // GW_HWNDNEXT: lower in Z order
            if (hwnd == IntPtr.Zero) break;
            if (hwnd == launcher || Win32Interop.IsWindowCaptureHidden(hwnd) || Win32Interop.IsIconic(hwnd) ||
                !Win32Interop.GetWindowRect(hwnd, out var outer)) continue;
            var window = Region(outer);
            var visible = Win32Interop.DwmGetWindowBounds(hwnd, 9, out var frame, Marshal.SizeOf<Win32Interop.RECT>()) == 0
                ? Region(frame) : window;
            if (!visible.Intersects(required)) continue;
            Win32Interop.GetWindowThreadProcessId(hwnd, out uint process);
            if (process == ownProcess || Win32Interop.IsLayered(hwnd) || !RenderingPolicy.IsCaptureRegionCovered(visible, required))
                return null;
            return new Target(hwnd, visible, window);
        }
        return null;
    }

    internal DesktopSnapshot? TryCapture(IntPtr launcher, PixelRegion required, PixelRegion wanted,
        string reason, out string detail)
    {
        detail = "No single opaque background window covers the launcher.";
        var selected = FindTarget(launcher, required);
        if (selected is not { } target) { Close(); return null; }
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) || !GraphicsCaptureSession.IsSupported())
        {
            Close(); detail = "Windows Graphics Capture is unavailable."; return null;
        }

        if (_target != target.Hwnd || _pool == null ||
            !MatchesSize(target, _size.Width, _size.Height))
        {
            Close();
            Open(target.Hwnd);
        }

        Direct3D11CaptureFrame? latest = null;
        try
        {
            var clock = Stopwatch.StartNew();
            do
            {
                var next = _pool!.TryGetNextFrame();
                if (next != null) { latest?.Dispose(); latest = next; }
                else if (latest != null || _pixels != null) break;
                else Thread.Sleep(15);
            } while (clock.ElapsedMilliseconds < RenderingPolicy.WindowCaptureFirstFrameTimeoutMs && latest == null);
            // Release old queued frames first; give a full pool one compositor
            // tick to deliver its latest image after we free a slot.
            if (latest != null && _pixels != null) Thread.Sleep(20);
            for (int i = 0; i < 3; i++)
            {
                var next = _pool!.TryGetNextFrame();
                if (next == null) break;
                latest?.Dispose(); latest = next;
            }
            if (latest != null)
            {
                if (latest.ContentSize.Width != _size.Width || latest.ContentSize.Height != _size.Height)
                { detail = "Background window resized; capture will restart."; latest.Dispose(); latest = null; Close(); return null; }
                using var bitmap = SoftwareBitmap.CreateCopyFromSurfaceAsync(latest.Surface, BitmapAlphaMode.Ignore).AsTask().GetAwaiter().GetResult();
                if (bitmap.PixelWidth != _size.Width || bitmap.PixelHeight != _size.Height || bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
                { detail = "Unexpected capture surface format."; latest.Dispose(); latest = null; Close(); return null; }
                var buffer = new Windows.Storage.Streams.Buffer(checked((uint)(_size.Width * _size.Height * 4)));
                buffer.Length = buffer.Capacity;
                bitmap.CopyToBuffer(buffer);
                using var reader = DataReader.FromBuffer(buffer);
                _pixels = new byte[checked(_size.Width * _size.Height * 4)];
                reader.ReadBytes(_pixels);
            }
            if (_pixels == null) { detail = "No window capture frame received."; Close(); return null; }
            var current = FindTarget(launcher, required);
            if (current != selected)
            { detail = "Background window changed during capture."; Close(); return null; }
            PixelRegion frameBounds = target.Visible.Right - target.Visible.Left == _size.Width &&
                target.Visible.Bottom - target.Visible.Top == _size.Height ? target.Visible : target.Window;
            if (frameBounds.Right - frameBounds.Left != _size.Width || frameBounds.Bottom - frameBounds.Top != _size.Height)
            { detail = "Cannot align the capture surface with screen coordinates."; Close(); return null; }
            var crop = RenderingPolicy.Intersect(RenderingPolicy.Intersect(frameBounds, target.Visible), wanted);
            if (!crop.Contains(required)) { detail = "Window capture does not cover the launcher."; return null; }
            int width = crop.Right - crop.Left, height = crop.Bottom - crop.Top;
            var pixels = new byte[checked(width * height * 4)];
            int stride = _size.Width * 4;
            int start = checked((crop.Top - frameBounds.Top) * stride + (crop.Left - frameBounds.Left) * 4);
            bool nonBlack = false;
            for (int y = 0; y < height; y++)
            {
                _pixels.AsSpan(start + y * stride, width * 4).CopyTo(pixels.AsSpan(y * width * 4, width * 4));
            }
            for (int i = 0; i < pixels.Length; i += 4)
            {
                nonBlack |= pixels[i] != 0 || pixels[i + 1] != 0 || pixels[i + 2] != 0;
                pixels[i + 3] = 255;
            }
            if (!nonBlack) { detail = "Capture returned an entirely black region; using safe fallback."; return null; }
            detail = $"Windows Graphics Capture: 0x{target.Hwnd.ToInt64():X}, {width}x{height}; {reason}; {(latest == null ? "cached window frame" : "new window frame")}.";
            return new DesktopSnapshot(crop, pixels, reason, target.Hwnd);
        }
        finally { latest?.Dispose(); }
    }

    private static bool MatchesSize(Target target, int width, int height) =>
        (target.Visible.Right - target.Visible.Left == width && target.Visible.Bottom - target.Visible.Top == height) ||
        (target.Window.Right - target.Window.Left == width && target.Window.Bottom - target.Window.Top == height);

    private void Open(IntPtr hwnd)
    {
        var item = CreateItem(hwnd);
        _size = item.Size;
        if (_size.Width <= 0 || _size.Height <= 0 || (long)_size.Width * _size.Height > 16_000_000)
            throw new InvalidOperationException("Background window exceeds capture memory budget.");
        _device = CreateDevice();
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _size);
        _session = _pool.CreateCaptureSession(item);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            try { _session.IsCursorCaptureEnabled = false; }
            catch (Exception ex) when (ex.HResult == unchecked((int)0x80004002)) { }
        }
        // The Windows capture indicator is intentionally left to the OS.
        _session.StartCapture();
        _target = hwnd;
    }

    internal void Close()
    {
        var session = _session; var pool = _pool; var device = _device;
        _session = null; _pool = null; _device = null; _target = IntPtr.Zero; _pixels = null; _size = default;
        try { session?.Dispose(); } catch { }
        try { pool?.Dispose(); } catch { }
        try { (device as IDisposable)?.Dispose(); } catch { }
    }

    private static IDirect3DDevice CreateDevice()
    {
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
            new[] { FeatureLevel.Level_11_0, FeatureLevel.Level_10_1 }, out var native).CheckError();
        using (native)
        using (var dxgi = native!.QueryInterface<IDXGIDevice>())
        {
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var ptr));
            try { return MarshalInterface<IDirect3DDevice>.FromAbi(ptr); }
            finally { Marshal.Release(ptr); }
        }
    }

    // IGraphicsCaptureItemInterop is IUnknown-based, not a projected WinRT
    // interface in the 19041 SDK. Use its documented ABI and release each ref.
    private static unsafe GraphicsCaptureItem CreateItem(IntPtr hwnd)
    {
        const string name = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Guid factoryId = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
        Guid itemId = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        Marshal.ThrowExceptionForHR(WindowsCreateString(name, (uint)name.Length, out var hstring));
        IntPtr factory = IntPtr.Zero, item = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(hstring, ref factoryId, out factory));
            var vtable = *(IntPtr**)factory;
            var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtable[3];
            Marshal.ThrowExceptionForHR(create(factory, hwnd, &itemId, &item));
            return MarshalInspectable<GraphicsCaptureItem>.FromAbi(item);
        }
        finally
        {
            if (item != IntPtr.Zero) Marshal.Release(item);
            if (factory != IntPtr.Zero) Marshal.Release(factory);
            WindowsDeleteString(hstring);
        }
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int WindowsCreateString(string source, uint length, out IntPtr hstring);
    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr name, ref Guid iid, out IntPtr factory);
    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr device);
}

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
    private SizeInt32 _pixelSize;
    private SizeInt32 _initialSize;
    private byte[]? _pixels;

    private readonly record struct Target(IntPtr Hwnd, PixelRegion Visible, PixelRegion Window, PixelRegion Client);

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
            PixelRegion client = default;
            if (Win32Interop.GetClientRect(hwnd, out var clientRect))
            {
                var origin = new Win32Interop.POINT();
                if (Win32Interop.ClientToScreen(hwnd, ref origin))
                    client = new PixelRegion(origin.X, origin.Y, origin.X + clientRect.Right, origin.Y + clientRect.Bottom);
            }
            return new Target(hwnd, visible, window, client);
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

        if (_target != target.Hwnd || _pool == null)
        {
            Close();
            Open(target.Hwnd);
        }

        Direct3D11CaptureFrame? latest = null;
        bool received = false;
        try
        {
            var clock = Stopwatch.StartNew();
            int resizes = 0;
            do
            {
                latest = _pool!.TryGetNextFrame();
                if (latest == null)
                {
                    if (_pixels != null) break;
                    Thread.Sleep(15);
                    continue;
                }
                // ContentSize is authoritative. Item.Size and surface allocation
                // can differ on maximized windows or during a display transition.
                var content = latest.ContentSize;
                if (!RenderingPolicy.IsFrameSizeValid(content.Width, content.Height))
                {
                    detail = $"Invalid WGC ContentSize {content.Width}x{content.Height}.";
                    return null;
                }
                if (content.Width != _size.Width || content.Height != _size.Height)
                {
                    var previousSize = _size;
                    latest.Dispose(); latest = null;
                    _pixels = null; _pixelSize = default;
                    _pool.Recreate(_device!, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, content);
                    _size = content;
                    if (++resizes >= 3)
                    {
                        detail = $"WGC resize still pending: {previousSize.Width}x{previousSize.Height} -> {content.Width}x{content.Height}; pool recreated.";
                        return null;
                    }
                    Thread.Sleep(15);
                    continue;
                }
                for (int k = 0; k < 2; k++)
                {
                    var next = _pool.TryGetNextFrame();
                    if (next == null) break;
                    if (next.ContentSize.Width != content.Width || next.ContentSize.Height != content.Height)
                    { next.Dispose(); break; }
                    latest.Dispose(); latest = next;
                }
                using var bitmap = SoftwareBitmap.CreateCopyFromSurfaceAsync(latest.Surface, BitmapAlphaMode.Ignore).AsTask().GetAwaiter().GetResult();
                if (bitmap.PixelWidth < content.Width || bitmap.PixelHeight < content.Height ||
                    !RenderingPolicy.IsFrameSizeValid(bitmap.PixelWidth, bitmap.PixelHeight) ||
                    bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
                { detail = $"Unexpected WGC surface {bitmap.PixelWidth}x{bitmap.PixelHeight}, content {content.Width}x{content.Height}."; return null; }
                int surfaceStride = checked(bitmap.PixelWidth * 4);
                var buffer = new Windows.Storage.Streams.Buffer(checked((uint)(surfaceStride * bitmap.PixelHeight)));
                buffer.Length = buffer.Capacity;
                bitmap.CopyToBuffer(buffer);
                using var reader = DataReader.FromBuffer(buffer);
                var raw = new byte[checked(surfaceStride * bitmap.PixelHeight)];
                reader.ReadBytes(raw);
                int contentStride = checked(content.Width * 4);
                _pixels = new byte[checked(contentStride * content.Height)];
                for (int y = 0; y < content.Height; y++)
                    raw.AsSpan(y * surfaceStride, contentStride).CopyTo(_pixels.AsSpan(y * contentStride, contentStride));
                _pixelSize = content;
                received = true;
                break;
            } while (clock.ElapsedMilliseconds < RenderingPolicy.WindowCaptureFirstFrameTimeoutMs);
            if (_pixels == null) { detail = $"WGC frame pending; pool {_size.Width}x{_size.Height}."; return null; }
            var current = FindTarget(launcher, required);
            if (current != selected)
            { detail = "Background window changed during capture."; Close(); return null; }
            var resolved = RenderingPolicy.ResolveFrameBounds(_pixelSize.Width, _pixelSize.Height, target.Visible, target.Window, target.Client);
            if (resolved is not { } frameBounds)
            {
                detail = $"WGC geometry mismatch: initial {_initialSize.Width}x{_initialSize.Height}; content {_pixelSize.Width}x{_pixelSize.Height}; visible {target.Visible}; window {target.Window}; client {target.Client}.";
                return null;
            }
            var crop = RenderingPolicy.Intersect(RenderingPolicy.Intersect(frameBounds, target.Visible), wanted);
            if (!crop.Contains(required)) { detail = "Window capture does not cover the launcher."; return null; }
            int width = crop.Right - crop.Left, height = crop.Bottom - crop.Top;
            var pixels = new byte[checked(width * height * 4)];
            int stride = _pixelSize.Width * 4;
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
            detail = $"Windows Graphics Capture: 0x{target.Hwnd.ToInt64():X}, {width}x{height}; {reason}; {(received ? "new window frame" : "cached window frame")}; pool {_size.Width}x{_size.Height}; content {_pixelSize.Width}x{_pixelSize.Height}.";
            return new DesktopSnapshot(crop, pixels, reason, target.Hwnd);
        }
        finally { latest?.Dispose(); }
    }

    private void Open(IntPtr hwnd)
    {
        var item = CreateItem(hwnd);
        _size = item.Size;
        _initialSize = _size;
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
        _session = null; _pool = null; _device = null; _target = IntPtr.Zero; _pixels = null; _size = default; _pixelSize = default; _initialSize = default;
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

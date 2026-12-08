using System;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Threading;
using Vortice.Direct3D;
using Vortice;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// Owns the duplication session for one unrotated output on the renderer's
// D3D11 adapter. Only used after the real launcher exclusion probe passes.
// All frame operations are serialized by BackgroundCaptureService.
internal sealed class DdaDesktopCapture
{
    private readonly DiagnosticJournal _journal;
    internal DdaDesktopCapture(DiagnosticJournal journal) => _journal = journal;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private PixelRegion _bounds;
    private long _revision;
    private bool _hasFrame;
    private readonly object _poolGate = new();
    private readonly List<ID3D11Texture2D> _pool = new();
    private long _poolGeneration;

    private static IDXGIOutputDuplication OpenOutput(ID3D11Device device, PixelRegion required, out PixelRegion bounds)
    {
        using var dxgi = device.QueryInterface<IDXGIDevice>();
        using var adapter = dxgi.GetAdapter();
        for (uint i = 0; adapter.EnumOutputs(i, out var output).Success; i++)
        {
            using (output)
            {
                var desc = output.Description;
                var r = desc.DesktopCoordinates;
                var candidate = new PixelRegion(r.Left, r.Top, r.Right, r.Bottom);
                if ((int)desc.Rotation > 1 || !candidate.Contains(required)) continue;
                using var output1 = output.QueryInterface<IDXGIOutput1>();
                bounds = candidate;
                return output1.DuplicateOutput(device);
            }
        }
        throw new InvalidOperationException("No matching unrotated DXGI output on the renderer adapter (possibly indirect DisplayLink output or spanning monitors).");
    }

    private void EnsureOpen(ID3D11Device device, PixelRegion required)
    {
        if (_duplication != null && _device?.NativePointer == device.NativePointer && _bounds.Contains(required)) return;
        Close();
        try
        {
            _device = device.QueryInterface<ID3D11Device>();
            _context = _device.ImmediateContext;
            _duplication = OpenOutput(_device, required, out _bounds);
            _journal.Write("DDA-CAPTURE", $"Duplication opened; output={_bounds}; required={required}");
            if (!RenderingPolicy.IsFrameSizeValid(_bounds.Right - _bounds.Left, _bounds.Bottom - _bounds.Top))
                throw new InvalidOperationException("DXGI output exceeds capture memory budget.");
        }
        catch { Close(); throw; }
    }

    internal DesktopSnapshot? TryCapture(ID3D11Device device, PixelRegion required, DesktopSnapshot? previous,
        out string detail, out bool failed)
    {
        failed = false;
        DesktopSnapshot? newSnapshot = null;
        detail = "DXGI frame pending.";
        try
        {
            EnsureOpen(device, required);
            bool reusable = _hasFrame && previous is { IsDda: true, GpuTexture: not null } &&
                previous.GpuDevice == device.NativePointer && previous.Bounds == _bounds && previous.GpuRevision == _revision;
            var res = _duplication!.AcquireNextFrame(0, out var info, out var resource);
            if (res == Vortice.DXGI.ResultCode.WaitTimeout)
            {
                if (reusable) { detail = "DXGI desktop unchanged; experimental GPU-direct."; return previous; }
                return null;
            }
            if (!res.Success) throw new InvalidOperationException($"DXGI AcquireNextFrame failed: {res}");
            try
            {
                if (resource == null) throw new InvalidOperationException("DXGI returned no desktop resource.");
                if (reusable && info.LastPresentTime == 0)
                { detail = "DXGI pointer-only frame; experimental GPU-direct."; return previous; }
                using var frame = resource.QueryInterface<ID3D11Texture2D>();
                int width = _bounds.Right - _bounds.Left, height = _bounds.Bottom - _bounds.Top;
                if (frame.Description.Width != (uint)width || frame.Description.Height != (uint)height ||
                    frame.Description.Format != Format.B8G8R8A8_UNorm)
                    throw new InvalidOperationException("Unexpected DXGI output texture geometry or format.");
                long generation = _poolGeneration;
                var texture = Rent(width, height);
                bool published = false;
                try
                {
                    // Retain one complete desktop image in GPU memory. This
                    // also allows moving the launcher over a static desktop
                    // without needing a new desktop-present event.
                    _context!.CopySubresourceRegion(texture, 0, 0, 0, 0, frame, 0, new Box(0, 0, 0, width, height, 1));
                    _revision++;
                    _hasFrame = true;
                    detail = $"DXGI experimental GPU-direct; {width}x{height}; accumulated frames {info.AccumulatedFrames}.";
                    newSnapshot = new DesktopSnapshot(_bounds, Array.Empty<byte>(), "DXGI desktop", gpuTexture: texture,
                        gpuDevice: device.NativePointer, gpuRevision: _revision, recycle: t => Recycle(t, generation), isDda: true);
                    published = true;
                    return newSnapshot;
                }
                finally { if (!published) Recycle(texture, generation); }
            }
            finally
            {
                resource?.Dispose();
                _duplication.ReleaseFrame().CheckError();
            }
        }
        catch (Exception ex)
        {
            newSnapshot?.ReleaseGpu();
            failed = true;
            detail = $"DXGI capture unavailable: {ex.Message} (0x{ex.HResult:X8}).";
            _journal.Write("DDA-CAPTURE", detail);
            Close();
            return null;
        }
    }

    private ID3D11Texture2D Rent(int width, int height)
    {
        lock (_poolGate)
        {
            if (_pool.Count > 0)
            {
                var tex = _pool[^1]; _pool.RemoveAt(_pool.Count - 1);
                return tex;
            }
        }
        return _device!.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource
        });
    }

    private void Recycle(ID3D11Texture2D texture, long generation)
    {
        lock (_poolGate)
        {
            if (generation == _poolGeneration && _pool.Count < 2) { _pool.Add(texture); return; }
        }
        texture.Dispose();
    }

    internal void Close()
    {
        if (_duplication == null && _context == null && _device == null) return;
        _journal.Write("DDA-CAPTURE", $"Close duplication; output={_bounds}; revision={_revision}; hasFrame={_hasFrame}");
        lock (_poolGate)
        {
            _poolGeneration++;
            foreach (var tex in _pool) tex.Dispose();
            _pool.Clear();
        }
        _duplication?.Dispose(); _duplication = null;
        _context?.Dispose(); _context = null;
        _device?.Dispose(); _device = null;
        _hasFrame = false; _bounds = default;
    }

    // The diagnostic uses a separate device on the same adapter. Its staging
    // readback never maps the renderer's immediate context.
    internal static (uint A, uint B, int Samples, bool Matched) ReadMarkerPair(
        ID3D11Device renderer, int ax, int ay, int bx, int by, uint expectedA, uint expectedB, bool exclusionPhase, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var dxgi = renderer.QueryInterface<IDXGIDevice>();
        using var adapter = dxgi.GetAdapter();
        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport,
            new[] { FeatureLevel.Level_11_0, FeatureLevel.Level_10_1 }, out var native).CheckError();
        using var device = native!;
        cancellationToken.ThrowIfCancellationRequested();
        var required = new PixelRegion(Math.Min(ax, bx), Math.Min(ay, by), Math.Max(ax, bx) + 1, Math.Max(ay, by) + 1);
        using var duplication = OpenOutput(device, required, out var bounds);
        using var context = device.ImmediateContext;
        using var staging = device.CreateTexture2D(new Texture2DDescription
        {
            Width = 2, Height = 1, MipLevels = 1, ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read
        });
        var clock = Stopwatch.StartNew();
        int samples = 0;
        uint a = 0, b = 0;
        while (samples < RenderingPolicy.DdaProbeMaxFrames && clock.ElapsedMilliseconds < RenderingPolicy.DdaProbeTimeoutMs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var res = duplication.AcquireNextFrame(80, out var info, out var resource);
            if (res == Vortice.DXGI.ResultCode.WaitTimeout) { resource?.Dispose(); continue; }
            if (!res.Success) { resource?.Dispose(); throw new InvalidOperationException($"DXGI probe acquire failed: {res}"); }
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (resource == null) throw new InvalidOperationException("DXGI probe returned no desktop resource.");
                if (info.LastPresentTime == 0) continue; // pointer-only update
                using var frame = resource.QueryInterface<ID3D11Texture2D>();
                if (frame.Description.Width != (uint)(bounds.Right - bounds.Left) ||
                    frame.Description.Height != (uint)(bounds.Bottom - bounds.Top) ||
                    frame.Description.Format != Format.B8G8R8A8_UNorm)
                    throw new InvalidOperationException("DXGI probe output geometry or format mismatch.");
                int x = ax - bounds.Left, y = ay - bounds.Top;
                context.CopySubresourceRegion(staging, 0, 0, 0, 0, frame, 0, new Box(x, y, 0, x + 1, y + 1, 1));
                x = bx - bounds.Left; y = by - bounds.Top;
                context.CopySubresourceRegion(staging, 0, 1, 0, 0, frame, 0, new Box(x, y, 0, x + 1, y + 1, 1));
                var map = context.Map(staging, 0, MapMode.Read);
                try
                {
                    uint Read(int offset) => (uint)(Marshal.ReadByte(map.DataPointer, offset + 2) |
                        Marshal.ReadByte(map.DataPointer, offset + 1) << 8 | Marshal.ReadByte(map.DataPointer, offset) << 16);
                    a = Read(0); b = Read(4);
                }
                finally { context.Unmap(staging, 0); }
                cancellationToken.ThrowIfCancellationRequested();
                samples++;
                if (RenderingPolicy.DdaProbeSampleMatches(a, b, expectedA, expectedB, exclusionPhase))
                    return (a, b, samples, true);
            }
            finally { resource?.Dispose(); duplication.ReleaseFrame().CheckError(); }
        }
        return (a, b, samples, false);
    }
}

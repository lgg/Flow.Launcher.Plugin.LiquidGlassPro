using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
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
using Vortice.Mathematics;
using Flow.Launcher.Plugin.LiquidGlassPro.Native;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal readonly record struct CaptureTarget(IntPtr Hwnd, PixelRegion Visible, PixelRegion Window, PixelRegion Client, uint ProcessId, bool Supported);

// All calls are serialized on the capture worker. Keep one D3D11 device for
// all window sessions and read only their intersecting rectangles to CPU.
internal sealed class WindowGraphicsCapture
{
    private readonly DiagnosticJournal _journal;
    private readonly GpuAccessGate _gpuAccess;
    private readonly WgcArrivalLatch _arrivals = new();
    private long _frames, _copies, _copyBytes;
    private bool _eventDriven, _modern;
    private int _fps = 60;
    private long _dirtyFrames, _dirtyRects, _dirtyUnavailable;
    internal string ModernDiagnostics => $"dirty metadata frames={Interlocked.Read(ref _dirtyFrames)}; rects={Interlocked.Read(ref _dirtyRects)}; unavailable={Interlocked.Read(ref _dirtyUnavailable)}";
    internal bool FramePending => _arrivals.Pending;
    internal long Arrivals => _arrivals.Signals;
    internal long Frames => Interlocked.Read(ref _frames);
    internal (long Copies, long Bytes) CopyWork => (Interlocked.Read(ref _copies), Interlocked.Read(ref _copyBytes));
    internal WindowGraphicsCapture(DiagnosticJournal journal, GpuAccessGate gpuAccess) { _journal = journal; _gpuAccess = gpuAccess; }
    internal void BeginRequest(bool eventDriven, bool modern, int fps)
    {
        fps = Math.Clamp(fps, 1, 60);
        if (_eventDriven != eventDriven || _modern != modern || (_modern && _fps != fps))
        { Close(); _eventDriven = eventDriven; _modern = modern; _fps = fps; }
        _arrivals.Consume();
    }
    private void CountCopy(int width, int height)
    { Interlocked.Increment(ref _copies); Interlocked.Add(ref _copyBytes, (long)width * height * 4); }
    private static long FrameQpc(Direct3D11CaptureFrame frame)
    {
        TimeSpan? time = frame.SystemRelativeTime;
        if (!time.HasValue || time.Value.Ticks <= 0) return 0;
        double qpc = time.Value.Ticks * (double)Stopwatch.Frequency / TimeSpan.TicksPerSecond;
        return qpc > 0 && qpc <= Stopwatch.GetTimestamp() ? (long)qpc : 0;
    }
    private void ObserveDirty(Source source, Direct3D11CaptureFrame frame)
    {
        if (!source.Options.DirtyReportOnly) return;
        try
        {
            int? count = WgcModernInterop.DirtyRectCount(frame, frame.ContentSize.Width, frame.ContentSize.Height);
            if (count.HasValue) { Interlocked.Increment(ref _dirtyFrames); Interlocked.Add(ref _dirtyRects, count.Value); }
            else Interlocked.Increment(ref _dirtyUnavailable);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Interlocked.Increment(ref _dirtyUnavailable); }
    }
    private sealed class Source : IDisposable
    {
        internal readonly IntPtr Hwnd;
        internal readonly uint ProcessId;
        private int _closed;
        internal bool IsClosed => Volatile.Read(ref _closed) != 0;
        internal readonly GraphicsCaptureItem Item;
        internal readonly Direct3D11CaptureFramePool Pool;
        internal readonly GraphicsCaptureSession Session;
        internal SizeInt32 Size;
        internal long LastUsedMs = Environment.TickCount64;
        internal long FrameVersion;
        internal long SessionId;
        internal readonly WgcArrivalLatch Arrival = new();
        private readonly WgcArrivalLatch _ownerArrival;
        private readonly bool _events;
        private int _disposed;
        private long _lastDrain;
        internal bool CanDrain(bool eventDriven)
        {
            bool pending = Arrival.Consume(); long now = Environment.TickCount64;
            if (eventDriven && Frame != null && !pending && now - _lastDrain < 125) return false;
            _lastDrain = now; return true;
        }
        internal readonly WgcModernInterop.Options Options;
        internal long CreatedMs = Environment.TickCount64;
        internal Direct3D11CaptureFrame? Frame;
        internal ID3D11Texture2D? Staging;
        internal PixelRegion CachedCrop, CachedFrameBounds;
        internal bool SoftwareReadback;
        internal string ReadbackFailure = "";
        internal DesktopSnapshot? Cached;
        internal Source(IntPtr hwnd, uint processId, IDirect3DDevice device, WgcArrivalLatch ownerArrival, bool modern, int fps, bool events, bool monitor = false, Action<SizeInt32>? reserve = null)
        {
            _ownerArrival = ownerArrival; _events = events;
            Hwnd = hwnd; ProcessId = processId; Item = CreateItem(hwnd, monitor); Size = Item.Size;
            if (!RenderingPolicy.IsFrameSizeValid(Size.Width, Size.Height))
                throw new InvalidOperationException("Window capture exceeds memory budget.");
            reserve?.Invoke(Size);
            Pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, Size);
            try
            {
                Session = Pool.CreateCaptureSession(Item);
                try
                {
                    if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                    {
                        try { Session.IsCursorCaptureEnabled = false; }
                        catch (Exception ex) when (ex.HResult == unchecked((int)0x80004002)) { }
                    }
                    if (modern)
                    {
                        try { Options = WgcModernInterop.Configure(Session, fps); }
                        catch (Exception ex) when (ex is not OutOfMemoryException) { Options = default; }
                    }
                    Item.Closed += OnItemClosed;
                    try
                    {
                        if (_events) Pool.FrameArrived += OnFrameArrived;
                        Session.StartCapture();
                    }
                    catch { if (_events) Pool.FrameArrived -= OnFrameArrived; Item.Closed -= OnItemClosed; throw; }
                }
                catch { Session.Dispose(); throw; }
            }
            catch { Pool.Dispose(); throw; }
        }
        private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            Arrival.Signal(); _ownerArrival.Signal();
        }
        private void OnItemClosed(GraphicsCaptureItem sender, object args)
        { Interlocked.Exchange(ref _closed, 1); _ownerArrival.Signal(); }
        internal void Invalidate()
        {
            Frame?.Dispose(); Frame = null; Cached = null; CachedCrop = default; CachedFrameBounds = default;
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                try { if (_events) Pool.FrameArrived -= OnFrameArrived; }
                finally { Item.Closed -= OnItemClosed; }
            }
            finally
            {
                try { Invalidate(); }
                finally
                {
                    try { Staging?.Dispose(); Staging = null; }
                    finally { try { Session.Dispose(); } finally { Pool.Dispose(); } }
                }
            }
        }
    }

    private readonly Dictionary<IntPtr, Source> _sources = new();
    private Source? _monitorSource;
    private long _monitorPublishedVersion = -1;
    private PixelRegion _monitorPublishedCrop;
    private long _monitorRetryAfter;
    private bool MonitorFailure(string reason, out string detail)
    {
        CloseMonitor(); _monitorRetryAfter = Environment.TickCount64 + 1500; detail = reason; return false;
    }
    private ID3D11Device? _native;
    private ID3D11DeviceContext? _context;
    private IDirect3DDevice? _device;
    private IntPtr _requestedDevice;
    private bool _directDevice;
    private string _directFailure = "";
    private long _revision;
    private readonly object _poolGate = new();
    private readonly List<ID3D11Texture2D> _recycled = new();
    private long _poolGeneration;
    private sealed record PlanEntry(CaptureTarget Target, List<PixelRegion> Parts, PixelRegion Crop);
    private sealed record CapturePlan(PixelRegion Wanted, CaptureTarget[] Targets, List<PlanEntry> Entries);
    private CapturePlan? _plan;
    private readonly record struct CompositionPart(CaptureTarget Target, long Session, long Frame, PixelRegion Bounds, PixelRegion Crop);
    private CompositionPart[]? _lastCompositionParts;
    private CapturePlan? _lastCompositionPlan;
    private PixelRegion _lastCompositionRequired;
    private long _lastCompositionOpening, _lastCpuCompositionId;
    private long _nextSourceSession;
    private long _planHits, _compositionHits;
    internal string CacheDiagnostics => $"plan hits={Interlocked.Read(ref _planHits)}; composition hits={Interlocked.Read(ref _compositionHits)}";

    private bool CompositionUnchanged(CapturePlan plan, PixelRegion required, DesktopSnapshot? opening, CompositionPart[] parts)
        => ReferenceEquals(plan, _lastCompositionPlan) && required == _lastCompositionRequired &&
            (opening?.FrameId ?? 0) == _lastCompositionOpening && _lastCompositionParts != null &&
            _lastCompositionParts.AsSpan().SequenceEqual(parts);
    private void RecordComposition(CapturePlan plan, PixelRegion required, DesktopSnapshot? opening, CompositionPart[] parts)
    {
        _lastCompositionPlan = plan; _lastCompositionRequired = required; _lastCompositionOpening = opening?.FrameId ?? 0;
        _lastCompositionParts = parts;
    }
    private CapturePlan GetPlan(PixelRegion wanted, List<CaptureTarget> targets)
    {
        if (_plan is { } cached && cached.Wanted == wanted && targets.SequenceEqual(cached.Targets))
        { Interlocked.Increment(ref _planHits); return cached; }
        var remaining = new List<PixelRegion> { wanted };
        var entries = new List<PlanEntry>();
        foreach (var target in targets)
        {
            var hits = remaining.Select(rect => RenderingPolicy.Intersect(rect, target.Visible)).Where(rect => !rect.IsEmpty).ToList();
            if (hits.Count == 0) continue;
            remaining = remaining.SelectMany(rect => RenderingPolicy.Subtract(rect, target.Visible)).ToList();
            if (target.Supported && entries.Count < RenderingPolicy.MaximumCaptureWindows)
            {
                PixelRegion crop = default;
                foreach (var hit in hits) crop = RenderingPolicy.Union(crop, hit);
                entries.Add(new(target, hits, crop));
            }
            if (remaining.Count == 0) break;
        }
        return _plan = new(wanted, targets.ToArray(), entries);
    }
    // Reserve room for the source frame pool (3 BGRA textures) and, for
    // CPU fallback, a staging texture plus a managed crop. Actual driver
    // allocation overhead and active output textures are not included.
    private void ReserveSourcePixels(Source? replacing, int width, int height, bool monitor)
    {
        long proposed = WgcArrivalLatch.SourceBudgetBytes(width, height, monitor || _directDevice);
        long CurrentBytes() => _sources.Values.Where(s => !ReferenceEquals(s, replacing))
            .Sum(s => WgcArrivalLatch.SourceBudgetBytes(s.Size.Width, s.Size.Height, _directDevice));
        foreach (var candidate in _sources.Values.Where(s => !ReferenceEquals(s, replacing)).OrderBy(s => s.LastUsedMs).ToArray())
        {
            if (proposed + CurrentBytes() <= WgcArrivalLatch.MaxSourceBytes) break;
            // Do not evict a source used by the current composition.
            if (_activeTargets.Contains(candidate.Hwnd)) continue;
            RemoveSource(candidate.Hwnd);
        }
        if (proposed <= 0 || proposed + CurrentBytes() > WgcArrivalLatch.MaxSourceBytes)
            throw new InvalidOperationException("WGC aggregate frame-pool/crop budget exceeded.");
    }
    private HashSet<IntPtr> _activeTargets = new();

    private static PixelRegion Region(Win32Interop.RECT r) => new(r.Left, r.Top, r.Right, r.Bottom);

    // Z-order is front-to-back. Unsupported windows still occupy their region,
    // so an opaque window behind them cannot be mistaken for visible content.
    private static List<CaptureTarget> FindTargets(IntPtr launcher, PixelRegion wanted)
    {
        var result = new List<CaptureTarget>();
        var remaining = new List<PixelRegion> { wanted };
        if (!Win32Interop.IsWindow(launcher)) return result;
        Win32Interop.GetWindowThreadProcessId(launcher, out uint ownProcess);
        IntPtr hwnd = launcher;
        for (int i = 0; i < 512; i++)
        {
            hwnd = Win32Interop.GetWindow(hwnd, 2);
            if (hwnd == IntPtr.Zero) break;
            if (Win32Interop.IsWindowCaptureHidden(hwnd) || Win32Interop.IsIconic(hwnd) ||
                !Win32Interop.GetWindowRect(hwnd, out var outer)) continue;
            var window = Region(outer);
            var visible = Win32Interop.DwmGetWindowBounds(hwnd, 9, out var frame, Marshal.SizeOf<Win32Interop.RECT>()) == 0 ? Region(frame) : window;
            if (!remaining.Any(rect => rect.Intersects(visible))) continue;
            remaining = remaining.SelectMany(rect => RenderingPolicy.Subtract(rect, visible)).ToList();
            Win32Interop.GetWindowThreadProcessId(hwnd, out uint process);
            PixelRegion client = default;
            if (Win32Interop.GetClientRect(hwnd, out var clientRect))
            {
                var origin = new Win32Interop.POINT();
                if (Win32Interop.ClientToScreen(hwnd, ref origin))
                    client = new PixelRegion(origin.X, origin.Y, origin.X + clientRect.Right, origin.Y + clientRect.Bottom);
            }
            result.Add(new CaptureTarget(hwnd, visible, window, client, process, process != 0 && process != ownProcess && !Win32Interop.IsLayered(hwnd)));
            if (remaining.Count == 0 || remaining.Count > 64) break;
        }
        return result;
    }

    private void CloseMonitor()
    {
        var old = _monitorSource; _monitorSource = null;
        _monitorPublishedVersion = -1; _monitorPublishedCrop = default;
        if (old != null)
            try { old.Dispose(); } catch (Exception ex) { _journal.Write("WGC-MONITOR", $"Session disposal failed: 0x{ex.HResult:X8}"); }
    }

    private static bool HasConfirmedMonitorExclusion(IntPtr launcher) =>
        Win32Interop.GetWindowDisplayAffinity(launcher, out uint affinity) && affinity == Win32Interop.WDA_EXCLUDEFROMCAPTURE;

    // Returns true for an active/pending monitor session; false requests the
    // existing safe window-composition path. WCA_EXCLUDED_FROM_DDA is NOT enough.
    internal bool TryCaptureMonitor(IntPtr launcher, IntPtr monitor, PixelRegion required, PixelRegion wanted, string reason,
        DesktopSnapshot? previous, ID3D11Device? renderDevice, Func<bool> isCanceled, out DesktopSnapshot? snapshot, out string detail)
    {
        snapshot = null;
        bool supported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) && GraphicsCaptureSession.IsSupported();
        bool hasDisplay = Win32Interop.TryGetMonitorInfo(monitor, out var info);
        var bounds = hasDisplay ? Region(info.Monitor) : default;
        bool confirmed = supported && HasConfirmedMonitorExclusion(launcher);
        if (isCanceled() || !RenderingPolicy.CanUseMonitorWgc(supported, confirmed, bounds.Contains(required), renderDevice != null))
        { CloseMonitor(); detail = "WGC monitor unavailable: needs confirmed WDA_EXCLUDEFROMCAPTURE, one display and a shared GPU device."; return false; }
        if (Environment.TickCount64 < _monitorRetryAfter)
        { detail = "WGC monitor retry cooldown."; return false; }
        try
        {
            EnsureDevice(renderDevice);
            if (!_directDevice) return MonitorFailure("WGC monitor shared GPU unavailable.", out detail);
            foreach (var hwnd in _sources.Keys.ToArray()) RemoveSource(hwnd);
            if (_monitorSource == null || _monitorSource.Hwnd != monitor || _monitorSource.IsClosed)
            {
                CloseMonitor(); ReserveSourcePixels(null, width: bounds.Right-bounds.Left, height: bounds.Bottom-bounds.Top, monitor: true);
                _monitorSource = new Source(monitor, 0, _device!, _arrivals, _modern, _fps, _eventDriven, monitor: true, reserve: size => ReserveSourcePixels(null, size.Width, size.Height, true));
                _journal.Write("WGC-MONITOR", $"Session started; display={bounds}; WDA confirmed; capture border may be visible");
            }
            var source = _monitorSource;
            int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
            if (source.Size.Width != width || source.Size.Height != height)
            return MonitorFailure("WGC monitor size changed; falling back to windows.", out detail);
            if (source.CanDrain(_eventDriven)) for (int i = 0; i < 3; i++)
            {
                var next = source.Pool.TryGetNextFrame();
                if (next == null) break;
                if (next.ContentSize.Width != width || next.ContentSize.Height != height)
                { next.Dispose(); return MonitorFailure("WGC monitor geometry changed.", out detail); }
                source.Frame?.Dispose(); source.Frame = next; source.FrameVersion++; Interlocked.Increment(ref _frames); ObserveDirty(source, next);
            }
            if (source.Frame == null)
            {
                if (Environment.TickCount64 - source.CreatedMs > 750)
                return MonitorFailure("WGC monitor first frame timed out.", out detail);
                detail = "WGC monitor first frame pending."; return true;
            }
            var crop = RenderingPolicy.Intersect(bounds, wanted);
            if (!crop.Contains(required)) { CloseMonitor(); detail = "WGC monitor crop no longer covers the window."; return false; }
            if (isCanceled() || !HasConfirmedMonitorExclusion(launcher))
            { CloseMonitor(); detail = "WGC monitor canceled or exclusion lost."; return false; }
            if (previous is { IsMonitorWgc: true, GpuTexture: not null } && previous.GpuDevice == _native!.NativePointer &&
                _monitorPublishedVersion == source.FrameVersion && _monitorPublishedCrop == crop)
            { snapshot = previous; detail = "WGC monitor frame unchanged."; return true; }
            using var input = GetTexture(source.Frame.Surface);
            ValidateFrameTexture(input, source.Size);
            int x = crop.Left - bounds.Left, y = crop.Top - bounds.Top;
            int cw = crop.Right - crop.Left, ch = crop.Bottom - crop.Top;
            long poolGeneration = _poolGeneration;
            var output = RentCompositionTexture(cw, ch);
            bool published = false;
            try
            {
                using (var gpu = _gpuAccess.EnterWorker())
                    _context!.CopySubresourceRegion(output, 0, 0, 0, 0, input, 0, new Box(x, y, 0, x + cw, y + ch, 1));
                CountCopy(cw, ch);
                if (isCanceled() || !HasConfirmedMonitorExclusion(launcher))
                { detail = "WGC monitor canceled or exclusion lost before publication."; CloseMonitor(); return false; }
                snapshot = new DesktopSnapshot(crop, Array.Empty<byte>(), reason, gpuTexture: output,
                    gpuDevice: _native!.NativePointer, gpuRevision: ++_revision, recycle: tex => RecycleCompositionTexture(tex, poolGeneration), isMonitorWgc: true, sourcePresentAt: FrameQpc(source.Frame), wgcEvents:_eventDriven, wgcModern:source.Options.DirtyReportOnly && source.Options.MinimumInterval);
                published = true; _monitorPublishedVersion = source.FrameVersion; _monitorPublishedCrop = crop;
                detail = $"WGC monitor GPU-direct; {cw}x{ch}; frame={source.FrameVersion}; WDA confirmed.";
                return true;
            }
            finally { if (!published) RecycleCompositionTexture(output, poolGeneration); }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { return MonitorFailure($"WGC monitor failed: {ex.Message}", out detail); }
    }

    internal DesktopSnapshot? TryCapture(IntPtr launcher, PixelRegion required, PixelRegion wanted,
        string reason, DesktopSnapshot? opening, DesktopSnapshot? previous, ID3D11Device? renderDevice, Func<bool> isCanceled, out string detail)
    {
        CloseMonitor();
        detail = "Windows Graphics Capture is unavailable.";
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) || !GraphicsCaptureSession.IsSupported())
        { Close(); return null; }
        if (!wanted.Contains(required) || !RenderingPolicy.IsFrameSizeValid(wanted.Right - wanted.Left, wanted.Bottom - wanted.Top))
        { detail = "Invalid background region."; return null; }
        var targets = FindTargets(launcher, wanted);
        var capturePlan = GetPlan(wanted, targets);
        var plan = capturePlan.Entries;
        var active = _activeTargets = plan.Select(entry => entry.Target.Hwnd).ToHashSet();
        long now = Environment.TickCount64;
        foreach (var key in _sources.Keys.Where(key => !active.Contains(key) &&
            (_sources[key].IsClosed || now - _sources[key].LastUsedMs > RenderingPolicy.SourceKeepAliveMs)).ToArray())
            RemoveSource(key);
        foreach (var key in _sources.Keys.Where(key => !active.Contains(key))
            .OrderByDescending(key => _sources[key].LastUsedMs).Skip(2).ToArray()) RemoveSource(key);
        if (plan.Count == 0)
        { detail = "No supported visible background windows intersect the launcher."; return null; }
        if (isCanceled()) { detail = "Obsolete WGC capture canceled before device initialization."; return null; }
        EnsureDevice(renderDevice);
        if (isCanceled()) { detail = "Obsolete WGC capture canceled after device initialization."; return null; }
        if (_directDevice)
        {
            try { return ComposeGpu(launcher, required, wanted, reason, opening, previous, targets, capturePlan, isCanceled, out detail); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (isCanceled()) { detail = "Obsolete WGC capture canceled during GPU composition."; return null; }
                var requested = _requestedDevice;
                Close();
                _requestedDevice = requested;
                _directFailure = $"GPU-direct unavailable: 0x{ex.HResult:X8}: {ex.Message}";
                _journal.Write("WGC", _directFailure);
                OpenDevice(null);
            }
        }

        var ready = new List<(PlanEntry Entry, DesktopSnapshot Snapshot, Source Source)>();
        var errors = new List<string>();
        bool warming = false;
        foreach (var entry in plan)
        {
            if (isCanceled()) { detail = "Obsolete WGC capture canceled between source windows."; return null; }
            try
            {
                var snapshot = Capture(entry.Target, entry.Crop, reason, out string status);
                if (snapshot != null) ready.Add((entry, snapshot, _sources[entry.Target.Hwnd]));
                else
                {
                    errors.Add(status);
                    if (_sources.TryGetValue(entry.Target.Hwnd, out var pending) && Environment.TickCount64 - pending.CreatedMs < 350) warming = true;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { errors.Add(ex.Message); RemoveSource(entry.Target.Hwnd); }
        }
        if (isCanceled() || ready.Count == 0 || (warming && previous != null))
        { detail = "WGC waiting/unavailable: " + string.Join("; ", errors); return null; }
        if (!targets.SequenceEqual(FindTargets(launcher, wanted)))
        { detail = "Background window geometry/order changed during capture."; return null; }
        var signatures = ready.Select(e => new CompositionPart(e.Entry.Target, e.Source.SessionId, e.Source.FrameVersion,
            e.Source.CachedFrameBounds, e.Snapshot.Bounds)).ToArray();
        if (previous is { IsGpu: false } && previous.FrameId == _lastCpuCompositionId &&
            CompositionUnchanged(capturePlan, required, opening, signatures))
        {
            Interlocked.Increment(ref _compositionHits);
            detail = "WGC CPU composition unchanged.";
            return previous;
        }
        int width = wanted.Right - wanted.Left, height = wanted.Bottom - wanted.Top;
        byte[] output = new byte[checked(width * height * 4)];
        for (int i = 0; i < output.Length; i += 4)
        { output[i] = 38; output[i + 1] = 34; output[i + 2] = 34; output[i + 3] = 255; }
        if (opening is { IsGpu: false } && opening.SourceWindow == IntPtr.Zero)
        {
            var overlap = RenderingPolicy.Intersect(wanted, opening.Bounds);
            if (!overlap.IsEmpty) Blit(opening, overlap, wanted, output);
        }
        int count = 0, softwareCount = 0; long covered = 0;
        IntPtr first = IntPtr.Zero;
        foreach (var item in ready)
        {
            bool painted = false;
            foreach (var part in item.Entry.Parts)
            {
                var rect = RenderingPolicy.Intersect(item.Snapshot.Bounds, part);
                if (rect.IsEmpty) continue;
                Blit(item.Snapshot, rect, wanted, output);
                var inside = RenderingPolicy.Intersect(rect, required);
                if (!inside.IsEmpty) covered += (long)(inside.Right - inside.Left) * (inside.Bottom - inside.Top);
                painted = true;
            }
            if (!painted) continue;
            count++;
            if (item.Source.SoftwareReadback) softwareCount++;
            if (first == IntPtr.Zero) first = item.Entry.Target.Hwnd;
        }
        if (count == 0 || covered == 0 || isCanceled())
        { detail = "WGC CPU composition unavailable or canceled."; return null; }
        if (!targets.SequenceEqual(FindTargets(launcher, wanted)))
        { detail = "Background window geometry/order changed during composition."; return null; }
        long requiredArea = (long)(required.Right - required.Left) * (required.Bottom - required.Top);
        bool partial = covered < requiredArea;
        detail = $"WGC composed {count}/{plan.Count} windows; {width}x{height}; live coverage {100.0 * covered / requiredArea:F0}%; GPU crops {count - softwareCount}, software crops {softwareCount}; {reason}." +
            (partial ? " Uncovered area uses opening snapshot or neutral tint." : "") +
            (errors.Count == 0 ? "" : " " + string.Join("; ", errors)) + " " + _directFailure;
        var result = new DesktopSnapshot(wanted, output, reason, first, count, partial, sourcePresentAt: ready.Min(e => e.Snapshot.SourcePresentAt),
            wgcEvents:_eventDriven, wgcModern:ready.All(e => e.Source.Options.DirtyReportOnly && e.Source.Options.MinimumInterval));
        RecordComposition(capturePlan, required, opening, signatures); _lastCpuCompositionId = result.FrameId;
        return result;
    }

    private unsafe DesktopSnapshot? ComposeGpu(IntPtr launcher, PixelRegion required, PixelRegion wanted,
        string reason, DesktopSnapshot? opening, DesktopSnapshot? previous, List<CaptureTarget> targets,
        CapturePlan capturePlan, Func<bool> isCanceled, out string detail)
    {
        var plan = capturePlan.Entries;
        var prepared = new List<(Source Source, CaptureTarget Target, PixelRegion Bounds, PixelRegion Crop, List<PixelRegion> Parts)>();
        var errors = new List<string>();
        bool warming = false;
        Exception? sourceFailure = null;
        foreach (var entry in plan)
        {
            if (isCanceled()) { detail = "Obsolete WGC capture canceled between GPU source windows."; return null; }
            Source? source;
            PixelRegion bounds, crop;
            string status;
            try { source = PrepareSource(entry.Target, entry.Crop, out bounds, out crop, out _, out status); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                sourceFailure = ex;
                errors.Add($"0x{entry.Target.Hwnd.ToInt64():X}: {ex.Message}");
                RemoveSource(entry.Target.Hwnd);
                continue;
            }
            if (source == null)
            {
                errors.Add(status);
                if (_sources.TryGetValue(entry.Target.Hwnd, out var pending) && Environment.TickCount64 - pending.CreatedMs < 350)
                    warming = true;
                continue;
            }
            prepared.Add((source, entry.Target, bounds, crop, entry.Parts));
        }
        if (isCanceled()) { detail = "Obsolete WGC capture canceled after source initialization."; return null; }
        if (prepared.Count == 0 && sourceFailure != null && !warming)
            throw new InvalidOperationException("GPU-direct WGC source creation failed.", sourceFailure);
        if (prepared.Count == 0 || (warming && previous != null))
        { detail = "WGC transition: waiting for source frame. " + string.Join("; ", errors); return null; }

        var parts = prepared.Select(e => new CompositionPart(e.Target, e.Source.SessionId, e.Source.FrameVersion, e.Bounds, e.Crop)).ToArray();
        if (previous is { IsGpu: true, GpuTexture: not null } && previous.GpuDevice == _native!.NativePointer &&
            previous.GpuRevision == _revision && CompositionUnchanged(capturePlan, required, opening, parts))
        {
            if (isCanceled() || !targets.SequenceEqual(FindTargets(launcher, wanted)))
            { detail = "WGC unchanged composition invalidated by geometry/order."; return null; }
            Interlocked.Increment(ref _compositionHits);
            detail = $"WGC GPU-direct unchanged; {previous.SourceCount} window(s).";
            return previous;
        }

        int width = wanted.Right - wanted.Left, height = wanted.Bottom - wanted.Top;
        long poolGeneration = _poolGeneration;
        ID3D11Texture2D? output = RentCompositionTexture(width, height);
        var inputs = new ID3D11Texture2D?[prepared.Count];
        try
        {
            for (int i = 0; i < prepared.Count; i++)
            {
                inputs[i] = GetTexture(prepared[i].Source.Frame!.Surface);
                ValidateFrameTexture(inputs[i]!, prepared[i].Source.Size);
            }
            long plannedArea = prepared.Sum(e => e.Parts.Sum(part =>
            {
                var hit = RenderingPolicy.Intersect(e.Crop, part);
                return hit.IsEmpty ? 0L : (long)(hit.Right - hit.Left) * (hit.Bottom - hit.Top);
            }));
            long covered = 0; int count = 0; IntPtr first = IntPtr.Zero;
            using (var gpu = _gpuAccess.EnterWorker())
            {
            // Every pixel is overwritten by a source when coverage is complete.
            // Do not upload the pre-show CPU image in the hot path.
            bool fillGaps = plannedArea != (long)width * height;
            if (fillGaps)
            {
                using var view = _native!.CreateRenderTargetView(output);
                _context!.ClearRenderTargetView(view, new Color4(34f/255, 34f/255, 38f/255, 1f));
            }
            if (fillGaps && opening != null && !opening.IsGpu)
            {
                var part = RenderingPolicy.Intersect(wanted, opening.Bounds);
                if (!part.IsEmpty)
                {
                    int x = part.Left - wanted.Left, y = part.Top - wanted.Top;
                    int offset = checked((part.Top - opening.Bounds.Top) * opening.Stride + (part.Left - opening.Bounds.Left) * 4);
                    fixed (byte* pixels = opening.Pixels)
                        _context!.UpdateSubresource(output, 0, new Box(x, y, 0, x + part.Right - part.Left, y + part.Bottom - part.Top, 1),
                            (IntPtr)(pixels + offset), (uint)opening.Stride, 0);
                }
            }

            for (int i = 0; i < prepared.Count; i++)
            {
                var entry = prepared[i];
                var texture = inputs[i]!;
                bool painted = false;
                foreach (var part in entry.Parts)
                {
                    var rect = RenderingPolicy.Intersect(entry.Crop, part);
                    if (rect.IsEmpty) continue;
                    int x = rect.Left - entry.Bounds.Left, y = rect.Top - entry.Bounds.Top;
                    int dx = rect.Left - wanted.Left, dy = rect.Top - wanted.Top;
                    _context!.CopySubresourceRegion(output, 0, (uint)dx, (uint)dy, 0, texture, 0,
                        new Box(x, y, 0, x + rect.Right - rect.Left, y + rect.Bottom - rect.Top, 1));
                    CountCopy(rect.Right - rect.Left, rect.Bottom - rect.Top);
                    var inside = RenderingPolicy.Intersect(rect, required);
                    if (!inside.IsEmpty) covered += (long)(inside.Right - inside.Left) * (inside.Bottom - inside.Top);
                    painted = true;
                }
                if (painted) { count++; if (first == IntPtr.Zero) first = entry.Target.Hwnd; }
            }
            }
            if (count == 0 || covered == 0)
            { detail = "WGC GPU-direct has no visible coverage."; return null; }
            if (isCanceled()) { detail = "Obsolete WGC capture canceled before publishing GPU frame."; return null; }
            if (!targets.SequenceEqual(FindTargets(launcher, wanted)))
            { detail = "WGC transition: background geometry/order changed."; return null; }
            long requiredArea = (long)(required.Right - required.Left) * (required.Bottom - required.Top);
            bool partial = covered < requiredArea;
            detail = $"WGC GPU-direct {count}/{plan.Count} windows; {width}x{height}; live coverage {100.0 * covered / requiredArea:F0}%; {reason}." +
                (partial ? " Uncovered area uses opening snapshot or neutral tint." : "") +
                (errors.Count == 0 ? "" : " " + string.Join("; ", errors));
            RecordComposition(capturePlan, required, opening, parts); _revision++;
            var result = new DesktopSnapshot(wanted, Array.Empty<byte>(), reason, first, count, partial, output, _native!.NativePointer, _revision,
                texture => RecycleCompositionTexture(texture, poolGeneration), sourcePresentAt: prepared.Min(e => FrameQpc(e.Source.Frame!)), wgcEvents:_eventDriven,
                wgcModern:prepared.All(e => e.Source.Options.DirtyReportOnly && e.Source.Options.MinimumInterval));
            output = null; // ownership transfers to the dispatcher
            return result;
        }
        finally
        {
            foreach (var input in inputs) input?.Dispose();
            if (output != null) RecycleCompositionTexture(output, poolGeneration);
        }
    }

    private ID3D11Texture2D RentCompositionTexture(int width, int height)
    {
        lock (_poolGate)
        {
            for (int i = _recycled.Count - 1; i >= 0; i--)
            {
                var texture = _recycled[i];
                if (texture.Description.Width != (uint)width || texture.Description.Height != (uint)height) continue;
                _recycled.RemoveAt(i); return texture;
            }
        }
        return _native!.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
        });
    }

    // UI releases a snapshot only after its GPU copy was submitted, or when it
    // is discarded. All writes and reads are ordered on the same D3D11 context.
    private void RecycleCompositionTexture(ID3D11Texture2D texture, long generation)
    {
        lock (_poolGate)
        {
            if (generation == _poolGeneration)
            {
                long pixels = (long)texture.Description.Width * texture.Description.Height;
                if (pixels <= 4_000_000)
                {
                    while (_recycled.Count > 0 && (_recycled.Count >= 4 || pixels + _recycled.Sum(x => (long)x.Description.Width * x.Description.Height) > 4_000_000))
                    { var old = _recycled[0]; _recycled.RemoveAt(0); old.Dispose(); }
                    _recycled.Add(texture); return;
                }
            }
        }
        texture.Dispose();
    }

    private static void Blit(DesktopSnapshot snapshot, PixelRegion part, PixelRegion destination, byte[] output) =>
        RenderingPolicy.CopyBgraRegion(snapshot.Pixels, snapshot.Bounds, output, destination, part);

    private Source? PrepareSource(CaptureTarget target, PixelRegion wanted, out PixelRegion bounds, out PixelRegion crop, out bool changed, out string detail)
    {
        bounds = crop = default; changed = false;
        if (_sources.TryGetValue(target.Hwnd, out var existing) && (existing.IsClosed || existing.ProcessId != target.ProcessId))
            RemoveSource(target.Hwnd);
        if (!_sources.TryGetValue(target.Hwnd, out var source))
        {
            // Item size is validated before allocating the pool, including aggregate reservations.
            source = new Source(target.Hwnd, target.ProcessId, _device!, _arrivals, _modern, _fps, _eventDriven,
                reserve: size => ReserveSourcePixels(null, size.Width, size.Height, false)) { SessionId = ++_nextSourceSession };
            _sources.Add(target.Hwnd, source);
            _journal.Write("WGC", $"Session started hwnd=0x{target.Hwnd.ToInt64():X}; pid={target.ProcessId}; size={source.Size.Width}x{source.Size.Height}; direct={_directDevice}; {source.Options}");
        }
        // At most the pool capacity is drained. Retain one newest frame, never
        // wait on the UI or queue old frames during scrolling.
        source.LastUsedMs = Environment.TickCount64;
        if (source.CanDrain(_eventDriven)) for (int i = 0; i < 3; i++)
        {
            var next = source.Pool.TryGetNextFrame();
            if (next == null) break;
            var size = next.ContentSize;
            if (!RenderingPolicy.IsFrameSizeValid(size.Width, size.Height))
            { next.Dispose(); RemoveSource(target.Hwnd); detail = "Invalid WGC ContentSize; session discarded."; return null; }
            if (size.Width != source.Size.Width || size.Height != source.Size.Height)
            {
                next.Dispose(); source.Invalidate();
                ReserveSourcePixels(source, size.Width, size.Height, false);
                source.Staging?.Dispose(); source.Staging = null;
                source.Pool.Recreate(_device!, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, size);
                source.Size = size;
                _journal.Write("WGC", $"Frame pool resized hwnd=0x{target.Hwnd.ToInt64():X}; size={size.Width}x{size.Height}");
                detail = $"WGC resized pool to {size.Width}x{size.Height}.";
                return null;
            }
            source.Frame?.Dispose(); source.Frame = next; source.FrameVersion++; Interlocked.Increment(ref _frames); ObserveDirty(source, next); changed = true;
        }
        if (source.Frame == null)
        { detail = $"WGC first frame pending for 0x{target.Hwnd.ToInt64():X}."; return null; }
        var frameBounds = RenderingPolicy.ResolveFrameBounds(source.Size.Width, source.Size.Height, target.Visible, target.Window, target.Client);
        if (frameBounds is not { } resolved)
        { detail = $"WGC geometry mismatch: {source.Size.Width}x{source.Size.Height}; visible {target.Visible}; outer {target.Window}; client {target.Client}."; return null; }
        bounds = resolved;
        crop = RenderingPolicy.Intersect(RenderingPolicy.Intersect(bounds, target.Visible), wanted);
        if (crop.IsEmpty) { detail = "WGC region outside source."; return null; }
        detail = "WGC frame available.";
        return source;
    }

    private DesktopSnapshot? Capture(CaptureTarget target, PixelRegion wanted, string reason, out string detail)
    {
        var source = PrepareSource(target, wanted, out var bounds, out var crop, out bool changed, out detail);
        if (source == null) return null;
        if (!changed && source.Cached != null && source.CachedCrop == crop && source.CachedFrameBounds == bounds)
        { detail = "Cached unchanged window crop."; return source.Cached; }

        byte[] pixels;
        if (!source.SoftwareReadback)
        {
            try { pixels = ReadGpuCrop(source, crop, bounds); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Older WGC drivers may reject native surface interop. Retain
                // the previously working projected SoftwareBitmap path.
                source.SoftwareReadback = true;
                source.ReadbackFailure = $"0x{ex.HResult:X8}: {ex.Message}";
                source.Staging?.Dispose(); source.Staging = null;
                pixels = ReadSoftwareCrop(source, crop, bounds);
            }
        }
        else pixels = ReadSoftwareCrop(source, crop, bounds);
        // Black is valid captured content, including OS-redacted content. Do
        // not replace it with a different application's pixels.
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        source.CachedCrop = crop;
        source.CachedFrameBounds = bounds;
        source.Cached = new DesktopSnapshot(crop, pixels, reason, target.Hwnd, sourcePresentAt: FrameQpc(source.Frame!));
        detail = source.SoftwareReadback ? "WGC software readback." : "WGC GPU region readback.";
        return source.Cached;
    }

    private byte[] ReadGpuCrop(Source source, PixelRegion crop, PixelRegion bounds)
    {
        using var texture = GetTexture(source.Frame!.Surface);
        ValidateFrameTexture(texture, source.Size);
        int width = crop.Right - crop.Left, height = crop.Bottom - crop.Top;
        if (source.Staging == null || source.Staging.Description.Width != (uint)width || source.Staging.Description.Height != (uint)height)
        {
            source.Staging?.Dispose();
            source.Staging = _native!.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read
            });
        }
        int x = crop.Left - bounds.Left, y = crop.Top - bounds.Top;
        var box = new Box(x, y, 0, x + width, y + height, 1);
        // Software readback uses a private device; never serialize a blocking Map with the renderer.
        _context!.CopySubresourceRegion(source.Staging, 0, 0, 0, 0, texture, 0, box);
        CountCopy(width, height);
        var mapped = _context.Map(source.Staging, 0, MapMode.Read);
        var pixels = new byte[checked(width * height * 4)];
        try
        {
            int stride = width * 4;
            for (int row = 0; row < height; row++)
                Marshal.Copy(IntPtr.Add(mapped.DataPointer, checked(row * (int)mapped.RowPitch)), pixels, row * stride, stride);
        }
        finally { _context.Unmap(source.Staging, 0); }
        return pixels;
    }

    private static byte[] ReadSoftwareCrop(Source source, PixelRegion crop, PixelRegion bounds)
    {
        using var bitmap = SoftwareBitmap.CreateCopyFromSurfaceAsync(source.Frame!.Surface, BitmapAlphaMode.Ignore).AsTask().GetAwaiter().GetResult();
        if (bitmap.PixelWidth < source.Size.Width || bitmap.PixelHeight < source.Size.Height ||
            !RenderingPolicy.IsFrameSizeValid(bitmap.PixelWidth, bitmap.PixelHeight) ||
            bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
            throw new InvalidOperationException("Unexpected WGC software surface format or dimensions.");
        int stride = checked(bitmap.PixelWidth * 4);
        var buffer = new Windows.Storage.Streams.Buffer(checked((uint)(stride * bitmap.PixelHeight)));
        buffer.Length = buffer.Capacity;
        bitmap.CopyToBuffer(buffer);
        using var reader = DataReader.FromBuffer(buffer);
        var raw = new byte[checked(stride * bitmap.PixelHeight)];
        reader.ReadBytes(raw);
        var allocatedBounds = new PixelRegion(bounds.Left, bounds.Top, bounds.Left + bitmap.PixelWidth, bounds.Top + bitmap.PixelHeight);
        var output = new byte[checked((crop.Right - crop.Left) * (crop.Bottom - crop.Top) * 4)];
        RenderingPolicy.CopyBgraRegion(raw, allocatedBounds, output, crop, crop);
        return output;
    }

    private static void ValidateFrameTexture(ID3D11Texture2D texture, SizeInt32 size)
    {
        var d = texture.Description;
        if (d.Width < (uint)size.Width || d.Height < (uint)size.Height || d.Format != Format.B8G8R8A8_UNorm || d.ArraySize != 1 || d.SampleDescription.Count != 1)
            throw new InvalidOperationException("Unsupported WGC frame texture geometry or format.");
    }

    private static unsafe ID3D11Texture2D GetTexture(IDirect3DSurface surface)
    {
        Guid accessId = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
        Guid textureId = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
        IntPtr abi = MarshalInterface<IDirect3DSurface>.FromManaged(surface);
        IntPtr access = IntPtr.Zero, texture = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(abi, ref accessId, out access));
            var get = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)access)[3];
            Marshal.ThrowExceptionForHR(get(access, &textureId, &texture));
            var result = new ID3D11Texture2D(texture);
            texture = IntPtr.Zero; // Vortice owns the reference
            return result;
        }
        finally
        {
            if (texture != IntPtr.Zero) Marshal.Release(texture);
            if (access != IntPtr.Zero) Marshal.Release(access);
            Marshal.Release(abi);
        }
    }

    private void EnsureDevice(ID3D11Device? renderDevice)
    {
        IntPtr requested = renderDevice?.NativePointer ?? IntPtr.Zero;
        if (_device != null && _requestedDevice == requested) return;
        Close();
        _requestedDevice = requested;
        if (renderDevice != null)
        {
            try { OpenDevice(renderDevice); return; }
            catch (Exception ex)
            {
                Close(); _requestedDevice = requested;
                _directFailure = $"GPU-direct initialization failed: 0x{ex.HResult:X8}: {ex.Message}";
                _journal.Write("WGC", _directFailure);
            }
        }
        OpenDevice(null);
    }

    private unsafe void OpenDevice(ID3D11Device? renderDevice)
    {
        try
        {
            _directDevice = renderDevice != null;
            if (renderDevice != null)
                _native = renderDevice.QueryInterface<ID3D11Device>();
            else
                D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
                    new[] { FeatureLevel.Level_11_0, FeatureLevel.Level_10_1 }, out _native).CheckError();
            _context = _native!.ImmediateContext;
            // The renderer and capture worker share the immediate context only
            // when D3D11 multithread protection is enabled. Worker operations
            // are copies/clears, never changes to shader pipeline state.
            if (_directDevice)
            {
                using var gpu = _gpuAccess.EnterWorker();
                Guid iid = new("9B7E4E00-342C-4106-A19F-4F2704F689F0");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(_context.NativePointer, ref iid, out var mt));
                try
                {
                    var table = *(IntPtr**)mt;
                    var set = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)table[5];
                    var get = (delegate* unmanaged[Stdcall]<IntPtr, int>)table[6];
                    set(mt, 1);
                    if (get(mt) == 0) throw new InvalidOperationException("D3D11 multithread protection unavailable.");
                }
                finally { Marshal.Release(mt); }
            }
            using var dxgi = _native.QueryInterface<IDXGIDevice>();
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var ptr));
            try { _device = MarshalInterface<IDirect3DDevice>.FromAbi(ptr); }
            finally { Marshal.Release(ptr); }
        }
        catch { Close(); throw; }
    }

    private void RemoveSource(IntPtr hwnd)
    {
        if (_sources.Remove(hwnd, out var source))
        {
            _journal.Write("WGC", $"Session stopped hwnd=0x{hwnd.ToInt64():X}; frames={source.FrameVersion}; closed={source.IsClosed}");
            try { source.Dispose(); } catch (Exception ex) { _journal.Write("WGC", $"Session dispose failed: 0x{ex.HResult:X8}"); }
        }
    }

    internal void Close()
    {
        CloseMonitor();
        lock (_poolGate)
        {
            _poolGeneration++;
            foreach (var texture in _recycled) texture.Dispose();
            _recycled.Clear();
        }
        if (_sources.Count > 0 || _device != null)
            _journal.Write("WGC", $"Close capture device; sessions={_sources.Count}; direct={_directDevice}");
        foreach (var hwnd in _sources.Keys.ToArray()) RemoveSource(hwnd);
        try { (_device as IDisposable)?.Dispose(); } catch { }
        _device = null;
        _context?.Dispose(); _context = null;
        _native?.Dispose(); _native = null;
        _requestedDevice = IntPtr.Zero; _directDevice = false; _directFailure = "";
        _lastCompositionPlan = null; _lastCompositionParts = null; _lastCpuCompositionId = 0;
        _plan = null;
    }

    // IGraphicsCaptureItemInterop is IUnknown-based, not a projected WinRT
    // interface in the 19041 SDK. Use its documented ABI and release each ref.
    private static unsafe GraphicsCaptureItem CreateItem(IntPtr hwnd, bool monitor = false)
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
            var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtable[monitor ? 4 : 3];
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

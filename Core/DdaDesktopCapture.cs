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

// Owns duplication sessions for eligible unrotated outputs on the renderer's
// D3D11 adapter. Only used after the real launcher exclusion probe passes.
// All frame operations are serialized by BackgroundCaptureService.
internal sealed class DdaDesktopCapture
{
    private readonly DiagnosticJournal _journal;
    private readonly GpuAccessGate _gpuAccess;
    internal DdaDesktopCapture(DiagnosticJournal journal, GpuAccessGate gpuAccess) { _journal = journal; _gpuAccess = gpuAccess; }
    private sealed class OutputState : IDisposable
    {
        internal readonly PixelRegion Bounds;
        internal readonly IDXGIOutputDuplication Duplication;
        internal ID3D11Texture2D? Texture;
        internal long Revision;
        internal long LastUsedMs;
        internal long LastPresentQpc, LastPollMs;
        internal double SourceIntervalMs;
        internal int SampleSkipped;
        internal int LastWaitMs;
        internal int SampleFrames, SampleTimeouts, SampleRelevant;
        internal long SampleAccumulated, SampleCoalesced;
        internal readonly FrameIntervalStats Intervals = new();
        internal RawRect[] Dirty = new RawRect[64];
        internal OutduplMoveRect[] Moves = new OutduplMoveRect[64];
        internal OutputState(PixelRegion bounds, IDXGIOutputDuplication duplication)
        { Bounds = bounds; Duplication = duplication; }
        internal bool FrameHeld;
        internal void ReleaseHeldFrame(bool checkResult)
        {
            if (!FrameHeld) return;
            FrameHeld = false;
            var result = Duplication.ReleaseFrame();
            if (checkResult) result.CheckError();
        }
        public void Dispose()
        {
            try { ReleaseHeldFrame(checkResult: false); }
            finally
            {
                try { Texture?.Dispose(); }
                finally { Duplication.Dispose(); }
            }
        }
    }

    private readonly Dictionary<PixelRegion, OutputState> _outputs = new();
    private readonly Dictionary<PixelRegion, ID3D11Texture2D> _prepared = new();
    private readonly Dictionary<PixelRegion, int> _warmFrameAttempts = new();
    private long _warmFrames, _retainedAllocations, _compositionCacheHits;
    internal long WarmFrames => Interlocked.Read(ref _warmFrames);
    internal long RetainedAllocations => Interlocked.Read(ref _retainedAllocations);
    internal long CompositionCacheHits => Interlocked.Read(ref _compositionCacheHits);
    private PixelRegion[] _preparedTopology = Array.Empty<PixelRegion>();
    private IntPtr _preparedDevice;
    private long _warmAllocations, _warmHits;
    private string _stage = "idle";
    internal string Stage => Volatile.Read(ref _stage);
    internal long WarmAllocations => Interlocked.Read(ref _warmAllocations);
    internal long WarmHits => Interlocked.Read(ref _warmHits);
    private long _stageStarted = Stopwatch.GetTimestamp();
    private void StageIs(string stage)
    {
        long now = Stopwatch.GetTimestamp();
        double elapsed = Stopwatch.GetElapsedTime(_stageStarted, now).TotalMilliseconds;
        string previous = _stage;
        _stageStarted = now;
        Volatile.Write(ref _stage, stage);
        if (previous != "idle" && elapsed >= 50)
            _journal.Write("DDA-NATIVE-SLOW", $"{previous}={elapsed:F1}ms");
    }
    internal void DiscardPrepared() { ClearPrepared(); ClearPool(); }
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private long _revision, _outputRevision;
    private long _desktopFrames, _accumulatedFrames, _timeouts, _pointerOnly, _relevantFrames;
    private long _inputSampleAt = Stopwatch.GetTimestamp();
    private string _inputSample = "awaiting per-output sample";
    internal string InputSample => Volatile.Read(ref _inputSample);
    private readonly FrameIntervalStats _acquireTimes = new(), _copyTimes = new();
    private void SampleInputs()
    {
        double seconds = Stopwatch.GetElapsedTime(_inputSampleAt).TotalSeconds;
        if (seconds < 1) return;
        _inputSampleAt = Stopwatch.GetTimestamp();
        var rows = new List<string>(_outputs.Count);
        foreach (var o in _outputs.Values)
        {
            rows.Add($"{o.Bounds.Left},{o.Bounds.Top}: desktop={o.SampleFrames / seconds:F1}/s; relevant={o.SampleRelevant / seconds:F1}/s; accumulated={o.SampleAccumulated}; coalesced={o.SampleCoalesced}; timeout={o.SampleTimeouts}; padding skips={o.SampleSkipped}; wait={o.LastWaitMs}ms; source intervals {o.Intervals.Describe()}");
            o.SampleFrames = o.SampleTimeouts = o.SampleRelevant = o.SampleSkipped = 0; o.SampleAccumulated = o.SampleCoalesced = 0;
        }
        Volatile.Write(ref _inputSample, string.Join(" | ", rows) + $" | acquire CPU {_acquireTimes.Describe()}; copy submit CPU {_copyTimes.Describe()}");
    }
    internal long DesktopFrames => Interlocked.Read(ref _desktopFrames);
    internal long AccumulatedFrames => Interlocked.Read(ref _accumulatedFrames);
    internal long Timeouts => Interlocked.Read(ref _timeouts);
    internal long PointerOnly => Interlocked.Read(ref _pointerOnly);
    internal long RelevantFrames => Interlocked.Read(ref _relevantFrames);
    private PixelRegion _lastBounds, _lastPolledRequired, _lastPolledBounds;
    private long _lastComposedOutputRevision = -1;
    private PixelRegion _roiCandidate, _roiOutput, _roiBounds;
    private long _roiStableSince;
    private DesktopSnapshot? _roiPending;
    private bool _roiActive;
    private long _directRoiFrames;
    internal long DirectRoiFrames => Interlocked.Read(ref _directRoiFrames);
    private long _captureCopies, _captureBytes;
    internal (long Copies, long Bytes) CaptureWork => (Interlocked.Read(ref _captureCopies), Interlocked.Read(ref _captureBytes));
    private void CountCaptureCopy(long pixels)
    {
        Interlocked.Increment(ref _captureCopies);
        Interlocked.Add(ref _captureBytes, pixels * 4);
    }
    private sealed record CapturePlan(PixelRegion Required, PixelRegion Wanted, PixelRegion[] Verified, PixelRegion[] Physical,
        PixelRegion Bounds, bool Gap, PixelRegion[] Selected, long Pixels, int PrimaryIndex, bool SharedWindow);
    private CapturePlan? _plan;
    private CapturePlan GetCapturePlan(PixelRegion required, PixelRegion wanted, PixelRegion[] verified, PixelRegion[] physical)
    {
        if (_plan is { } cached && cached.Required == required && cached.Wanted == wanted &&
            cached.Verified.AsSpan().SequenceEqual(verified) && cached.Physical.AsSpan().SequenceEqual(physical)) return cached;
        if (!RenderingPolicy.CoversDdaRegion(required, verified, physical, out bool gap))
            throw new InvalidOperationException("Required desktop area is not covered by eligible DXGI outputs.");
        bool padded = RenderingPolicy.CoversDdaRegion(wanted, verified, physical, out bool paddingGap) && wanted.Contains(required);
        var bounds = padded ? wanted : required;
        gap = padded ? paddingGap : gap;
        var selected = verified.Distinct().Where(x => x.Intersects(bounds)).ToArray();
        long pixels = selected.Sum(x => (long)(x.Right - x.Left) * (x.Bottom - x.Top));
        if (selected.Length == 0 || selected.Length > 4 || selected.Any(x => !RenderingPolicy.IsFrameSizeValid(x.Right - x.Left, x.Bottom - x.Top)) ||
            pixels > 16_000_000 || !RenderingPolicy.IsFrameSizeValid(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top))
            throw new InvalidOperationException("DXGI composition exceeds capture memory budget.");
        return _plan = new(required, wanted, verified.ToArray(), physical.ToArray(), bounds, gap, selected, pixels,
            RenderingPolicy.PrimaryDdaOutput(required, selected), selected.Count(output => output.Intersects(required)) > 1);
    }

    private void LeaveDirectRoi()
    {
        _roiPending?.ReleaseGpu(); _roiPending = null;
        if (_roiActive && _outputs.Remove(_roiOutput, out var output))
            output.Dispose(); // The full output cache may be stale; acquire fresh pixels after reopening.
        _roiActive = false; _roiOutput = _roiBounds = default;
        _lastComposedOutputRevision = -1;
    }

    private DesktopSnapshot? CaptureDirectRoi(ID3D11Device device, OutputState output, PixelRegion bounds,
        int waitMs, long publishNotBefore, out string detail)
    {
        output.ReleaseHeldFrame(checkResult: true);
        StageIs("direct ROI acquire");
        long start = Stopwatch.GetTimestamp();
        output.LastPollMs = Environment.TickCount64; output.LastWaitMs = waitMs;
        var res = output.Duplication.AcquireNextFrame((uint)waitMs, out var info, out var resource);
        _acquireTimes.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        if (res == Vortice.DXGI.ResultCode.WaitTimeout)
        {
            Interlocked.Increment(ref _timeouts); output.SampleTimeouts++; resource?.Dispose();
        }
        else
        {
            if (!res.Success) { resource?.Dispose(); throw new InvalidOperationException($"DXGI ROI acquire failed: {res}"); }
            output.FrameHeld = true;
            bool retained = false;
            try
            {
                if (resource == null) throw new InvalidOperationException("DXGI returned no desktop resource.");
                if (info.LastPresentTime == 0) Interlocked.Increment(ref _pointerOnly);
                else
                {
                    Interlocked.Increment(ref _desktopFrames);
                    Interlocked.Add(ref _accumulatedFrames, info.AccumulatedFrames);
                    output.SampleFrames++; output.SampleAccumulated += info.AccumulatedFrames;
                    output.SampleCoalesced += Math.Max(0L, (long)info.AccumulatedFrames - 1);
                    long present = (long)info.LastPresentTime;
                    if (output.LastPresentQpc > 0 && present > output.LastPresentQpc)
                    {
                        double ms = Stopwatch.GetElapsedTime(output.LastPresentQpc, present).TotalMilliseconds;
                        output.Intervals.Add(ms);
                        if (ms >= 4 && ms <= 100) output.SourceIntervalMs = output.SourceIntervalMs <= 0 ? ms : .8 * output.SourceIntervalMs + .2 * ms;
                    }
                    output.LastPresentQpc = present;
                    if (RenderingPolicy.RoiMetadataCanSkip(info.AccumulatedFrames, output.Texture == null) &&
                        !MetadataMayAffectRoi(output, info.TotalMetadataBufferSize, bounds))
                    {
                        // A desktop update outside this crop does not make a new ROI frame.
                        retained = true;
                    }
                    else
                    {
                    using var access = _gpuAccess.EnterWorker();
                    StageIs("direct ROI copy");
                    long copyStart = Stopwatch.GetTimestamp();
                    using var frame = resource.QueryInterface<ID3D11Texture2D>();
                    if (frame.Description.Width != (uint)(output.Bounds.Right-output.Bounds.Left) ||
                        frame.Description.Height != (uint)(output.Bounds.Bottom-output.Bounds.Top) ||
                        frame.Description.Format != Format.B8G8R8A8_UNorm)
                        throw new InvalidOperationException("DXGI ROI output changed.");
                    int w = bounds.Right-bounds.Left, h = bounds.Bottom-bounds.Top;
                    int x = bounds.Left-output.Bounds.Left, y = bounds.Top-output.Bounds.Top;
                    long generation = _poolGeneration;
                    var texture = Rent(w,h);
                    bool transferred = false;
                    try
                    {
                        _context!.CopySubresourceRegion(texture,0,0,0,0,frame,0,new Box(x,y,0,x+w,y+h,1));
                        CountCaptureCopy((long)w * h);
                        var next = new DesktopSnapshot(bounds, Array.Empty<byte>(), "DXGI direct ROI", gpuTexture:texture,
                            gpuDevice:device.NativePointer, gpuRevision:++_revision, recycle:t=>Recycle(t,generation,w,h),
                            isDda:true, sourcePresentAt:present, isDirectRoi:true, isDdaModern:_modernRequired);
                        transferred = true;
                        _roiPending?.ReleaseGpu(); _roiPending = next;
                        output.Revision = ++_outputRevision;
                        // Do not retain full-output data that will no longer be updated.
                        output.Texture?.Dispose(); output.Texture = null;
                        Interlocked.Increment(ref _directRoiFrames);
                        Interlocked.Increment(ref _relevantFrames); output.SampleRelevant++;
                    }
                    finally { if (!transferred) Recycle(texture,generation,w,h); }
                    _copyTimes.Add(Stopwatch.GetElapsedTime(copyStart).TotalMilliseconds);
                    }
                }
                retained = true;
            }
            finally
            {
                try { resource?.Dispose(); }
                finally { if (!retained) output.ReleaseHeldFrame(checkResult:false); }
            }
        }
        if (_roiPending == null || publishNotBefore > Stopwatch.GetTimestamp())
        {
            LastCaptureUnchanged = true;
            detail = "DXGI direct ROI unchanged or publication paced.";
            return null;
        }
        var snapshot = _roiPending; _roiPending = null;
        _lastBounds = bounds; _lastComposedOutputRevision = output.Revision;
        detail = $"DXGI direct ROI; one source-to-snapshot copy; {bounds.Right-bounds.Left}x{bounds.Bottom-bounds.Top}.";
        return snapshot;
    }
    private readonly object _poolGate = new();
    private readonly SizedResourceCache<ID3D11Texture2D> _pool = new(6, 32_000_000);
    private long _poolGeneration;

    internal static PixelRegion[] GetCompatibleOutputs(ID3D11Device device)
    {
        using var dxgi = device.QueryInterface<IDXGIDevice>();
        using var adapter = dxgi.GetAdapter();
        var result = new List<PixelRegion>();
        for (uint i = 0; adapter.EnumOutputs(i, out var output).Success; i++)
        {
            using (output)
            {
                var desc = output.Description;
                var r = desc.DesktopCoordinates;
                var bounds = new PixelRegion(r.Left, r.Top, r.Right, r.Bottom);
                if ((int)desc.Rotation <= 1 && !bounds.IsEmpty) result.Add(bounds);
            }
        }
        return result.Distinct().ToArray();
    }

    private bool _modernRequired;
    private static IDXGIOutputDuplication OpenOutput(ID3D11Device device, PixelRegion required, out PixelRegion bounds, bool preferModern, out bool modern)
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
                bounds = candidate; modern = false;
                if (preferModern)
                {
                    try
                    {
                        using var output5 = output.QueryInterface<IDXGIOutput5>();
                        // BGRA8 is the sole supported optical input. DXGI performs
                        // any required conversion; no HDR fidelity is implied.
                        var duplication = output5.DuplicateOutput1(device, new[] { Format.B8G8R8A8_UNorm });
                        modern = true;
                        return duplication;
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { }
                }
                using var output1 = output.QueryInterface<IDXGIOutput1>();
                return output1.DuplicateOutput(device);
            }
        }
        throw new InvalidOperationException("No matching unrotated DXGI output on the renderer adapter.");
    }

    private void EnsureDevice(ID3D11Device device)
    {
        if (_device?.NativePointer == device.NativePointer) return;
        Close(preservePrepared: _preparedDevice == device.NativePointer);
        _device = device.QueryInterface<ID3D11Device>();
        _context = _device.ImmediateContext;
    }

    private void ClearPrepared()
    {
        foreach (var texture in _prepared.Values) texture.Dispose();
        _prepared.Clear(); _warmFrameAttempts.Clear(); _preparedTopology = Array.Empty<PixelRegion>(); _preparedDevice = IntPtr.Zero;
    }

    private void EnsurePreparedTopology(ID3D11Device device, PixelRegion[] physical)
    {
        if (_preparedDevice == device.NativePointer && _preparedTopology.SequenceEqual(physical)) return;
        ClearPrepared(); ClearPool(); _preparedDevice = device.NativePointer; _preparedTopology = physical.ToArray();
    }

    internal void PrepareNextOutput(ID3D11Device device, PixelRegion[] physical, PixelRegion[] eligible, PixelRegion required)
    {
        // The stream is active and the real HWND exclusion proof is current.
        // Never acquire pixels from ineligible outputs or while the stream is hidden.
        EnsurePreparedTopology(device, physical);
        foreach (var region in physical)
        {
            if (_roiActive && region == _roiOutput) continue;
            if (!RenderingPolicy.CanWarmDdaFrame(region, required, eligible,
                _warmFrameAttempts.GetValueOrDefault(region))) continue;
            if (_outputs.TryGetValue(region, out var output) && output.Texture != null) continue;
            if (!RenderingPolicy.CanPrepareOutput(region, _outputs.Keys.Concat(_prepared.Keys))) continue;
            _warmFrameAttempts[region] = _warmFrameAttempts.GetValueOrDefault(region) + 1;
            try
            {
                if (output == null)
                {
                    if (!_prepared.ContainsKey(region))
                    {
                        StageIs("warmup texture allocation");
                        _prepared.Add(region, device.CreateTexture2D(TextureDescription(region.Right - region.Left, region.Bottom - region.Top)));
                        Interlocked.Increment(ref _warmAllocations);
                    }
                    StageIs("warmup eligible duplication");
                    var duplicate = OpenOutput(device, region, out var actual, _modernRequired, out bool modern);
                    if (modern != _modernRequired) { duplicate.Dispose(); throw new InvalidOperationException("Warmup duplication API does not match exclusion proof."); }
                    if (actual != region) { duplicate.Dispose(); throw new InvalidOperationException("Warmup geometry changed."); }
                    output = new OutputState(region, duplicate) { LastUsedMs = Environment.TickCount64 };
                    _outputs.Add(region, output);
                }
                // AcquireNextFrame(0) is nonblocking by contract. A timeout is
                // retried on a later pass; no frame is published by warmup.
                if (UpdateOutput(output, region, out _) && output.Texture != null)
                {
                    output.ReleaseHeldFrame(checkResult: true);
                    Interlocked.Increment(ref _warmFrames);
                    _journal.Write("DDA-WARMUP", $"First frame ready; output={region}; eligible=True");
                }
            }
            catch (Exception ex)
            {
                if (_outputs.Remove(region, out var failed)) failed.Dispose();
                _warmFrameAttempts[region] = 3;
                _journal.Write("DDA-WARMUP", $"Skipped {region}: {ex.Message}");
            }
            finally { StageIs("idle"); }
            return;
        }
    }

    private ID3D11Texture2D TakeOutputTexture(PixelRegion region, int width, int height)
    {
        if (_prepared.Remove(region, out var texture)) { Interlocked.Increment(ref _warmHits); return texture; }
        return _device!.CreateTexture2D(TextureDescription(width, height));
    }

    private static Texture2DDescription TextureDescription(int width, int height) => new()
    {
        Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
        Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
        Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource
    };

    private static unsafe bool MetadataMayAffectRoi(OutputState output, uint metadataBytes, PixelRegion roi)
    {
        if (metadataBytes == 0 || metadataBytes > 1024 * 1024) return true;
        int maxMoves = (int)metadataBytes / sizeof(OutduplMoveRect) + 1;
        int maxDirty = (int)metadataBytes / sizeof(RawRect) + 1;
        if (output.Moves.Length < maxMoves) output.Moves = new OutduplMoveRect[maxMoves];
        if (output.Dirty.Length < maxDirty) output.Dirty = new RawRect[maxDirty];
        if (!output.Duplication.GetFrameMoveRects((uint)(output.Moves.Length * sizeof(OutduplMoveRect)), output.Moves, out uint moveBytes).Success ||
            !output.Duplication.GetFrameDirtyRects((uint)(output.Dirty.Length * sizeof(RawRect)), output.Dirty, out uint dirtyBytes).Success) return true;
        if (moveBytes % sizeof(OutduplMoveRect) != 0 || dirtyBytes % sizeof(RawRect) != 0) return true;
        int moves = (int)(moveBytes / sizeof(OutduplMoveRect)), dirty = (int)(dirtyBytes / sizeof(RawRect));
        if (moves > output.Moves.Length || dirty > output.Dirty.Length || moves + dirty == 0 || moves + dirty > 64) return true;
        var local = new PixelRegion(0,0,output.Bounds.Right-output.Bounds.Left,output.Bounds.Bottom-output.Bounds.Top);
        var interest = new PixelRegion(roi.Left-output.Bounds.Left,roi.Top-output.Bounds.Top,roi.Right-output.Bounds.Left,roi.Bottom-output.Bounds.Top);
        for (int i=0;i<moves+dirty;i++)
        {
            var rect = i < moves ? output.Moves[i].DestinationRect : output.Dirty[i-moves];
            var part = new PixelRegion(rect.Left,rect.Top,rect.Right,rect.Bottom);
            if (part.IsEmpty || !local.Contains(part) || part.Intersects(interest)) return true;
        }
        return false;
    }

    private static unsafe int ReadChangedRects(OutputState output, uint metadataBytes, Span<PixelRegion> changed)
    {
        if (metadataBytes == 0 || metadataBytes > 1024 * 1024) return 0;
        int maxMoves = (int)metadataBytes / sizeof(OutduplMoveRect) + 1;
        int maxDirty = (int)metadataBytes / sizeof(RawRect) + 1;
        if (output.Moves.Length < maxMoves) output.Moves = new OutduplMoveRect[maxMoves];
        if (output.Dirty.Length < maxDirty) output.Dirty = new RawRect[maxDirty];
        if (!output.Duplication.GetFrameMoveRects((uint)(output.Moves.Length * sizeof(OutduplMoveRect)), output.Moves, out uint moveBytes).Success ||
            !output.Duplication.GetFrameDirtyRects((uint)(output.Dirty.Length * sizeof(RawRect)), output.Dirty, out uint dirtyBytes).Success) return 0;
        if (moveBytes % sizeof(OutduplMoveRect) != 0 || dirtyBytes % sizeof(RawRect) != 0) return 0;
        int moves = (int)(moveBytes / sizeof(OutduplMoveRect)), dirty = (int)(dirtyBytes / sizeof(RawRect));
        if (moves > output.Moves.Length || dirty > output.Dirty.Length || moves + dirty > changed.Length || moves + dirty == 0) return 0;
        var local = new PixelRegion(0, 0, output.Bounds.Right - output.Bounds.Left, output.Bounds.Bottom - output.Bounds.Top);
        for (int i = 0; i < moves + dirty; i++)
        {
            var rect = i < moves ? output.Moves[i].DestinationRect : output.Dirty[i - moves];
            var part = new PixelRegion(rect.Left, rect.Top, rect.Right, rect.Bottom);
            if (part.IsEmpty || !local.Contains(part)) return 0;
            changed[i] = part;
        }
        return moves + dirty;
    }

    private bool CopyChangedRects(OutputState output, ID3D11Texture2D frame, ReadOnlySpan<PixelRegion> changed, PixelRegion interest, out bool relevant)
    {
        relevant = false;
        if (changed.IsEmpty) return false;
        // Copy final desktop pixels, not overlapping self-copies. Coalesce only
        // when a bounding copy adds little extra bandwidth; preserve full output
        // pixels for later window movement.
        PixelRegion merged = default; long covered = 0;
        foreach (var part in changed)
        {
            merged = RenderingPolicy.Union(merged, part);
            covered += (long)(part.Right - part.Left) * (part.Bottom - part.Top);
        }
        long bounding = (long)(merged.Right - merged.Left) * (merged.Bottom - merged.Top);
        if (RenderingPolicy.PreferMergedCopy(covered, bounding, changed.Length))
        {
            _context!.CopySubresourceRegion(output.Texture!, 0, (uint)merged.Left, (uint)merged.Top, 0, frame, 0,
                new Box(merged.Left, merged.Top, 0, merged.Right, merged.Bottom, 1));
            CountCaptureCopy(bounding);
            foreach (var part in changed) relevant |= interest.Intersects(new PixelRegion(part.Left + output.Bounds.Left, part.Top + output.Bounds.Top,
                part.Right + output.Bounds.Left, part.Bottom + output.Bounds.Top));
            return true;
        }
        foreach (var part in changed)
        {
            _context!.CopySubresourceRegion(output.Texture!, 0, (uint)part.Left, (uint)part.Top, 0, frame, 0,
                new Box(part.Left, part.Top, 0, part.Right, part.Bottom, 1));
            CountCaptureCopy((long)(part.Right - part.Left) * (part.Bottom - part.Top));
            relevant |= interest.Intersects(new PixelRegion(part.Left + output.Bounds.Left, part.Top + output.Bounds.Top,
                part.Right + output.Bounds.Left, part.Bottom + output.Bounds.Top));
        }
        return true;
    }

    private bool UpdateOutput(OutputState output, PixelRegion interest, out uint accumulated, int waitMs = 0)
    {
        accumulated = 0;
        StageIs("Release previous frame");
        output.ReleaseHeldFrame(checkResult: true);
        StageIs("AcquireNextFrame");
        long acquiredAt = Stopwatch.GetTimestamp();
        output.LastPollMs = Environment.TickCount64; output.LastWaitMs = waitMs;
        var res = output.Duplication.AcquireNextFrame((uint)waitMs, out var info, out var resource);
        _acquireTimes.Add(Stopwatch.GetElapsedTime(acquiredAt).TotalMilliseconds);
        if (res == Vortice.DXGI.ResultCode.WaitTimeout)
        { Interlocked.Increment(ref _timeouts); output.SampleTimeouts++; resource?.Dispose(); return output.Texture != null; }
        if (!res.Success) { resource?.Dispose(); throw new InvalidOperationException($"DXGI AcquireNextFrame failed: {res}"); }
        output.FrameHeld = true;
        bool copied = false;
        try
        {
            if (resource == null) throw new InvalidOperationException("DXGI returned no desktop resource.");
            if (info.LastPresentTime == 0)
            {
                Interlocked.Increment(ref _pointerOnly);
                if (output.Texture != null) { copied = true; return true; }
            }
            else
            {
                Interlocked.Increment(ref _desktopFrames);
                Interlocked.Add(ref _accumulatedFrames, info.AccumulatedFrames);
                output.SampleFrames++; output.SampleAccumulated += info.AccumulatedFrames;
                output.SampleCoalesced += Math.Max(0L, (long)info.AccumulatedFrames - 1);
                long present = (long)info.LastPresentTime;
                if (output.LastPresentQpc > 0 && present > output.LastPresentQpc)
                {
                    double intervalMs = Stopwatch.GetElapsedTime(output.LastPresentQpc, present).TotalMilliseconds;
                    output.Intervals.Add(intervalMs);
                    if (intervalMs >= 4 && intervalMs <= 100)
                        output.SourceIntervalMs = output.SourceIntervalMs <= 0 ? intervalMs : .8 * output.SourceIntervalMs + .2 * intervalMs;
                }
                if (present > 0) output.LastPresentQpc = present;
            }
            StageIs("frame metadata");
            Span<PixelRegion> changed = stackalloc PixelRegion[32];
            int changedCount = output.Texture != null ? ReadChangedRects(output, info.TotalMetadataBufferSize, changed) : 0;
            using var frame = resource.QueryInterface<ID3D11Texture2D>();
            int width = output.Bounds.Right - output.Bounds.Left, height = output.Bounds.Bottom - output.Bounds.Top;
            if (frame.Description.Width != (uint)width || frame.Description.Height != (uint)height ||
                frame.Description.Format != Format.B8G8R8A8_UNorm)
                throw new InvalidOperationException("Unexpected DXGI output texture geometry or format.");
            using var access = _gpuAccess.EnterWorker();
            StageIs("frame texture copy");
            long copyStarted = Stopwatch.GetTimestamp();
            bool relevant = true;
            bool partial = output.Texture != null && CopyChangedRects(output, frame, changed[..changedCount], interest, out relevant);
            if (!partial)
            {
                output.Texture ??= TakeOutputTexture(output.Bounds, width, height);
                _context!.CopySubresourceRegion(output.Texture, 0, 0, 0, 0, frame, 0, new Box(0, 0, 0, width, height, 1));
                CountCaptureCopy((long)width * height);
                relevant = true;
            }
            if (relevant)
            {
                output.Revision = ++_outputRevision;
                Interlocked.Increment(ref _relevantFrames); output.SampleRelevant++;
            }
            _copyTimes.Add(Stopwatch.GetElapsedTime(copyStarted).TotalMilliseconds);
            accumulated = info.AccumulatedFrames;
            copied = true;
            return true;
        }
        finally
        {
            // No acquired resource escapes this scope. The independently owned
            // output texture is used for composition after the duplication lease ends.
            try { resource?.Dispose(); }
            finally { if (!copied) output.ReleaseHeldFrame(checkResult: false); }
        }
    }

    internal DesktopSnapshot? TryCapture(ID3D11Device device, PixelRegion required, PixelRegion wanted,
        PixelRegion[] verifiedOutputs, PixelRegion[] physicalOutputs, DesktopSnapshot? previous, out string detail, out bool failed,
        bool skipUnchanged = false, int primaryWaitMs = 0, long publishNotBefore = 0, int targetFps = 60, bool adaptive = false, bool directRoi = false, bool modernRequired = false)
    {
        failed = false;
        LastCaptureUnchanged = false;
        detail = "DXGI frame pending.";
        try
        {
            if (_modernRequired != modernRequired) { Close(); _modernRequired = modernRequired; }
            StageIs("device and output selection");
            EnsureDevice(device);
            EnsurePreparedTopology(device, physicalOutputs);
            var plan = GetCapturePlan(required, wanted, verifiedOutputs, physicalOutputs);
            var bounds = plan.Bounds; bool gap = plan.Gap; var selected = plan.Selected;
            long now = Environment.TickCount64;
            bool roiEligible = directRoi && skipUnchanged && adaptive && !gap && selected.Length == 1 &&
                RenderingPolicy.CanDirectDdaRoi(selected[0], bounds);
            if (_roiCandidate != bounds) { _roiCandidate = bounds; _roiStableSince = now; }
            if (_roiActive && (!roiEligible || _roiOutput != selected[0] || _roiBounds != bounds || _lastComposedOutputRevision < 0))
            {
                LeaveDirectRoi(); _roiStableSince = now;
            }
            if (roiEligible && (_roiActive || (now - _roiStableSince >= 500 && _lastBounds == bounds &&
                _lastComposedOutputRevision >= 0 && _outputs.TryGetValue(selected[0], out var candidate) && candidate.Texture != null)))
            {
                _roiActive = true; _roiOutput = selected[0]; _roiBounds = bounds;
                var direct = _outputs[_roiOutput]; direct.LastUsedMs = now;
                int wait = RenderingPolicy.AdaptivePrimaryWait(primaryWaitMs,
                    direct.LastPresentQpc > 0 ? Stopwatch.GetElapsedTime(direct.LastPresentQpc).TotalMilliseconds : double.NaN,
                    direct.SourceIntervalMs, false);
                return CaptureDirectRoi(device, direct, bounds, wait, publishNotBefore, out detail);
            }
            long activePixels = plan.Pixels;
            int retained = selected.Length;
            if (_outputs.Count > selected.Length || selected.Any(x => !_outputs.ContainsKey(x)))
            foreach (var old in _outputs.Keys.Where(x => !selected.Contains(x)).OrderByDescending(x => _outputs[x].LastUsedMs).ToArray())
            {
                long pixels = (long)(old.Right - old.Left) * (old.Bottom - old.Top);
                if (verifiedOutputs.Contains(old) && retained < 4 && activePixels + pixels <= 16_000_000)
                { _outputs[old].ReleaseHeldFrame(checkResult: true); retained++; activePixels += pixels; continue; }
                _outputs[old].Dispose(); _outputs.Remove(old); _warmFrameAttempts.Remove(old);
                _journal.Write("DDA-CAPTURE", $"Close unused output {old}");
            }
            if (_prepared.Count != 0)
            {
                var reserved = selected.Concat(_outputs.Keys).Distinct().ToList();
                foreach (var warm in _prepared.Keys.ToArray())
                {
                    if (RenderingPolicy.CanPrepareOutput(warm, reserved)) { reserved.Add(warm); continue; }
                    _prepared[warm].Dispose(); _prepared.Remove(warm); _warmFrameAttempts.Remove(warm);
                }
            }
            bool ready = true;
            uint accumulated = 0;
            int primaryIndex = plan.PrimaryIndex;
            bool sharedWindow = plan.SharedWindow;
            // Wait only on the output covering most of the window. Neighbours are
            // polled without waiting, so several timeouts never accumulate.
            for (int step = 0; step < selected.Length; step++)
            {
                int index = primaryIndex < 0 ? step : step == 0 ? primaryIndex : step <= primaryIndex ? step - 1 : step;
                var region = selected[index];
                if (!_outputs.TryGetValue(region, out var output))
                {
                    StageIs("DuplicateOutput");
                    var duplicate = OpenOutput(_device!, region, out var actual, _modernRequired, out bool modern);
                    if (modern != _modernRequired) { duplicate.Dispose(); throw new InvalidOperationException("Duplication API does not match exclusion proof; safe fallback required."); }
                    if (actual != region) { duplicate.Dispose(); throw new InvalidOperationException("DXGI output geometry changed."); }
                    output = new OutputState(region, duplicate); _outputs.Add(region, output);
                    _journal.Write("DDA-CAPTURE", $"Duplication opened; output={region}; required={required}");
                }
                output.LastUsedMs = now;
                bool primary = index == primaryIndex;
                if (adaptive && !primary && !RenderingPolicy.SecondaryPollDue(region, required, _lastPolledRequired,
                    bounds, _lastPolledBounds, output.Texture != null, now - output.LastPollMs, targetFps))
                { output.SampleSkipped++; continue; }
                int wait = primary ? RenderingPolicy.AdaptivePrimaryWait(primaryWaitMs,
                    output.LastPresentQpc > 0 ? Stopwatch.GetElapsedTime(output.LastPresentQpc).TotalMilliseconds : double.NaN,
                    output.SourceIntervalMs, sharedWindow) : 0;
                ready &= UpdateOutput(output, bounds, out uint frames, wait);
                accumulated += frames;
            }
            _lastPolledRequired = required; _lastPolledBounds = bounds;
            if (!ready) return null;
            long selectedRevision = selected.Max(x => _outputs[x].Revision);
            if (_lastBounds == bounds && _lastComposedOutputRevision == selectedRevision &&
                (skipUnchanged || (previous is { IsDda: true, GpuTexture: not null } &&
                previous.GpuDevice == device.NativePointer && previous.GpuRevision == _revision)))
            {
                detail = $"DXGI experimental GPU-direct unchanged; {selected.Length} output(s).";
                LastCaptureUnchanged = true;
                return skipUnchanged ? null : previous;
            }
            if (publishNotBefore > Stopwatch.GetTimestamp() && _lastBounds == bounds && _lastComposedOutputRevision >= 0)
            {
                // Keep the new output revision pending; the next allowed poll can
                // compose it even if no additional desktop update arrives.
                LastCaptureUnchanged = true;
                detail = "DXGI publication paced; newest desktop revision retained.";
                return null;
            }
            using var compositionAccess = _gpuAccess.EnterWorker();
            StageIs("compose snapshot texture");
            int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
            long generation = _poolGeneration;
            var texture = Rent(width, height);
            bool published = false;
            try
            {
                if (gap)
                {
                    using var view = _device!.CreateRenderTargetView(texture);
                    _context!.ClearRenderTargetView(view, new Color4(34f/255, 34f/255, 38f/255, 1f));
                }
                foreach (var region in selected)
                {
                    var part = RenderingPolicy.Intersect(bounds, region);
                    int x = part.Left - region.Left, y = part.Top - region.Top;
                    _context!.CopySubresourceRegion(texture, 0, (uint)(part.Left - bounds.Left), (uint)(part.Top - bounds.Top), 0,
                        _outputs[region].Texture!, 0, new Box(x, y, 0, x + part.Right - part.Left, y + part.Bottom - part.Top, 1));
                    CountCaptureCopy((long)(part.Right - part.Left) * (part.Bottom - part.Top));
                }
                _revision++; _lastBounds = bounds; _lastComposedOutputRevision = selectedRevision;
                detail = $"DXGI experimental GPU-direct; {selected.Length} output(s); {width}x{height}; accumulated frames {accumulated}; desktop gap fill={gap}.";
                var snapshot = new DesktopSnapshot(bounds, Array.Empty<byte>(), "DXGI desktop", gpuTexture: texture,
                    gpuDevice: device.NativePointer, gpuRevision: _revision, recycle: t => Recycle(t, generation, width, height), isDda: true,
                    sourcePresentAt: primaryIndex >= 0 ? _outputs[selected[primaryIndex]].LastPresentQpc : 0, isDdaModern:_modernRequired);
                published = true;
                return snapshot;
            }
            finally { if (!published) Recycle(texture, generation, width, height); }
        }
        catch (Exception ex)
        {
            failed = true;
            detail = $"DXGI capture unavailable: {ex.Message} (0x{ex.HResult:X8}).";
            _journal.Write("DDA-CAPTURE", detail);
            Close();
            return null;
        }
        finally { StageIs("idle"); SampleInputs(); }
    }

    internal void InvalidateComposition() => _lastComposedOutputRevision = -1;
    internal bool LastCaptureUnchanged { get; private set; }

    private ID3D11Texture2D Rent(int width, int height)
    {
        lock (_poolGate)
        {
            if (_pool.Take(width, height) is { } cached) { Interlocked.Increment(ref _compositionCacheHits); return cached; }
        }
        var desc = TextureDescription(width, height);
        desc.BindFlags |= BindFlags.RenderTarget;
        return _device!.CreateTexture2D(desc);
    }

    private void Recycle(ID3D11Texture2D texture, long generation, int width, int height)
    {
        lock (_poolGate)
        {
            if (generation == _poolGeneration) { _pool.Store(width, height, texture, (long)width*height*4); return; }
        }
        texture.Dispose();
    }

    private void ClearPool()
    {
        lock (_poolGate)
        {
            _poolGeneration++;
            _pool.Dispose();
        }
    }

    internal void Close(bool preservePrepared = false)
    {
        StageIs("close duplication");
        _inputSampleAt = Stopwatch.GetTimestamp();
        LeaveDirectRoi();
        _roiCandidate = default; _roiStableSince = 0;
        _lastPolledRequired = _lastPolledBounds = default;
        _acquireTimes.Take(); _copyTimes.Take();
        Volatile.Write(ref _inputSample, "awaiting per-output sample");
        // Preserve allocations, not captured-frame validity. The next session
        // has no OutputState.Texture until a fresh frame has been copied.
        if (RenderingPolicy.CanRetainDdaAllocations(preservePrepared, _device?.NativePointer ?? IntPtr.Zero, _preparedDevice))
        {
            foreach (var output in _outputs.Values)
            {
                if (output.Texture == null || _prepared.ContainsKey(output.Bounds) ||
                    !RenderingPolicy.CanPrepareOutput(output.Bounds, _prepared.Keys)) continue;
                _prepared.Add(output.Bounds, output.Texture);
                output.Texture = null;
                Interlocked.Increment(ref _retainedAllocations);
            }
        }
        else if (!preservePrepared || _device != null)
        {
            ClearPrepared();
            ClearPool();
        }
        _warmFrameAttempts.Clear();
        if (_device == null && _outputs.Count == 0) { StageIs("idle"); return; }
        _journal.Write("DDA-CAPTURE", $"Close duplication; outputs={_outputs.Count}; retained allocations={_prepared.Count}; revision={_revision}");
        foreach (var output in _outputs.Values) output.Dispose();
        _outputs.Clear(); InvalidateComposition();
        _context?.Dispose(); _context = null;
        _device?.Dispose(); _device = null;
        StageIs("idle");
    }

    // The diagnostic uses a separate device on the same adapter. Its staging
    // readback never maps the renderer's immediate context.
    internal static (uint A, uint B, int Samples, bool Matched, bool Modern) ReadMarkerPair(
        ID3D11Device renderer, int ax, int ay, int bx, int by, uint expectedA, uint expectedB, bool exclusionPhase, CancellationToken cancellationToken, bool preferModern = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var dxgi = renderer.QueryInterface<IDXGIDevice>();
        using var adapter = dxgi.GetAdapter();
        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport,
            new[] { FeatureLevel.Level_11_0, FeatureLevel.Level_10_1 }, out var native).CheckError();
        using var device = native!;
        cancellationToken.ThrowIfCancellationRequested();
        var required = new PixelRegion(Math.Min(ax, bx), Math.Min(ay, by), Math.Max(ax, bx) + 1, Math.Max(ay, by) + 1);
        using var duplication = OpenOutput(device, required, out var bounds, preferModern, out bool modern);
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
                    return (a, b, samples, true, modern);
            }
            finally { resource?.Dispose(); duplication.ReleaseFrame().CheckError(); }
        }
        return (a, b, samples, false, modern);
    }
}

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal readonly record struct PixelRegion(int Left, int Top, int Right, int Bottom)
{
    public bool IsEmpty => Right <= Left || Bottom <= Top;
    public bool Contains(PixelRegion other) => !other.IsEmpty && !IsEmpty &&
        other.Left >= Left && other.Top >= Top && other.Right <= Right && other.Bottom <= Bottom;
    public bool Intersects(PixelRegion other) => !IsEmpty && !other.IsEmpty &&
        Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom;
}

// Schedule against the compositor clock, not the duration of a preceding GPU
// pass. Keep fractional frame intervals instead of rounding 60 Hz down to 30.
internal sealed class CompositionFramePacer
{
    private double _nextMs = double.NaN, _lastMs = double.NaN;
    private int _fps = -1;

    internal void Reset() { _nextMs = _lastMs = double.NaN; _fps = -1; }

    internal bool ShouldPresent(double timeMs, int fps, bool requested)
    {
        if (timeMs == _lastMs) return false;
        if (fps != _fps || timeMs < _lastMs)
        {
            _nextMs = double.NaN;
            _fps = fps;
        }
        _lastMs = timeMs;
        if (fps <= 0) return requested;
        double interval = 1000.0 / fps;
        if (double.IsNaN(_nextMs)) _nextMs = timeMs;
        // A compositor timestamp slightly early relative to the fractional
        // deadline still represents the same refresh opportunity.
        double tolerance = Math.Min(1.5, interval * 0.1);
        if (timeMs + tolerance < _nextMs) return false;
        _nextMs += interval * Math.Max(1, Math.Floor((timeMs - _nextMs + tolerance) / interval) + 1);
        return true;
    }
}

internal enum DdaProbeOutcome { Passed, Interrupted, Inconclusive, Rejected }

// UI-thread retry policy: movement is not a hardware failure. Debounce the
// physical bounds and bound retries of genuine inconclusive probe results.
internal sealed class DdaProbeRetry
{
    internal const double SettleMs = 250;
    internal const int DdaProbePhaseDelayMs = 140;
    internal const int MaximumFailures = 3;
    private double _stableAt = double.PositiveInfinity, _retryAt;
    internal int Failures { get; private set; }
    internal bool Exhausted { get; private set; }

    internal void Reset(double now)
    {
        Failures = 0; Exhausted = false; _retryAt = now;
        GeometryChanged(now);
    }

    internal void GeometryChanged(double now) => _stableAt = now + SettleMs;
    internal double WaitMs(double now) => Math.Max(0, Math.Max(_stableAt, _retryAt) - now);
    internal bool Ready(double now) => !Exhausted && WaitMs(now) == 0;

    internal void Complete(DdaProbeOutcome outcome, double now)
    {
        switch (outcome)
        {
            case DdaProbeOutcome.Passed:
                Failures = 0; Exhausted = false; _retryAt = now;
                break;
            case DdaProbeOutcome.Interrupted:
                GeometryChanged(now);
                break;
            case DdaProbeOutcome.Inconclusive:
                Failures++;
                Exhausted = Failures >= MaximumFailures;
                _retryAt = now + 750 * (1 << Math.Min(Failures - 1, 2));
                break;
            case DdaProbeOutcome.Rejected:
                Exhausted = true;
                break;
        }
    }
}

internal static class RenderingPolicy
{
    internal static bool CanCapture(bool affinityAccepted, bool layeredGdiVerified, bool insideVerifiedMonitor) =>
        affinityAccepted || (layeredGdiVerified && insideVerifiedMonitor);

    // External snapshots already use the default D3D11/D3D9 adapter pair.
    // Moving to a different output does not change that device selection.
    internal static bool CanReuseSnapshotDevice(bool initialized, bool failed, bool defaultAdapter, bool previousSnapshotMode, bool nextSnapshotMode) =>
        initialized && !failed && defaultAdapter && previousSnapshotMode && nextSnapshotMode;

    internal static bool CoversRegion(PixelRegion required, IEnumerable<PixelRegion> outputs)
    {
        if (required.IsEmpty) return false;
        var remaining = new List<PixelRegion> { required };
        foreach (var output in outputs)
        {
            remaining = remaining.SelectMany(piece => Subtract(piece, output)).ToList();
            if (remaining.Count == 0) return true;
            if (remaining.Count > 64) return false;
        }
        return false;
    }

    // A window can extend past the physical desktop or into a gap between
    // displays. Only those non-display pixels may be synthesized. Every
    // intersecting physical display must be eligible for capture.
    internal static bool CoversDdaRegion(PixelRegion required, IEnumerable<PixelRegion> verified,
        IReadOnlyList<PixelRegion> physical, out bool hasGap)
    {
        hasGap = false;
        if (required.IsEmpty) return false;
        var eligible = verified.Distinct().Where(output => output.Intersects(required)).ToArray();
        if (eligible.Length == 0) return false;
        if (physical.Any(output => output.Intersects(required) && !eligible.Contains(output))) return false;
        if (CoversRegion(required, eligible)) return true;
        if (physical.Count == 0 || !physical.Any(output => output.Intersects(required))) return false;
        hasGap = true;
        return true;
    }

    internal static PixelRegion[] SelectDdaOutputs(IEnumerable<PixelRegion> actualVerified,
        IReadOnlyList<PixelRegion> compatible, IReadOnlyList<PixelRegion> physical, bool trialEnabled, bool proofCurrent)
    {
        if (!proofCurrent) return Array.Empty<PixelRegion>();
        var actual = actualVerified.Where(output => physical.Contains(output)).Distinct().ToArray();
        if (actual.Length == 0 || !trialEnabled) return actual;
        return actual.Concat(compatible.Where(output => physical.Contains(output))).Distinct().ToArray();
    }

    internal const double GeometryWatchdogMs = 100;
    internal static bool NeedsGeometrySample(bool invalidated, bool valid, bool animating, double ageMs) =>
        invalidated || !valid || animating || ageMs < 0 || ageMs >= GeometryWatchdogMs;

    internal static PixelRegion StableDdaRegion(PixelRegion required, PixelRegion display, PixelRegion previous,
        IReadOnlyList<PixelRegion> verified, IReadOnlyList<PixelRegion> physical, int motionX = 0, int motionY = 0)
    {
        const int guard = 64, padding = 256, tile = 64;
        // A bounded crop may extend into a verified adjacent output before the
        // window crosses it. Prefer that envelope only if every pixel is safe.
        var localLimit = Union(display, required);
        var envelope = verified.Aggregate(localLimit, Union);
        PixelRegion Crop(int pad, PixelRegion limit) => ClipCapture(required.Left, required.Top,
            required.Right - required.Left, required.Bottom - required.Top, pad, limit);
        bool FitsBudget(PixelRegion region)
        {
            var selected = verified.Distinct().Where(output => output.Intersects(region)).ToArray();
            return selected.Length <= 4 && selected.Sum(output => (long)(output.Right - output.Left) * (output.Bottom - output.Top)) <= 16_000_000 &&
                IsFrameSizeValid(region.Right - region.Left, region.Bottom - region.Top);
        }
        var expandedGuard = Crop(guard, envelope);
        var inner = FitsBudget(expandedGuard) && CoversDdaRegion(expandedGuard, verified, physical, out _) ? expandedGuard : Crop(guard, localLimit);
        if (previous.Contains(required) && previous.Contains(inner) && FitsBudget(previous) && CoversDdaRegion(previous, verified, physical, out _)) return previous;
        var expanded = Crop(padding, envelope);
        var predicted = PredictDdaCrop(expanded, envelope, motionX, motionY);
        if (FitsBudget(predicted) && CoversDdaRegion(predicted, verified, physical, out _)) expanded = predicted;
        bool crossOutput = FitsBudget(expanded) &&
            CoversDdaRegion(expanded, verified, physical, out _);
        var limit = crossOutput ? envelope : localLimit;
        var padded = crossOutput ? expanded : Crop(padding, localLimit);
        int Down(int x) => (int)Math.Floor(x / (double)tile) * tile;
        int Up(int x) => (int)Math.Ceiling(x / (double)tile) * tile;
        var aligned = Intersect(limit, new PixelRegion(Down(padded.Left), Down(padded.Top), Up(padded.Right), Up(padded.Bottom)));
        if (aligned.Contains(required) && FitsBudget(aligned) &&
            CoversDdaRegion(aligned, verified, physical, out _)) return aligned;
        if (padded.Contains(required) && FitsBudget(padded) && CoversDdaRegion(padded, verified, physical, out _)) return padded;
        return required;
    }

    internal static PixelRegion PredictDdaCrop(PixelRegion baseline, PixelRegion limit, int dx, int dy)
    {
        // Up to 512 extra pixels in the direction of the last movement, not
        // a larger texture on every small adjustment or stationary frame.
        int x = (int)Math.Clamp((long)dx * 2, -512, 512), y = (int)Math.Clamp((long)dy * 2, -512, 512);
        return Intersect(limit, new PixelRegion(baseline.Left + Math.Min(0, x), baseline.Top + Math.Min(0, y),
            baseline.Right + Math.Max(0, x), baseline.Bottom + Math.Max(0, y)));
    }

    internal const double DdaStallWarningMs = 250, DdaRecoveryMs = 500;
    internal static bool ShouldRecoverDda(bool hadFrame, bool failed, double elapsedMs, int recoveries) =>
        recoveries == 0 && (elapsedMs >= DdaRecoveryMs || (hadFrame && failed));
    internal static bool CanPrepareOutput(PixelRegion candidate, IEnumerable<PixelRegion> reserved)
    {
        if (candidate.IsEmpty || !IsFrameSizeValid(candidate.Right - candidate.Left, candidate.Bottom - candidate.Top)) return false;
        var outputs = reserved.Append(candidate).Distinct().ToArray();
        return outputs.Length <= 4 && outputs.Sum(x => (long)(x.Right - x.Left) * (x.Bottom - x.Top)) <= 16_000_000;
    }

    internal static double DdaRetryDeadline(double nominal, double now, double interval, double sinceProducedMs, bool regularPoll, bool singlePoll = false) =>
        regularPoll && !singlePoll ? NextEmptyDdaPoll(nominal, now, interval, sinceProducedMs) : double.PositiveInfinity;

    internal static int BlurTargetSize(int size, float radius) =>
        radius >= 8f ? Math.Max(1, (size + 1) / 2) : size;

    internal static bool SupportsCaptureExclusion(int build) => build >= 19041;
    internal static bool SupportsDdaExclusion(int build) => build >= 16299;

    // A positive control followed by an absent marker permits the experimental
    // capture trial. Black may be real background or OS masking; the probe
    // cannot distinguish those cases, so actual visual validation is required.
    internal static bool DdaMarkerExcluded(uint baseline, uint excluded, uint expected) =>
        MatchesColor(baseline, expected) && !MatchesColor(excluded, expected);

    internal static bool DdaProbeSampleMatches(uint a, uint b, uint expectedA, uint expectedB, bool exclusionPhase) =>
        exclusionPhase ? !MatchesColor(a, expectedA) && !MatchesColor(b, expectedB) :
            MatchesColor(a, expectedA) && MatchesColor(b, expectedB);

    internal const int DdaProbeMaxFrames = 12;
    internal const int DdaProbeTimeoutMs = 1200;

    internal static bool SupportsSystemBackdrop(int build, bool layered) => build >= 22621 && !layered;
    internal static bool SupportsLegacyAcrylic(int build) => build >= 17134;

    internal static bool MatchesColor(uint color, uint expected, int tolerance = 8)
    {
        for (int shift = 0; shift < 24; shift += 8)
            if (Math.Abs((int)((color >> shift) & 255) - (int)((expected >> shift) & 255)) > tolerance) return false;
        return true;
    }

    internal static bool ProbeMarkerMatches(uint inclusive, uint exclusive, uint expected) =>
        MatchesColor(inclusive, expected) && !MatchesColor(exclusive, expected);

    internal static bool CanUseSnapshot(PixelRegion snapshot, PixelRegion window, double ageSeconds, double maxAgeSeconds) =>
        ageSeconds >= 0 && ageSeconds <= maxAgeSeconds && snapshot.Contains(window);

    internal const double PreShowMaxAgeSeconds = 0.75;
    internal const double SnapshotMoveDebounceMs = 16;
    internal const double SourceKeepAliveMs = 750;
    internal const double TransitionHoldMs = 750;
    internal const int MaximumBackgroundFps = 60;
    internal const double DdaPreferenceMs = 2000;

    // Retry an empty nonblocking acquisition half a frame later while the
    // desktop is active. Successful acquisitions keep the requested cadence;
    // stationary desktops do not incur the additional polling.
    internal static double NextEmptyDdaPoll(double next, double now, double interval, double sinceProducedMs) =>
        interval <= 1000.0 / 60 + 0.01 && sinceProducedMs >= 0 && sinceProducedMs < 250
            ? Math.Min(next, now + interval / 2) : next;
    internal const int SnapshotPaddingPx = 128;
    internal const int WindowCaptureFirstFrameTimeoutMs = 500;
    internal const double SnapshotAutoIntervalMs = 1000.0 / MaximumBackgroundFps;
    internal const int MaximumCaptureWindows = 4;
    internal static double BackgroundCaptureInterval(int fps, int failures) =>
        Math.Max(1000.0 / Math.Clamp(fps, 1, MaximumBackgroundFps), failures > 0 ? Math.Min(500, SnapshotAutoIntervalMs * (1 << Math.Min(failures, 4))) : 0);

    // Non-overlapping rectangles remaining after the front window claims its pixels.
    internal static IEnumerable<PixelRegion> Subtract(PixelRegion area, PixelRegion cover)
    {
        var hit = Intersect(area, cover);
        if (hit.IsEmpty) { if (!area.IsEmpty) yield return area; yield break; }
        var pieces = new[] {
            new PixelRegion(area.Left, area.Top, area.Right, hit.Top),
            new PixelRegion(area.Left, hit.Bottom, area.Right, area.Bottom),
            new PixelRegion(area.Left, hit.Top, hit.Left, hit.Bottom),
            new PixelRegion(hit.Right, hit.Top, area.Right, hit.Bottom)
        };
        foreach (var piece in pieces) if (!piece.IsEmpty) yield return piece;
    }

    internal static void CopyBgraRegion(byte[] source, PixelRegion sourceBounds, byte[] destination, PixelRegion destinationBounds, PixelRegion part)
    {
        if (!sourceBounds.Contains(part) || !destinationBounds.Contains(part)) throw new ArgumentOutOfRangeException(nameof(part));
        int bytes = checked((part.Right - part.Left) * 4);
        int sourceStride = checked((sourceBounds.Right - sourceBounds.Left) * 4);
        int destStride = checked((destinationBounds.Right - destinationBounds.Left) * 4);
        int sourceOffset = checked((part.Top - sourceBounds.Top) * sourceStride + (part.Left - sourceBounds.Left) * 4);
        int destOffset = checked((part.Top - destinationBounds.Top) * destStride + (part.Left - destinationBounds.Left) * 4);
        for (int y = 0; y < part.Bottom - part.Top; y++)
            source.AsSpan(sourceOffset + y * sourceStride, bytes).CopyTo(destination.AsSpan(destOffset + y * destStride, bytes));
    }

    internal static PixelRegion Union(PixelRegion a, PixelRegion b) => a.IsEmpty ? b : b.IsEmpty ? a :
        new(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));

    internal static bool ShouldRefreshSnapshot(bool liveCapture, bool visible, bool pending, double dueMs,
        bool automatic, int fps, double lastAttemptMs, double nowMs, int failures = 0) =>
        !liveCapture && visible && (pending ? nowMs >= dueMs : automatic && fps > 0 && nowMs - lastAttemptMs >= BackgroundCaptureInterval(fps, failures) - 0.5);

    internal static int PresentationWaitMs(int consecutiveDeferrals, bool dda = false) =>
        dda && consecutiveDeferrals >= 3 ? 1 : 0;

    internal static double NextCaptureDeadline(double previous, double now, double interval) =>
        previous + interval * Math.Max(1, Math.Floor((now - previous) / interval) + 1);

    // Adjust the next absolute deadline toward the next presentation pulse,
    // with a bounded correction. Never create a burst to catch up missed ticks.
    internal static double AlignCaptureDeadline(double nominal, double now, double sincePulseMs, double interval, double leadMs)
    {
        if (!double.IsFinite(sincePulseMs) || sincePulseMs < 0 || sincePulseMs > 2*interval ||
            !double.IsFinite(interval) || interval <= 0 || !double.IsFinite(leadMs)) return nominal;
        double lead = Math.Clamp(leadMs, Math.Min(.5, interval*.4), Math.Min(4, interval*.4));
        double phase = now - sincePulseMs - lead;
        double target = phase + Math.Round((nominal-phase)/interval)*interval;
        double adjustment = Math.Clamp(target-nominal, -1.5, 1.5);
        return Math.Max(now, nominal + adjustment);
    }

    internal static bool DeferWgc(bool nativeHidden, bool ddaEligible, double now, double deadline) =>
        nativeHidden || (ddaEligible && now < deadline);

    internal static bool CanHoldMovingTransition(bool sameMonitor, bool hasImage, double ageMs) =>
        hasImage && ageMs >= 0 && ageMs <= (sameMonitor ? TransitionHoldMs : 150);

    internal static bool CanHoldTransition(bool sameMonitor, bool hasImage, double ageMs) =>
        sameMonitor && hasImage && ageMs >= 0 && ageMs <= TransitionHoldMs;

    internal static bool IsFrameSizeValid(int width, int height) => width > 0 && height > 0 && (long)width * height <= 16_000_000;

    internal static PixelRegion? ResolveFrameBounds(int width, int height, params PixelRegion[] candidates)
    {
        if (!IsFrameSizeValid(width, height)) return null;
        foreach (var candidate in candidates)
            if (!candidate.IsEmpty && candidate.Right - candidate.Left == width && candidate.Bottom - candidate.Top == height)
                return candidate;
        return null;
    }

    internal static bool IsCaptureRegionCovered(PixelRegion target, PixelRegion required) => target.Contains(required);

    internal static PixelRegion Intersect(PixelRegion a, PixelRegion b) =>
        new(Math.Max(a.Left, b.Left), Math.Max(a.Top, b.Top), Math.Min(a.Right, b.Right), Math.Min(a.Bottom, b.Bottom));

    internal static bool CanAcceptDdaPacket(long generation, long currentGeneration, PixelRegion snapshot, PixelRegion required) =>
        generation == currentGeneration && snapshot.Contains(required);

    internal static bool CanAcceptCapture(long requestedGeneration, long currentGeneration, bool visible, bool liveCapture) =>
        requestedGeneration == currentGeneration && visible && !liveCapture;

    internal static PixelRegion ClipCapture(int x, int y, int width, int height, int padding, PixelRegion desktop) =>
        new(Math.Max(desktop.Left, x - padding), Math.Max(desktop.Top, y - padding),
            Math.Min(desktop.Right, x + width + padding), Math.Min(desktop.Bottom, y + height + padding));

    // Shift padding into the available snapshot instead of changing texture
    // dimensions at every edge. The window itself must remain fully covered.
    internal static PixelRegion CompactDdaRegion(PixelRegion required, PixelRegion display, int padding,
        IReadOnlyList<PixelRegion> eligible, IReadOnlyList<PixelRegion> physical)
    {
        var envelope = eligible.Aggregate(required, Union);
        var crop = FitSnapshotCrop(required, padding, envelope);
        if (CoversDdaRegion(crop, eligible, physical, out _)) return crop;
        if (display.Contains(required))
        {
            var local = FitSnapshotCrop(required, padding, display);
            if (CoversDdaRegion(local, eligible, physical, out _)) return local;
        }
        return required;
    }

    internal static PixelRegion DirectRoiCrop(PixelRegion required, PixelRegion compact, PixelRegion display, int padding,
        IReadOnlyList<PixelRegion> verified, IReadOnlyList<PixelRegion> physical)
    {
        if (required.IsEmpty || display.IsEmpty || compact.IsEmpty || !display.Contains(required) ||
            !verified.Contains(display) || !compact.Contains(required)) return compact;
        if (display.Contains(compact)) return compact;
        // Only replace padding in a desktop gap, never actual pixels on a neighbouring display.
        if (physical.Any(output => output != display && output.Intersects(compact))) return compact;
        var local = FitSnapshotCrop(required, padding, display);
        return CanDirectDdaRoi(display, local) ? local : compact;
    }

    internal static bool AsyncFrameFresh(double ageMs, double sourceLagMs) =>
        double.IsFinite(ageMs) && double.IsFinite(sourceLagMs) && ageMs >= 0 && sourceLagMs >= 0 && ageMs <= 75 && sourceLagMs <= 50;
    internal static bool AsyncNeedsSyncRefresh(long sinceAsyncMs, long sinceSyncMs) => sinceAsyncMs >= 150 && sinceSyncMs >= 150;
    internal static bool RoiMetadataCanSkip(uint accumulatedFrames, bool primed) => primed && accumulatedFrames == 1;
    internal static bool DeferSupersededCapture(bool mailboxPending, double sinceUiPulseMs, double intervalMs) =>
        mailboxPending && double.IsFinite(sinceUiPulseMs) && double.IsFinite(intervalMs) && intervalMs > 0 &&
        sinceUiPulseMs >= Math.Max(50, intervalMs * 3) && sinceUiPulseMs < 250;
    internal static bool YieldToCompositor(int deferrals) => deferrals >= 2;
    internal static bool PreflightPresentation(bool resize, bool hasSurface, int deferrals) => !resize && hasSurface && YieldToCompositor(deferrals);

    internal static bool PreferAutomaticCrop(PixelRegion stable, PixelRegion compact, double motionAgeMs)
    {
        if (motionAgeMs < 300 || stable.IsEmpty || compact.IsEmpty) return false;
        long a = (long)(stable.Right - stable.Left) * (stable.Bottom - stable.Top);
        long b = (long)(compact.Right - compact.Left) * (compact.Bottom - compact.Top);
        return b <= a * .75;
    }

    internal static int PrimaryDdaOutput(PixelRegion required, IReadOnlyList<PixelRegion> selected)
    {
        int primary = -1; long largest = 0;
        for (int i = 0; i < selected.Count; i++)
        {
            var part = Intersect(required, selected[i]);
            long area = part.IsEmpty ? 0 : (long)(part.Right - part.Left) * (part.Bottom - part.Top);
            if (area > largest) { primary = i; largest = area; }
        }
        return primary;
    }

    internal static int DdaFrameWaitMs(bool enabled, int fps, double stableMs, bool idle) =>
        enabled && fps >= 55 && stableMs >= 100 && !idle ? 2 : 0;

    internal static int AdaptivePrimaryWait(int limitMs, double lastFrameAgeMs, double sourceIntervalMs, bool sharedWindow)
    {
        if (limitMs <= 0) return 0;
        int cap = sharedWindow ? Math.Min(1, limitMs) : Math.Min(2, limitMs);
        if (!double.IsFinite(lastFrameAgeMs) || sourceIntervalMs <= 0 || lastFrameAgeMs < 0) return Math.Min(6, cap);
        double remaining = sourceIntervalMs - lastFrameAgeMs;
        return Math.Clamp((int)Math.Ceiling(remaining > 0 ? remaining + 1 : cap), 1, cap);
    }

    internal static bool SecondaryPollDue(PixelRegion output, PixelRegion required, PixelRegion previousRequired,
        PixelRegion bounds, PixelRegion previousBounds, bool hasFrame, long sincePollMs, int fps)
    {
        if (!hasFrame || required != previousRequired || bounds != previousBounds || output.Intersects(required)) return true;
        return sincePollMs >= 1000.0 / Math.Clamp(fps, 1, 30) - 1;
    }

    internal static bool PreferMergedCopy(long coveredPixels, long boundingPixels, int count) =>
        count > 1 && coveredPixels > 0 && boundingPixels > 0 && boundingPixels <= coveredPixels * 1.25;

    internal static bool CanUseMonitorWgc(bool supported, bool affinityConfirmed, bool sameDisplay, bool gpuAvailable) =>
        supported && affinityConfirmed && sameDisplay && gpuAvailable;

    internal static long NextDdaPublication(long previous, long now, long frequency, int fps)
    {
        long period = Math.Max(1, frequency / Math.Clamp(fps, 1, 60));
        return previous <= 0 ? now + period : previous + period * Math.Max(1, (now - previous) / period + 1);
    }

    // Timer owns cadence; compositor assists only after a late timer pulse.
    internal static bool CompositionAssistDue(double sinceTimerMs, double sinceTickMs, int fps) =>
        sinceTimerMs >= 1000.0 / Math.Clamp(fps, 1, 60) * 1.35 &&
        sinceTickMs >= 1000.0 / Math.Clamp(fps, 1, 60) * 1.35;

    internal static bool TimerAfterAssistDue(double sinceAssistMs, int fps) =>
        sinceAssistMs >= 1000.0 / Math.Clamp(fps, 1, 60) * .6;

    internal static double NextFrameDrivenDeadline(double started, double finished, int fps) =>
        Math.Max(finished, started + 1000.0 / (2 * Math.Clamp(fps, 1, 60)));

    internal static (float X, float Y, float W, float H) CropUv(PixelRegion crop, PixelRegion source)
    {
        if (!source.Contains(crop)) throw new ArgumentOutOfRangeException(nameof(crop));
        float w = source.Right - source.Left, h = source.Bottom - source.Top;
        return ((crop.Left - source.Left) / w, (crop.Top - source.Top) / h,
            (crop.Right - crop.Left) / w, (crop.Bottom - crop.Top) / h);
    }

    internal static PixelRegion FitSnapshotCrop(PixelRegion window, int padding, PixelRegion snapshot)
    {
        if (window.IsEmpty || !snapshot.Contains(window)) return default;
        int w = Math.Min(snapshot.Right - snapshot.Left, window.Right - window.Left + 2 * padding);
        int h = Math.Min(snapshot.Bottom - snapshot.Top, window.Bottom - window.Top + 2 * padding);
        int x = Math.Clamp(window.Left - padding, snapshot.Left, snapshot.Right - w);
        int y = Math.Clamp(window.Top - padding, snapshot.Top, snapshot.Bottom - h);
        return new PixelRegion(x, y, x + w, y + h);
    }

    internal static double AdaptiveDdaInterval(int fps, double sinceProducedMs, double stableMs, bool awaitingFrame) =>
        !awaitingFrame && stableMs >= 250 && sinceProducedMs >= 500
            ? Math.Max(1000.0 / 30, BackgroundCaptureInterval(fps, 0))
            : BackgroundCaptureInterval(fps, 0);

    internal static bool CanRetainDdaAllocations(bool requested, IntPtr currentDevice, IntPtr allocationDevice) =>
        requested && currentDevice != IntPtr.Zero && currentDevice == allocationDevice;

    internal static bool CanDirectDdaRoi(PixelRegion output, PixelRegion roi)
    {
        if (roi.IsEmpty || !output.Contains(roi)) return false;
        long whole = (long)(output.Right-output.Left)*(output.Bottom-output.Top);
        long area = (long)(roi.Right-roi.Left)*(roi.Bottom-roi.Top);
        return whole > 0 && area > 0 && area <= whole / 2;
    }

    internal static bool CanWarmDdaFrame(PixelRegion output, PixelRegion required, IReadOnlyList<PixelRegion> eligible, int attempts) =>
        attempts < 3 && !output.Intersects(required) && eligible.Contains(output) &&
        // Only a nearby monitor can become relevant during the next movement.
        (long)output.Left <= (long)required.Right + 256 && (long)output.Right >= (long)required.Left - 256 &&
        (long)output.Top <= (long)required.Bottom + 256 && (long)output.Bottom >= (long)required.Top - 256;

    internal static bool CanReusePrivateOptical(bool pending, bool resize, bool blurChanged, bool force, bool lumaChanged,
        bool geometryChanged, float previousSweep, float sweep) =>
        pending && !resize && !blurChanged && !force && !lumaChanged && !geometryChanged && previousSweep == sweep;

    internal static int EffectiveFps(int requested, bool gpu, bool pendingReadback)
    {
        int fps = Math.Clamp(requested, 0, 120);
        if (fps == 0) return gpu && pendingReadback ? 15 : 0;
        return gpu ? fps : Math.Min(fps, 15);
    }

    internal static bool ShouldRender(int fps, bool force, double elapsedMs) =>
        force || (fps > 0 && elapsedMs >= 1000.0 / fps - 0.5);
}

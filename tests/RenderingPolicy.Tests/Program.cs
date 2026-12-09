using Flow.Launcher.Plugin.LiquidGlassPro.Core;

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAILED: " + name);
    Console.WriteLine("PASS: " + name);
}

Check(RenderingPolicy.EffectiveFps(30, true, false) == 30, "GPU cap");
Check(RenderingPolicy.EffectiveFps(120, false, false) == 15, "CPU fallback cap");
Check(RenderingPolicy.EffectiveFps(5, false, false) == 5, "CPU lower requested cap");
Check(RenderingPolicy.EffectiveFps(0, true, false) == 0, "Static mode");
Check(RenderingPolicy.EffectiveFps(0, true, true) == 15, "Static deferred readback");
Check(RenderingPolicy.EffectiveFps(200, true, false) == 120, "Maximum cap");
Check(!RenderingPolicy.ShouldRender(30, false, 16), "30 FPS suppresses early frame");
Check(RenderingPolicy.ShouldRender(30, false, 34), "30 FPS allows due frame");
Check(!RenderingPolicy.ShouldRender(0, false, 100000), "Static mode ignores time");
Check(RenderingPolicy.ShouldRender(0, true, 0), "Explicit invalidation");
var desktop = new PixelRegion(-1920, -1080, 3840, 2160);
var left = new PixelRegion(-1920, 0, 0, 1080);
var primary = new PixelRegion(0, 0, 1920, 1080);
var capture = RenderingPolicy.ClipCapture(-1800, 20, 600, 400, 24, desktop);
Check(capture == new PixelRegion(-1824, -4, -1176, 444), "Negative coordinates");
Check(!left.Contains(capture), "Cross-monitor padding uses fallback");
Check(left.Contains(RenderingPolicy.ClipCapture(-1800, 50, 600, 400, 24, desktop)), "Negative-origin DXGI output");
Check(!primary.Contains(RenderingPolicy.ClipCapture(-100, 100, 600, 400, 24, desktop)), "Spanning capture");
Check(RenderingPolicy.ClipCapture(-1920, -1080, 600, 400, 24, desktop).Left == -1920, "Clip desktop edge");
Check(RenderingPolicy.ClipCapture(4000, 0, 100, 100, 24, desktop).IsEmpty, "Offscreen region");
Check(!primary.Intersects(left), "Touching rects do not intersect");
Check(primary.Intersects(new PixelRegion(-5, 0, 5, 5)), "Dirty region overlap");
Check(!primary.Intersects(new PixelRegion(2000, 0, 2100, 100)), "Unrelated dirty region");
Check(RenderingPolicy.CanCapture(true, false, false), "Affinity allows capture across displays");
Check(!RenderingPolicy.CanCapture(false, false, true), "Failed affinity blocks unverified GDI");
Check(RenderingPolicy.CanCapture(false, true, true), "Verified layered GDI on one display");
Check(!RenderingPolicy.CanCapture(false, true, false), "Verified layered GDI cannot span displays");
Check(!RenderingPolicy.SupportsCaptureExclusion(18363), "Older Windows 10 rejects exclusion");
Check(RenderingPolicy.SupportsCaptureExclusion(19045), "Windows 10 22H2 supports exclusion request");
Check(!RenderingPolicy.SupportsSystemBackdrop(19045, false), "No Win11 DWM API on Win10");
Check(!RenderingPolicy.SupportsSystemBackdrop(22000, false), "Win11 21H2 lacks documented system backdrop");
Check(RenderingPolicy.SupportsSystemBackdrop(22621, false), "Win11 22H2 native backdrop");
Check(!RenderingPolicy.SupportsSystemBackdrop(22621, true), "Layered WPF uses legacy material");
Check(RenderingPolicy.SupportsLegacyAcrylic(19045), "Windows 10 legacy Acrylic path");
Check(!RenderingPolicy.SupportsLegacyAcrylic(16299), "Older build uses blur rather than acrylic");
Check(RenderingPolicy.ProbeMarkerMatches(0xB135F1, 0x111111, 0xB135F1), "Marker omitted in plain capture");
Check(!RenderingPolicy.ProbeMarkerMatches(0xB135F1, 0xB135F1, 0xB135F1), "Self-capture rejected");
Check(!RenderingPolicy.ProbeMarkerMatches(0x111111, 0x222222, 0xB135F1), "Unproven marker rejected");
Check(RenderingPolicy.MatchesColor(0xB235EF, 0xB135F1), "Minor color variation tolerated");
Check(!RenderingPolicy.MatchesColor(0xB135E0, 0xB135F1), "Different color rejected");
Check(RenderingPolicy.CanUseSnapshot(primary, new PixelRegion(10, 10, 100, 100), 0.1, 30), "Fresh snapshot covers visible region");
Check(!RenderingPolicy.CanUseSnapshot(primary, new PixelRegion(10, 10, 100, 100), 31, 30), "Stale snapshot rejected on open");
Check(!RenderingPolicy.CanUseSnapshot(primary, new PixelRegion(-10, 10, 100, 100), 0.1, 30), "Snapshot cannot cover spanning window");
Check(!RenderingPolicy.CanUseSnapshot(primary, new PixelRegion(-100, 10, -10, 100), 0.1, 30), "Snapshot cannot cover other monitor");
Check(!RenderingPolicy.CanUseSnapshot(primary, new PixelRegion(10, 10, 100, 100), -1, 30), "Invalid snapshot age rejected");
Check(RenderingPolicy.ShouldRefreshSnapshot(false, true, true, 180, false, 0, 0, 180), "Movement/manual refresh independent of optical FPS");
Check(!RenderingPolicy.ShouldRefreshSnapshot(false, true, true, 180, false, 60, 0, 179), "Movement refresh debounced");
Check(!RenderingPolicy.ShouldRefreshSnapshot(true, true, true, 0, true, 60, 0, 2000), "Live capture never cloaks to refresh");
Check(!RenderingPolicy.ShouldRefreshSnapshot(false, false, true, 0, true, 60, 0, 2000), "Hidden launcher does not auto-refresh");
Check(!RenderingPolicy.ShouldRefreshSnapshot(false, true, false, 0, false, 60, 0, 2000), "Automatic refresh disabled by default");
Check(!RenderingPolicy.ShouldRefreshSnapshot(false, true, false, 0, true, 0, 0, 2000), "Static FPS mode suppresses periodic refresh");
Check(RenderingPolicy.ShouldRefreshSnapshot(false, true, false, 0, true, 60, 0, 17), "Live capture at 60 Hz");
Check(!RenderingPolicy.ShouldRefreshSnapshot(false, true, false, 0, true, 60, 0, 16), "Periodic refresh rate limited");
Check(!RenderingPolicy.ShouldRefreshSnapshot(false, true, false, 0, true, 15, 0, 34), "Background respects lower optical FPS");
Check(RenderingPolicy.ShouldRefreshSnapshot(false, true, false, 0, true, 15, 0, 67), "15 FPS background allowed");
Check(!RenderingPolicy.ShouldRefreshSnapshot(false, true, false, 0, true, 60, 0, 34, 3), "Repeated capture failure backs off");
Check(RenderingPolicy.BackgroundCaptureInterval(1, 1) == 1000, "Retry never exceeds low FPS limit");
Check(!RenderingPolicy.ShouldRefreshSnapshot(false, true, true, 2200, true, 60, 0, 2000), "Movement debounce takes priority over periodic refresh");
Check(RenderingPolicy.CanAcceptCapture(5, 5, true, false), "Current worker result accepted");
Check(!RenderingPolicy.CanAcceptCapture(5, 6, true, false), "Superseded worker result rejected");
Check(!RenderingPolicy.CanAcceptCapture(5, 5, false, false), "Closed launcher rejects worker result");
Check(!RenderingPolicy.CanAcceptCapture(5, 5, true, true), "Verified live path rejects snapshot result");
Check(RenderingPolicy.Intersect(primary, new PixelRegion(-10, 10, 100, 100)) == new PixelRegion(0, 10, 100, 100), "Worker region clips to monitor");
Check(RenderingPolicy.Intersect(primary, new PixelRegion(-100, 10, -10, 100)).IsEmpty, "Off-monitor worker region is empty");
Check(RenderingPolicy.IsCaptureRegionCovered(primary, new PixelRegion(10, 10, 100, 100)), "Single opaque window covers launcher");
Check(!RenderingPolicy.IsCaptureRegionCovered(primary, new PixelRegion(-10, 10, 100, 100)), "Partial window overlap is not accepted as a backdrop");
Check(RenderingPolicy.ResolveFrameBounds(1920, 1080, new PixelRegion(3840, -3, 5760, 1077), new PixelRegion(3832, -11, 5768, 1085)) == new PixelRegion(3840, -3, 5760, 1077), "Maximized window content maps to physical visible frame");
Check(RenderingPolicy.ResolveFrameBounds(1936, 1096, new PixelRegion(3840, -3, 5760, 1077), new PixelRegion(3832, -11, 5768, 1085)) == new PixelRegion(3832, -11, 5768, 1085), "Allocated outer frame maps to outer bounds");
Check(RenderingPolicy.ResolveFrameBounds(1910, 1000, primary) == null, "Unknown WGC geometry must not be stretched");
Check(!RenderingPolicy.IsFrameSizeValid(0, 1080), "Empty content rejected");
Check(!RenderingPolicy.IsFrameSizeValid(10000, 10000), "Oversized frame rejected");
var area = new PixelRegion(0, 0, 700, 479);
var front = new PixelRegion(0, 0, 350, 479);
var rest = RenderingPolicy.Subtract(area, front).ToArray();
Check(rest.Length == 1 && rest[0] == new PixelRegion(350, 0, 700, 479), "Two adjacent windows compose full area");
var center = new PixelRegion(100, 100, 600, 400);
var around = RenderingPolicy.Subtract(area, center).ToArray();
Check(around.Length == 4 && around.All(x => !x.Intersects(center)), "Front window masks the back window");
Check(around.Sum(x => (long)(x.Right - x.Left) * (x.Bottom - x.Top)) + 500L * 300 == 700L * 479, "Occlusion partition conserves pixel area");
Check(!around.Where((a, i) => around.Skip(i + 1).Any(b => a.Intersects(b))).Any(), "Composition fragments do not overlap");
Check(!RenderingPolicy.Subtract(area, area).Any(), "Fully occluded source needs no capture");
Check(RenderingPolicy.Subtract(area, new PixelRegion(700, 0, 900, 479)).SequenceEqual(new[] { area }), "Adjacent non-overlapping source does not mask region");
Check(RenderingPolicy.Union(front, rest[0]) == area, "Combined crop covers both parts");
var destBounds = new PixelRegion(-2, -1, 2, 1);
var destPixels = new byte[32];
var leftPixels = Enumerable.Repeat((byte)11, 16).ToArray();
var rightPixels = Enumerable.Repeat((byte)22, 16).ToArray();
var leftPart = new PixelRegion(-2, -1, 0, 1);
var rightPart = new PixelRegion(0, -1, 2, 1);
RenderingPolicy.CopyBgraRegion(leftPixels, leftPart, destPixels, destBounds, leftPart);
RenderingPolicy.CopyBgraRegion(rightPixels, rightPart, destPixels, destBounds, rightPart);
Check(destPixels.Take(8).All(x => x == 11) && destPixels.Skip(8).Take(8).All(x => x == 22) &&
    destPixels.Skip(16).Take(8).All(x => x == 11) && destPixels.Skip(24).Take(8).All(x => x == 22), "Two windows compose row-aligned pixels at negative screen coordinates");
var overlapPixels = Enumerable.Repeat((byte)33, 32).ToArray();
RenderingPolicy.CopyBgraRegion(overlapPixels, destBounds, destPixels, destBounds, rightPart);
Check(destPixels.Take(8).All(x => x == 11) && destPixels.Skip(8).Take(8).All(x => x == 33), "Back window cannot overwrite front window region");
Check(RenderingPolicy.CanHoldTransition(true, true, 200), "Keep last completed image through source transition");
Check(!RenderingPolicy.CanHoldTransition(false, true, 200), "Do not retain a frame from another monitor");
Check(!RenderingPolicy.CanHoldTransition(true, false, 200), "No hold without a completed frame");
Check(!RenderingPolicy.CanHoldTransition(true, true, 751), "Transition hold expires");
Check(RenderingPolicy.BackgroundCaptureInterval(60, 0) < 17, "60 FPS capture schedule");
Check(RenderingPolicy.PresentationWaitMs(0) == 0, "Presentation first attempts a nonblocking lock");
Check(RenderingPolicy.PresentationWaitMs(3) == 0 && RenderingPolicy.PresentationWaitMs(100) == 0 &&
    RenderingPolicy.PresentationWaitMs(2, true) == 0 && RenderingPolicy.PresentationWaitMs(3, true) == 1, "Native stays nonblocking; DDA sustained contention permits only 1ms retry");
Check(Math.Abs(RenderingPolicy.NextCaptureDeadline(0, 17, 1000.0/60) - 1000.0/30) < 0.001, "Capture deadlines preserve absolute phase despite late wakeup");
Check(Math.Abs(RenderingPolicy.NextCaptureDeadline(0, 100, 20) - 120) < 0.001, "Capture skips missed deadlines rather than bursting");
Check(RenderingPolicy.DeferWgc(true, false, 3000, 2000), "Never start visible capture while native window is hidden");
Check(RenderingPolicy.DeferWgc(false, true, 1000, 2000) && !RenderingPolicy.DeferWgc(false, true, 2000, 2000), "DXGI preference is bounded");
Check(!RenderingPolicy.DeferWgc(false, false, 1000, 2000), "Unsupported DXGI falls back immediately");
var pacer = new CompositionFramePacer();
Check(Enumerable.Range(0, 60).Count(i => pacer.ShouldPresent(i * 1000.0 / 60, 60, false)) == 60, "60 Hz compositor retains all 60 FPS slots");
pacer.Reset();
Check(Enumerable.Range(0, 60).Count(i => pacer.ShouldPresent(i * 1000.0 / 60, 30, false)) == 30, "30 FPS on 60 Hz compositor");
pacer.Reset();
Check(pacer.ShouldPresent(0, 60, false) && !pacer.ShouldPresent(0, 60, true), "Duplicate composition callback never presents twice");
Check(pacer.ShouldPresent(100, 60, false) && !pacer.ShouldPresent(101, 60, false), "Late callback does not trigger a catch-up burst");
pacer.Reset();
Check(!pacer.ShouldPresent(0, 0, false) && pacer.ShouldPresent(16, 0, true), "On-demand mode honors actual refresh requests");
Check(RenderingPolicy.SupportsDdaExclusion(16299) && !RenderingPolicy.SupportsDdaExclusion(16298), "DDA attribute OS gate");
Check(RenderingPolicy.DdaMarkerExcluded(0xB135F1, 0xA1B2C3, 0xB135F1), "DDA positive control followed by different background");
Check(!RenderingPolicy.DdaMarkerExcluded(0xB135F1, 0xB135F1, 0xB135F1), "DDA recursion rejected");
Check(!RenderingPolicy.DdaMarkerExcluded(0xA1B2C3, 0xA1B2C3, 0xB135F1), "DDA missing positive control rejected");
Check(RenderingPolicy.DdaMarkerExcluded(0xB135F1, 0, 0xB135F1), "DDA black background allowed for visual trial");
Check(RenderingPolicy.DdaMarkerExcluded(0x65DB27, 0x020103, 0x65DB27), "DDA near-black background allowed");
Check(!RenderingPolicy.DdaMarkerExcluded(0, 0, 0xB135F1), "Black baseline still cannot prove marker exclusion");
Check(!RenderingPolicy.DdaMarkerExcluded(0x65DB27, 0x65DB27, 0x65DB27), "Second retained marker still rejects exclusion");
Check(!RenderingPolicy.DdaProbeSampleMatches(0, 0, 0xB135F1, 0x65DB27, false), "Initial black frame cannot pass positive control");
Check(RenderingPolicy.DdaProbeSampleMatches(0xB135F1, 0x65DB27, 0xB135F1, 0x65DB27, false), "Later desktop frame may pass positive control");
Check(RenderingPolicy.DdaProbeSampleMatches(0, 0, 0xB135F1, 0x65DB27, true), "Black exclusion samples allowed for visual trial");
Check(!RenderingPolicy.DdaProbeSampleMatches(0xB135F1, 0, 0xB135F1, 0x65DB27, true), "Retained control marker blocks trial");
var retry = new DdaProbeRetry();
retry.Reset(0);
Check(!retry.Ready(249) && retry.Ready(250), "DXGI waits for stable geometry");
retry.GeometryChanged(450);
Check(!retry.Ready(699) && retry.Ready(700), "Movement restarts stabilization");
for (int i = 0; i < 10; i++) retry.Complete(DdaProbeOutcome.Interrupted, 1000 + i * 100);
Check(retry.Failures == 0 && !retry.Exhausted && retry.Ready(2300), "Repeated movement cancellations never exhaust DXGI");
retry.Complete(DdaProbeOutcome.Inconclusive, 2400);
Check(retry.Failures == 1 && !retry.Ready(3149) && retry.Ready(3150), "Inconclusive probe retries with cooldown");
retry.Complete(DdaProbeOutcome.Interrupted, 2500);
Check(retry.Failures == 1 && !retry.Exhausted && !retry.Ready(3149) && retry.Ready(3150), "Interrupted retry preserves earlier failure cooldown without consuming budget");
retry.Complete(DdaProbeOutcome.Inconclusive, 3150);
Check(retry.Failures == 2 && !retry.Ready(4649) && retry.Ready(4650), "Repeated inconclusive results back off");
retry.Complete(DdaProbeOutcome.Inconclusive, 4650);
Check(retry.Exhausted && !retry.Ready(100000), "Persistent probe failure is bounded");
retry.Reset(5000);
Check(!retry.Exhausted && retry.Failures == 0 && retry.Ready(5400), "Monitor change resets retry budget");
retry.Complete(DdaProbeOutcome.Rejected, 5500);
Check(retry.Exhausted && !retry.Ready(100000), "Explicit attribute rejection does not spin");
retry.Reset(6000);
retry.Complete(DdaProbeOutcome.Inconclusive, 6400);
retry.Complete(DdaProbeOutcome.Passed, 7200);
Check(retry.Failures == 0 && !retry.Exhausted, "Successful probe clears transient failure count");
Check(RenderingPolicy.CanReuseSnapshotDevice(true, false, true, true, true), "Default snapshot device can survive monitor transition");
Check(!RenderingPolicy.CanReuseSnapshotDevice(true, false, false, true, true), "Non-default device cannot be assumed reusable");
Check(!RenderingPolicy.CanReuseSnapshotDevice(true, false, true, true, false), "Direct output mode must reselect device");
Check(!RenderingPolicy.CanReuseSnapshotDevice(true, true, true, true, true), "Failed device must not be reused");
Check(RenderingPolicy.BlurTargetSize(701, 12) == 351 && RenderingPolicy.BlurTargetSize(701, 2) == 701, "Large blur uses half-resolution intermediate with odd sizes");
Check(RenderingPolicy.CoversRegion(new PixelRegion(-10, 0, 10, 10), new[] { new PixelRegion(-20, 0, 0, 10), new PixelRegion(0, 0, 20, 10) }), "Adjacent outputs cover spanning region");
Check(!RenderingPolicy.CoversRegion(new PixelRegion(-10, 0, 10, 10), new[] { new PixelRegion(-20, 0, -1, 10), new PixelRegion(0, 0, 20, 10) }), "Uncovered monitor gap rejected");
Check(RenderingPolicy.CoversRegion(new PixelRegion(-10, -5, 10, 5), new[] { new PixelRegion(-20, -10, 0, 10), new PixelRegion(0, -10, 20, 10) }), "Negative-coordinate spanning coverage");
Check(!RenderingPolicy.CoversRegion(new PixelRegion(-10, -5, 10, 5), new[] { new PixelRegion(-20, -10, 0, 10), new PixelRegion(0, 0, 20, 10) }), "Staggered outputs cannot fill uncovered corner");
using (var captureWorker = new CaptureWorker())
{
    int firstThread = captureWorker.Submit(() => Environment.CurrentManagedThreadId).GetAwaiter().GetResult();
    int secondThread = captureWorker.Submit(() => Environment.CurrentManagedThreadId).GetAwaiter().GetResult();
    Check(firstThread == secondThread && firstThread != Environment.CurrentManagedThreadId, "Capture jobs run on dedicated serial worker");
    try { captureWorker.Submit<int>(() => throw new InvalidOperationException("test")).GetAwaiter().GetResult(); throw new Exception("Worker error was lost"); }
    catch (InvalidOperationException) { }
    Check(captureWorker.Submit(() => 42).GetAwaiter().GetResult() == 42, "Worker survives job exception");
}
var leftOutput = new PixelRegion(0, 0, 1920, 1080);
var rightOutput = new PixelRegion(1923, 0, 3843, 1080);
var acrossGap = new PixelRegion(1800, 100, 2500, 579);
Check(RenderingPolicy.CoversDdaRegion(acrossGap, new[] { leftOutput, rightOutput }, new[] { leftOutput, rightOutput }, out bool gapFilled) && gapFilled, "Three-pixel physical gap between verified outputs is safe to fill");
Check(!RenderingPolicy.CoversDdaRegion(acrossGap, new[] { leftOutput }, new[] { leftOutput, rightOutput }, out _), "Unverified display is never filled as a gap");
Check(!RenderingPolicy.CoversDdaRegion(acrossGap, new[] { leftOutput, rightOutput }, new[] { leftOutput, rightOutput, new PixelRegion(1920, 0, 1923, 1080) }, out _), "Physical third output cannot be masked as a gap");
Check(RenderingPolicy.CoversDdaRegion(acrossGap, new[] { leftOutput, new PixelRegion(1930, 0, 3850, 1080) }, new[] { leftOutput, new PixelRegion(1930, 0, 3850, 1080) }, out bool largeGap) && largeGap, "Non-display gaps can be synthesized regardless of width");
Check(!RenderingPolicy.CoversDdaRegion(acrossGap, new[] { leftOutput, rightOutput }, Array.Empty<PixelRegion>(), out _), "Unknown topology cannot justify gap fill");
var edgeOnly = new PixelRegion(1800, 100, 1921, 579);
Check(RenderingPolicy.CoversDdaRegion(edgeOnly, new[] { leftOutput, rightOutput }, new[] { leftOutput, rightOutput }, out bool edgeGap) && edgeGap, "One-pixel edge before adjacent display retains DXGI");
Check(RenderingPolicy.CoversDdaRegion(edgeOnly, new[] { leftOutput }, new[] { leftOutput, rightOutput }, out bool edgeOutside) && edgeOutside, "Invisible edge before an unverified output can be filled without sampling it");
var stableDisplay = new PixelRegion(0, 0, 1920, 1080);
var stableRequired = new PixelRegion(600, 300, 1300, 779);
var stableRegion = RenderingPolicy.StableDdaRegion(stableRequired, stableDisplay, default, new[] { stableDisplay }, new[] { stableDisplay });
Check(stableRegion.Contains(stableRequired) && stableRegion != stableRequired, "Stable capture includes padding");
var movedRequired = new PixelRegion(610, 310, 1310, 789);
Check(RenderingPolicy.StableDdaRegion(movedRequired, stableDisplay, stableRegion, new[] { stableDisplay }, new[] { stableDisplay }) == stableRegion, "Small movement retains capture texture dimensions and origin");
var mailbox = new LatestFrameMailbox<string>();
var released = new List<string>();
Check(!mailbox.Publish("frame-1", released.Add), "Empty mailbox accepts initial frame");
Check(mailbox.Publish("frame-2", released.Add) && released.SequenceEqual(new[] { "frame-1" }), "New frame releases superseded texture ownership");
Check(mailbox.Take() == "frame-2" && mailbox.Take() == null && released.Count == 1, "Taking transfers ownership without releasing");
mailbox.Publish("frame-3", released.Add);
mailbox.Clear(released.Add);
Check(mailbox.Take() == null && released.SequenceEqual(new[] { "frame-1", "frame-3" }), "Stop releases queued frame");
pacer.Reset();
Check(Enumerable.Range(0, 60).Count(i => pacer.ShouldPresent(i * 1000.0 / 60 - (i % 2 == 0 ? 0 : 1), 60, false)) == 60, "Small compositor timestamp jitter does not halve FPS");
Check(RenderingPolicy.CanHoldMovingTransition(false, true, 100), "Brief cross-monitor transition can retain current opening's surface");
Check(!RenderingPolicy.CanHoldMovingTransition(false, true, 151), "Cross-monitor hold is strictly bounded");
Check(!RenderingPolicy.CanHoldMovingTransition(false, false, 100), "Opening without a valid image cannot retain old content");
using (var byteCache = new SizedResourceCache<MemoryStream>(4, 1000))
{
    var a = new MemoryStream(); var b = new MemoryStream();
    byteCache.Store(5, 5, a, 400); byteCache.Store(5, 5, b, 800);
    Check(!a.CanRead && b.CanRead && byteCache.TotalCost == 800, "Byte budget accounts for grouped texture cost");
    byteCache.TrimTo(100);
    Check(!b.CanRead && byteCache.TotalCost == 0, "Idle trim disposes cached resources");
}
using (var surfaces = new SizedResourceCache<MemoryStream>(2, 400))
{
    var first = new MemoryStream();
    surfaces.Store(10, 10, first);
    Check(ReferenceEquals(surfaces.Take(10, 10), first) && surfaces.Count == 0, "Surface cache transfers exact-size ownership");
    surfaces.Store(10, 10, first);
    var second = new MemoryStream(); surfaces.Store(10, 10, second);
    var third = new MemoryStream(); surfaces.Store(15, 15, third);
    Check(!first.CanRead && surfaces.Count == 2, "Surface cache disposes oldest resource when full");
    var oversized = new MemoryStream(); surfaces.Store(30, 30, oversized);
    Check(!oversized.CanRead, "Oversized surfaces are not retained");
    surfaces.Dispose();
    Check(!second.CanRead && !third.CanRead && surfaces.Count == 0, "Device reset disposes all retained surfaces");
}
var journalRoot = Path.Combine(Path.GetTempPath(), "LiquidGlassPro-journal-test-" + Guid.NewGuid().ToString("N"));
try
{
    string firstPath;
    using (var journal = new DiagnosticJournal(journalRoot))
    {
        firstPath = journal.SessionPath;
        journal.Write("START", "startup-test");
        journal.Write("DDA", "probe failure test");
        journal.Write("PERF", "worker stall test");
        Check(journal.Snapshot().Contains("startup-test") && journal.Snapshot().Contains("probe failure test"), "Journal includes startup and transitions");
    }
    var logPath = Path.Combine(firstPath, "startup.log");
    Check(SpinWait.SpinUntil(() => File.Exists(logPath) && File.ReadAllText(logPath).Contains("worker stall test"), 5000), "Journal persists across process sessions");
    using (var journal = new DiagnosticJournal(journalRoot))
    {
        Check(SpinWait.SpinUntil(() => journal.Snapshot().Contains("worker stall test"), 5000), "New session includes previous diagnostics");
        journal.Write("START", "preserved-startup");
        for (int i = 0; i < 1600; i++) journal.Write("TEST", $"event-{i:D4}");
        var report = journal.Snapshot();
        Check(report.Contains("preserved-startup") && report.Contains("event-1599") && report.Contains("middle events omitted"), "Bounded report preserves startup and newest events");
        Check(!report.Contains("event-0100"), "Old middle events are omitted");
        journal.Write("TEST", "single\\r\\nline".Replace("\\r", "\r").Replace("\\n", "\n"));
        Check(journal.Snapshot().Contains("single  line"), "Journal escapes multiline records");
    }
    string invalidRoot = Path.Combine(journalRoot, "not-a-directory");
    File.WriteAllText(invalidRoot, "test");
    using (var journal = new DiagnosticJournal(invalidRoot))
    {
        journal.Write("START", "memory-only-test");
        Check(SpinWait.SpinUntil(() => journal.Snapshot().Contains("Disk journal unavailable"), 5000), "Disk errors degrade to memory logging");
        Check(journal.Snapshot().Contains("memory-only-test"), "Memory journal survives storage failure");
    }
}
finally { try { Directory.Delete(journalRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
Check(Math.Abs(RenderingPolicy.NextEmptyDdaPoll(16, 0, 1000.0 / 60, 10) - 1000.0 / 120) < 0.001, "Active 60 FPS desktop retries an empty acquisition between presentation deadlines");
Check(RenderingPolicy.NextEmptyDdaPoll(16, 0, 1000.0 / 60, 300) == 16, "Static desktop retains normal capture rate");
Check(RenderingPolicy.NextEmptyDdaPoll(33, 0, 1000.0 / 30, 10) == 33, "Low FPS presets retain their polling budget");
Check(RenderingPolicy.NextEmptyDdaPoll(1, 0, 1000.0 / 60, 10) == 1, "An empty retry cannot delay an earlier deadline");
Check(!RenderingPolicy.DeferWgc(false, true, RenderingPolicy.DdaPreferenceMs, RenderingPolicy.DdaPreferenceMs), "DXGI preference has a finite fallback deadline");
var adjacentA = new PixelRegion(0, 0, 1920, 1080);
var adjacentB = new PixelRegion(1920, 0, 3840, 1080);
var edgeWindow = new PixelRegion(1150, 200, 1850, 680);
var edgeCrop = RenderingPolicy.StableDdaRegion(edgeWindow, adjacentA, default, new[] { adjacentA, adjacentB }, new[] { adjacentA, adjacentB });
Check(edgeCrop.Right > 1920 && edgeCrop.Contains(edgeWindow), "Verified adjacent output is prefetched before crossing");
var edgeUnverified = RenderingPolicy.StableDdaRegion(edgeWindow, adjacentA, default, new[] { adjacentA }, new[] { adjacentA, adjacentB });
Check(edgeUnverified.Right <= 1920, "Never prefetch an unverified output");
var crossed = new PixelRegion(1220, 200, 1920, 680);
Check(RenderingPolicy.StableDdaRegion(crossed, adjacentA, edgeCrop, new[] { adjacentA, adjacentB }, new[] { adjacentA, adjacentB }) == edgeCrop, "Crossing uses the existing padded region");
Check(!RenderingPolicy.CoversDdaRegion(default, new[] { adjacentA }, new[] { adjacentA }, out _), "Empty region cannot be covered");
var largeA = new PixelRegion(0, 0, 3840, 2160);
var largeB = new PixelRegion(3840, 0, 7680, 2160);
var largeEdge = new PixelRegion(3000, 500, 3770, 1200);
Check(RenderingPolicy.StableDdaRegion(largeEdge, largeA, default, new[] { largeA, largeB }, new[] { largeA, largeB }).Right <= 3840, "Prefetch respects the combined desktop texture budget");
var offBottom = new PixelRegion(1200, 850, 1900, 1329);
Check(RenderingPolicy.CoversDdaRegion(offBottom, new[] { adjacentA }, new[] { adjacentA, adjacentB }, out bool outsideBottom) && outsideBottom, "Window below physical display retains visible DXGI pixels");
var offCrop = RenderingPolicy.StableDdaRegion(offBottom, adjacentA, default, new[] { adjacentA }, new[] { adjacentA, adjacentB });
Check(offCrop.Contains(offBottom), "Offscreen crop includes entire window for correct optical coordinates");
Check(!RenderingPolicy.CoversDdaRegion(new PixelRegion(1200, 1100, 1900, 1500), new[] { adjacentA }, new[] { adjacentA, adjacentB }, out _), "Completely invisible window does not produce a fake frame");
var belowDisplay = new PixelRegion(0, 1080, 1920, 2160);
Check(!RenderingPolicy.CoversDdaRegion(offBottom, new[] { adjacentA }, new[] { adjacentA, belowDisplay }, out _), "An actual unverified lower display cannot be filled");
Check(RenderingPolicy.CoversDdaRegion(offBottom, new[] { adjacentA, belowDisplay }, new[] { adjacentA, belowDisplay }, out _), "Verified lower display can be composed");
Check(!RenderingPolicy.NeedsGeometrySample(false, true, false, 16), "Stable window reuses physical geometry");
Check(RenderingPolicy.NeedsGeometrySample(true, true, false, 1) && RenderingPolicy.NeedsGeometrySample(false, true, true, 1), "Movement and animation bypass geometry cache");
Check(RenderingPolicy.NeedsGeometrySample(false, true, false, 100) && RenderingPolicy.NeedsGeometrySample(false, false, false, 1), "Watchdog and uninitialized geometry force sampling");
Check(!RenderingPolicy.CoversDdaRegion(adjacentB, new[] { adjacentA }, new[] { adjacentA, adjacentB }, out _), "Enumerating a connected display does not authorize capture there");
Check(RenderingPolicy.CoversDdaRegion(offBottom, new[] { adjacentA }, new[] { adjacentA }, out bool edgeFill) && edgeFill, "Physical edge fill remains available with just the launcher-verified display");
var motionCrop = RenderingPolicy.StableDdaRegion(stableRequired, stableDisplay, default, new[] { stableDisplay }, new[] { stableDisplay }, 180, 0);
Check(motionCrop.Right > stableRegion.Right && motionCrop.Contains(stableRequired), "Fast movement expands crop in its direction");
var predictedLeft = RenderingPolicy.PredictDdaCrop(new PixelRegion(1000, 100, 1600, 600), stableDisplay, -1000, 0);
Check(predictedLeft.Left == 488 && predictedLeft.Right == 1600, "Motion prediction is bounded and directional");
Check(RenderingPolicy.StableDdaRegion(edgeWindow, adjacentA, default, new[] { adjacentA }, new[] { adjacentA, adjacentB }, 1000, 0).Right <= 1920, "Prediction cannot cross an unverified physical display");
Check(RenderingPolicy.CanPrepareOutput(adjacentB, new[] { adjacentA }), "A connected output can reserve empty texture memory");
Check(!RenderingPolicy.CanPrepareOutput(largeB, new[] { largeA }), "Preparation obeys combined memory budget");
Check(!RenderingPolicy.CanPrepareOutput(new PixelRegion(7680, 0, 9600, 1080), new[] { adjacentA, adjacentB, belowDisplay, new PixelRegion(3840, 0, 5760, 1080) }), "Preparation obeys output count budget");
Check(RenderingPolicy.ShouldRecoverDda(true, true, 1, 0) && RenderingPolicy.ShouldRecoverDda(false, false, 500, 0), "Recover a stalled or previously working duplication once");
Check(!RenderingPolicy.ShouldRecoverDda(true, true, 1200, 1) && !RenderingPolicy.ShouldRecoverDda(false, true, 1, 0), "Persistent and initial unsupported failures are bounded");
Check(double.IsPositiveInfinity(RenderingPolicy.DdaRetryDeadline(16, 8, 1000.0 / 60, 10, false)), "No chain of retries within a nominal frame");
Check(Math.Abs(RenderingPolicy.DdaRetryDeadline(16, 0, 1000.0 / 60, 10, true) - 1000.0 / 120) < 0.001, "Retry is separate from the nominal capture deadline");
Check(RenderingPolicy.CanAcceptDdaPacket(1, 1, stableRegion, stableRequired), "A covering packet is accepted");
Check(!RenderingPolicy.CanAcceptDdaPacket(1, 2, stableRegion, stableRequired), "An obsolete generation is rejected");
Check(!RenderingPolicy.CanAcceptDdaPacket(1, 1, stableRegion, new PixelRegion(1800, 0, 2000, 200)), "A non-covering packet is rejected");
var physicalScope = new[] { adjacentA, adjacentB, belowDisplay };
var trialScope = RenderingPolicy.SelectDdaOutputs(new[] { adjacentA }, new[] { adjacentA, adjacentB }, physicalScope, true, true);
Check(trialScope.SequenceEqual(new[] { adjacentA, adjacentB }), "Adapter-wide trial includes compatible outputs only after actual launcher proof");
var firstCrossing = new PixelRegion(1800, 200, 2500, 680);
Check(RenderingPolicy.CoversDdaRegion(firstCrossing, trialScope, physicalScope, out _), "Eligible adjacent output does not require a separate first-visit reset");
Check(!RenderingPolicy.CoversDdaRegion(firstCrossing, new[] { adjacentA }, physicalScope, out _), "Strict per-output mode still rejects an unproven crossing");
Check(RenderingPolicy.SelectDdaOutputs(new[] { adjacentA }, new[] { adjacentA, adjacentB }, physicalScope, false, true).SequenceEqual(new[] { adjacentA }), "Strict scope retains actual proof only");
Check(RenderingPolicy.SelectDdaOutputs(Array.Empty<PixelRegion>(), new[] { adjacentA, adjacentB }, physicalScope, true, true).Length == 0, "Enumeration never substitutes for the initial real launcher marker proof");
Check(RenderingPolicy.SelectDdaOutputs(new[] { adjacentA }, new[] { adjacentA, adjacentB }, physicalScope, true, false).Length == 0, "A device reset invalidates scope");
Check(RenderingPolicy.SelectDdaOutputs(new[] { adjacentA }, new[] { adjacentA, adjacentB }, new[] { adjacentA }, true, true).SequenceEqual(new[] { adjacentA }), "Disconnected outputs cannot remain eligible");
Check(!RenderingPolicy.CoversDdaRegion(offBottom, trialScope, physicalScope, out _), "Incompatible physical output still prevents DXGI composition");
var fixedCrop = RenderingPolicy.FitSnapshotCrop(new PixelRegion(10, 10, 710, 489), 24, primary);
Check(fixedCrop == new PixelRegion(0, 0, 748, 527), "Snapshot padding shifts at edge without changing texture size");
Check(RenderingPolicy.FitSnapshotCrop(new PixelRegion(1220, 601, 1920, 1080), 24, primary) == new PixelRegion(1172, 553, 1920, 1080), "Opposite edge retains size and window coverage");
Check(RenderingPolicy.FitSnapshotCrop(new PixelRegion(-10, 0, 700, 479), 24, primary).IsEmpty, "Crop cannot invent uncaptured pixels");
Check(RenderingPolicy.FitSnapshotCrop(new PixelRegion(0, 0, 700, 479), 24, new PixelRegion(0, 0, 700, 479)) == new PixelRegion(0, 0, 700, 479), "Narrow snapshot uses available size");
Check(RenderingPolicy.AdaptiveDdaInterval(60, 700, 500, false) == 1000.0 / 30, "Static stable desktop reduces capture polling");
Check(RenderingPolicy.AdaptiveDdaInterval(60, 700, 10, false) == 1000.0 / 60 && RenderingPolicy.AdaptiveDdaInterval(60, 700, 500, true) == 1000.0 / 60, "Movement and first frame retain full polling cadence");
Check(RenderingPolicy.AdaptiveDdaInterval(15, 700, 500, false) == 1000.0 / 15, "Adaptive polling respects lower preset");
Check(RenderingPolicy.CanDirectDdaRoi(adjacentA, edgeWindow), "Small contained ROI is eligible");
Check(!RenderingPolicy.CanDirectDdaRoi(adjacentA, adjacentA) && !RenderingPolicy.CanDirectDdaRoi(adjacentA, new PixelRegion(1850,200,2000,400)), "Full output and seam use compositor");
Check(!RenderingPolicy.CanWarmDdaFrame(adjacentB, new PixelRegion(100,100,500,500), trialScope, 0), "Distant outputs do not warm");
Check(RenderingPolicy.CanWarmDdaFrame(adjacentB, edgeWindow, trialScope, 0) && !RenderingPolicy.CanWarmDdaFrame(adjacentB, firstCrossing, trialScope, 0), "Warm only inactive eligible outputs");
Check(!RenderingPolicy.CanWarmDdaFrame(adjacentB, edgeWindow, new[] { adjacentA }, 0) && !RenderingPolicy.CanWarmDdaFrame(adjacentB, edgeWindow, trialScope, 3), "Ineligible and repeatedly unavailable outputs are not warmed");
Check(RenderingPolicy.CanReusePrivateOptical(true, false, false, false, false, false, 0.1f, 0.1f), "Unchanged deferred optical frame is reused");
Check(!RenderingPolicy.CanReusePrivateOptical(true, false, true, false, false, false, 0.1f, 0.1f) && !RenderingPolicy.CanReusePrivateOptical(true, false, false, false, false, false, 0.1f, 0.2f), "New background or animation invalidates pending optical frame");
Check(RenderingPolicy.CanRetainDdaAllocations(true, new IntPtr(1), new IntPtr(1)), "Same device may retain allocations");
Check(!RenderingPolicy.CanRetainDdaAllocations(false, new IntPtr(1), new IntPtr(1)) &&
    !RenderingPolicy.CanRetainDdaAllocations(true, new IntPtr(1), new IntPtr(2)) &&
    !RenderingPolicy.CanRetainDdaAllocations(true, IntPtr.Zero, IntPtr.Zero), "Invalidation and device change cannot retain allocations");
Check(!RenderingPolicy.CanReusePrivateOptical(true, true, false, false, false, false, 0.1f, 0.1f) &&
    !RenderingPolicy.CanReusePrivateOptical(true, false, false, true, false, false, 0.1f, 0.1f), "Resize and settings invalidate deferred work");
var compact = RenderingPolicy.CompactDdaRegion(new PixelRegion(100, 100, 800, 579), adjacentA, 24, trialScope, physicalScope);
Check(compact == new PixelRegion(76, 76, 824, 603), "Settled capture includes only shader padding");
Check(adjacentA.Contains(RenderingPolicy.CompactDdaRegion(edgeWindow, adjacentA, 24, trialScope, physicalScope)), "Settled single-display capture avoids adjacent output");
Check(RenderingPolicy.CompactDdaRegion(firstCrossing, adjacentA, 24, trialScope, physicalScope).Contains(firstCrossing), "Compact cross-display crop retains coverage");
Check(RenderingPolicy.PrimaryDdaOutput(firstCrossing, new[] { adjacentA, adjacentB }) == 1, "Wait on majority output only");
Check(RenderingPolicy.DdaFrameWaitMs(true, 60, 100, false) == 2 && RenderingPolicy.DdaFrameWaitMs(true, 30, 100, false) == 0 &&
    RenderingPolicy.DdaFrameWaitMs(true, 60, 0, false) == 0 && RenderingPolicy.DdaFrameWaitMs(true, 60, 100, true) == 0, "Bounded waits only during stable active capture");
Check(Math.Abs(RenderingPolicy.NextFrameDrivenDeadline(100, 101, 60) - (100 + 1000.0 / 120)) < .001 &&
    RenderingPolicy.NextFrameDrivenDeadline(100, 115, 60) == 115, "Frame-driven scheduler bounds attempt rate and skips missed deadlines");
var uv = RenderingPolicy.CropUv(new PixelRegion(100, 100, 300, 200), new PixelRegion(0, 0, 400, 400));
Check(uv == (.25f, .25f, .5f, .25f), "Direct shader crop maps to correct source coordinates");
var intervals = new FrameIntervalStats();
foreach (var ms in new[] { 10d, 16, 20, 40, 100 }) intervals.Add(ms);
var sample = intervals.Take();
Check(sample.Count == 5 && sample.P50 == 20 && sample.P95 == 100 && sample.P99 == 100 && sample.Over33 == 2 && sample.Over50 == 1, "Frame interval percentiles and missed frame budgets");
Check(intervals.Take().Count == 0, "Timing window resets");
Check(RenderingPolicy.NextDdaPublication(1000, 999, 60000, 60) == 2000 &&
    RenderingPolicy.NextDdaPublication(1000, 3005, 60000, 60) == 4000, "Absolute publication phase tolerates jitter and skips missed slots");
Check(RenderingPolicy.CompactDdaRegion(new PixelRegion(1200, 200, 1910, 680), adjacentA, 24, trialScope, physicalScope).Right > 1920, "Compact crop preserves optical padding across an eligible seam");
Check(!RenderingPolicy.CompositionAssistDue(16, 16, 60) && RenderingPolicy.CompositionAssistDue(24, 24, 60) &&
    !RenderingPolicy.CompositionAssistDue(24, 5, 60) && !RenderingPolicy.TimerAfterAssistDue(5, 60) &&
    RenderingPolicy.TimerAfterAssistDue(16, 60), "Timer owns cadence; only late compositor assistance suppresses a duplicate tick");
int leaseReleaseCount = 0;
var retained = new RetainedResource<object>(new object(), _ => leaseReleaseCount++);
var reader1 = retained.Acquire()!; var reader2 = retained.Acquire()!;
retained.ReleaseOwner(); retained.ReleaseOwner();
Check(leaseReleaseCount == 0 && retained.OwnerValue == null && retained.Acquire() == null, "Owner retirement prevents new readers without recycling active leases");
reader1.Dispose(); reader1.Dispose(); Check(leaseReleaseCount == 0, "One remaining reader prevents recycling");
reader2.Dispose(); Check(leaseReleaseCount == 1, "Last reader releases exactly once");
var rolling = new FrameIntervalStats();
for (int i = 0; i < 256; i++) rolling.Add(100);
rolling.Add(10); var roll = rolling.Take(out var retainedIntervals, out bool intervalsTruncated);
Check(intervalsTruncated && retainedIntervals.Length == 256 && rolling.Take(out _, out bool nextTruncated).Count == 0 && !nextTruncated,
    "Interval overflow is reported and reset for the next window");
Check(roll.Count == 256 && roll.Over50 == 255, "Rolling latency sample counts only retained values");
Check(ToggleCommand.TryParse("asyncgpu", "asyncgpu", out var toggleTarget) && toggleTarget == null &&
    ToggleCommand.Resolve(false, toggleTarget), "Bare command toggles current value");
Check(ToggleCommand.TryParse("asyncgpu on", "asyncgpu", out var onTarget) && onTarget == true &&
    ToggleCommand.Resolve(true, onTarget), "Explicit ON is idempotent");
Check(ToggleCommand.TryParse("uiprof off", "uiprof", out var offTarget) && offTarget == false &&
    !ToggleCommand.Resolve(true, offTarget), "Explicit OFF is idempotent");
Check(!ToggleCommand.TryParse("asyncgpu maybe", "asyncgpu", out _) &&
    !ToggleCommand.TryParse("ddafast", "dda", out _), "Invalid and prefix commands never mutate a different setting");
Check(RenderingPolicy.AdaptivePrimaryWait(12, 12, 16.7, false) == 2 &&
    RenderingPolicy.AdaptivePrimaryWait(12, 3, 33, false) == 2 &&
    RenderingPolicy.AdaptivePrimaryWait(12, 3, 33, true) == 1 &&
    RenderingPolicy.AdaptivePrimaryWait(0, 3, 33, false) == 0, "Primary wait follows measured cadence and caps seam waits");
Check(!RenderingPolicy.SecondaryPollDue(adjacentB, edgeWindow, edgeWindow, edgeWindow, edgeWindow, true, 10, 60) &&
    RenderingPolicy.SecondaryPollDue(adjacentB, edgeWindow, edgeWindow, edgeWindow, edgeWindow, true, 34, 60), "Padding-only neighbor uses bounded reduced cadence");
Check(RenderingPolicy.SecondaryPollDue(adjacentB, firstCrossing, edgeWindow, firstCrossing, edgeWindow, true, 1, 60) &&
    RenderingPolicy.SecondaryPollDue(adjacentB, edgeWindow, edgeWindow, edgeWindow, edgeWindow, false, 1, 60), "Crossing, geometry change and missing first frame bypass reduced cadence");
Check(RenderingPolicy.PreferMergedCopy(100, 120, 2) && !RenderingPolicy.PreferMergedCopy(100, 300, 2), "Coalesce nearby GPU copies only");
Check(RenderingPolicy.CanUseMonitorWgc(true, true, true, true) && !RenderingPolicy.CanUseMonitorWgc(true, false, true, true) &&
    !RenderingPolicy.CanUseMonitorWgc(true, true, false, true), "Monitor WGC requires confirmed affinity and one display");
using (var views = new ResourceViewCache<ViewCacheTestProbe>(2, 100))
{
    var firstView = views.Get(new IntPtr(1), 40, () => new ViewCacheTestProbe());
    var reusedView = views.Get(new IntPtr(1), 40, () => throw new Exception("SRV recreated"));
    Check(ReferenceEquals(firstView, reusedView) && views.Hits == 1, "Native identity reuses view");
    var secondView = views.Get(new IntPtr(2), 40, () => new ViewCacheTestProbe());
    views.Get(new IntPtr(3), 40, () => new ViewCacheTestProbe());
    Check(firstView.Disposed && !secondView.Disposed, "Bounded view cache evicts least recent resource");
}
var legacyOff = System.Text.Json.JsonSerializer.Deserialize<PluginSettings>("{\"DdaLowLatency\":false}")!;
Check(!legacyOff.DdaWait && !legacyOff.DdaCompact && !legacyOff.DdaDirect, "Legacy disabled configuration preserved");
var legacyOn = System.Text.Json.JsonSerializer.Deserialize<PluginSettings>("{\"DdaLowLatency\":true}")!;
Check(!legacyOn.DdaWait && legacyOn.DdaCompact && legacyOn.DdaDirect, "Positive wait becomes opt-in; crop and direct preserved");
legacyOff.DdaDirect = true;
Check(!legacyOff.DdaWait && !legacyOff.DdaCompact && legacyOff.DdaDirect, "Independent direct sampling");
legacyOff.SetDdaOptimizations(true);
Check(legacyOff.AllDdaOptimizations, "Master ON enables all options");
legacyOff.SetDdaOptimizations(false);
Check(!legacyOff.DdaWait && !legacyOff.DdaCompact && !legacyOff.DdaDirect, "Master OFF disables all");
var bench = new PerformanceBenchmark(0);
Check(!bench.Add(5000, 1, 60, 60, (60,16,17,20,0,0)), "Warmup excludes partial interval");
for (int i = 6; i < 25; i++) Check(!bench.Add(i*1000, 1, 50, 45, (50,16,20,33,1,0)), "Benchmark waits for full measurement");
Check(bench.Add(25000, 1, 50, 45, (50,16,20,33,1,0)) && bench.Summary().Contains("optical=50"), "Benchmark summarizes completed measurement");
bench.MarkFallback();
Check(bench.Summary().Contains("fallback=True"), "Benchmark records fallback instead of attributing sync performance to async");
Check(bench.Advance(25000) && bench.Current.Name == "crop" && bench.Summary().Contains("fallback=False"), "Benchmark advances and resets per-mode flags");
var mixed = System.Text.Json.JsonSerializer.Deserialize<PluginSettings>("{\"DdaLowLatency\":false,\"DdaDirectOverride\":true,\"DdaCompactOverride\":true}")!;
Check(!mixed.DdaWait && mixed.DdaDirect && mixed.DdaCompact, "Mixed persisted options retain independent settings");
var pausedBench = new PerformanceBenchmark(0);
Check(!pausedBench.Add(6000, 1, 50, 40, (50,16,20,33,1,0)), "Partial benchmark recorded");
pausedBench.Pause();
Check(!pausedBench.Add(100000, 94, 999, 999, (1,1,1,1,0,0)) && pausedBench.MeasuredSeconds == 1, "Hidden time never enters benchmark");
pausedBench.Resume(100000);
Check(pausedBench.Index == 0 && pausedBench.MeasurementRemaining == 19 && pausedBench.WarmupRemaining(100000) == 5, "Resume keeps stage progress and rewarms");
Check(!pausedBench.Add(104000, 1, 999, 999, (1,1,1,1,0,0)) && pausedBench.MeasuredSeconds == 1, "Resume warmup excluded");
Check(!pausedBench.Add(106000, 1, 50, 40, (50,16,20,33,1,0)) && pausedBench.MeasuredSeconds == 2, "Resume continues measured time");
pausedBench.RestartStage(110000);
Check(pausedBench.Index == 0 && pausedBench.MeasuredSeconds == 0 && pausedBench.MeasurementRemaining == 20 && pausedBench.WarmupRemaining(110000) == 5, "Relocation restarts only incomplete stage");
var movedBench = new PerformanceBenchmark(0);
for (int i = 6; i <= 25; i++) movedBench.Add(i*1000, 1, 50, 45, (50,16,20,33,1,0));
movedBench.CompleteStage();
movedBench.Advance(25000);
movedBench.Add(31000, 1, 40, 35, (40,16,20,33,1,0));
movedBench.MarkFallback();
movedBench.Pause();
movedBench.RestartStage(32000);
Check(movedBench.Paused && movedBench.Index == 1 && movedBench.MeasuredSeconds == 0 && movedBench.Summary().Contains("fallback=False"), "Relocation preserves completed stage index and clears partial data");
Check(PerformanceBenchmark.MatchesQuery(" LG benchmark ", "lg benchmark") &&
    !PerformanceBenchmark.MatchesQuery("lg be", "lg benchmark") &&
    !PerformanceBenchmark.MatchesQuery("", "lg benchmark"), "Exact active command detects query erasure");
Check(PerformanceBenchmark.DecideQuery(false, false, false, false, false) == PerformanceBenchmark.QueryAction.Pause, "Hidden query clearing pauses instead of cancelling");
Check(PerformanceBenchmark.DecideQuery(true, false, true, false, false) == PerformanceBenchmark.QueryAction.Wait, "Reopen with cleared query remains paused");
Check(PerformanceBenchmark.DecideQuery(true, true, true, false, false) == PerformanceBenchmark.QueryAction.Wait &&
    PerformanceBenchmark.DecideQuery(true, true, true, true, false) == PerformanceBenchmark.QueryAction.Resume, "Reopen does not resume without explicit request");
Check(PerformanceBenchmark.DecideQuery(true, false, false, false, false) == PerformanceBenchmark.QueryAction.Pause, "Erasing visible active query pauses");
Check(PerformanceBenchmark.DecideQuery(true, false, false, true, false) == PerformanceBenchmark.QueryAction.Wait &&
    PerformanceBenchmark.DecideQuery(true, false, false, true, true) == PerformanceBenchmark.QueryAction.Cancel, "Canonical query selection has bounded wait");
Check(CommandRoute.Parse("settings").Scope == CommandScope.Settings && CommandRoute.Parse("settings ddadirect on").Term == "ddadirect on" &&
    CommandRoute.Parse("settings ddadirect on").SettingCommand("ddadirect") == "settings ddadirect", "Grouped settings route");
Check(CommandRoute.Parse(" test   benchmark full repeat ").Scope == CommandScope.Test &&
    CommandRoute.Parse("test benchmark full repeat").Term == "benchmark full repeat" &&
    CommandRoute.Parse("benchmark").Scope == CommandScope.Legacy && CommandRoute.Parse("").Scope == CommandScope.Root, "Test namespace and legacy compatibility");
var repeatedBench = new PerformanceBenchmark(0, 2);
Check(repeatedBench.TotalStages == 22 && repeatedBench.Remaining(0) == 550, "Two-cycle duration and stage count");
for (int stage = 0; stage < repeatedBench.TotalStages; stage++)
{
    double start = repeatedBench.StartedAt;
    bool best = repeatedBench.Current.Name == "direct";
    for (int second = 6; second <= 25; second++)
        repeatedBench.Add(start + second * 1000, 1, best ? 60 : 40, best ? 58 : 40, (60,16,20,33,best ? 0 : 10,0),
            metrics: new PerformanceBenchmark.WindowMetrics(best ? 58 : 40, best ? 2 : 0, best ? 60 : 40, 0, 0, 0, 0, 0, null, null, null, null, null, null, "WPF", "Original"));
    repeatedBench.CompleteStage();
    bool advanced = repeatedBench.Advance(start + 25000);
    if (stage == 10) Check(repeatedBench.Current.Name == "crop+direct+roi", "Second cycle reverses order");
    Check(advanced == (stage < repeatedBench.TotalStages - 1), "Repeated run advances exact stage count");
}
Check(repeatedBench.Recommendation().Contains("Recommended (not applied): direct"), "Complete repeated benchmark recommends best measured configuration");
var winningChoice = repeatedBench.BestChoice();
Check(winningChoice != null && winningChoice.Mode.Name == "direct", "Structured choice matches benchmark ranking");
Check(!new PluginSettings().ExperimentalDirectRoi, "Direct ROI is explicitly opt-in");
var recommendedSettings = new PluginSettings { DdaAutoCrop = true, DdaSinglePoll = true, ExperimentalDirectRoi = true };
winningChoice!.Mode.ApplyTo(recommendedSettings, winningChoice.Sources);
Check(recommendedSettings.DdaDirect && !recommendedSettings.DdaCompact && !recommendedSettings.DdaAutoCrop && !recommendedSettings.DdaSinglePoll && !recommendedSettings.ExperimentalDirectRoi, "Apply exact measured flags without automatic crop");
Check(new PerformanceBenchmark(0).BestChoice() == null, "Incomplete benchmark has no applicable choice");
var missingSources = new PerformanceBenchmark(0, optics: true);
for (int stage = 0; stage < missingSources.TotalStages; stage++)
{
    double started = missingSources.StartedAt;
    for (int second = 6; second <= 25; second++)
        missingSources.Add(started + second * 1000, 1, 60, 60, (60,16,20,33,0,0));
    missingSources.CompleteStage(); missingSources.Advance(started + 25000);
}
Check(missingSources.BestChoice() == null, "Submission-only metrics cannot generate a recommendation without distinct source evidence");
Check(double.IsPositiveInfinity(RenderingPolicy.DdaRetryDeadline(16, 0, 16, 10, true, true)) &&
    RenderingPolicy.DdaRetryDeadline(16, 0, 16, 10, true, false) == 8, "Single poll disables only intermediate retries");
string historyRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lg-bench-" + Guid.NewGuid().ToString("N"));
try
{
    Check(BenchmarkHistory.Save(historyRoot, "completed test") && BenchmarkHistory.Load(historyRoot) == "completed test", "Completed report persists independently");
    Check(BenchmarkHistory.Save(historyRoot, "next complete") && BenchmarkHistory.Load(historyRoot) == "next complete", "Completed report replaced atomically");
    var export = new BenchmarkHistory.Export(1, DateTimeOffset.UtcNow, "test", "compact", 500, 500, 1, false,
        "test recommendation", System.Diagnostics.Stopwatch.Frequency, movedBench.Measurements);
    Check(BenchmarkHistory.SaveExport(historyRoot, export) &&
        System.IO.File.ReadAllText(System.IO.Path.Combine(historyRoot, "last-benchmark.csv")).Contains("displayed_fps") &&
        System.IO.File.ReadAllText(System.IO.Path.Combine(historyRoot, "last-benchmark.json")).Contains("QpcFrequency"),
        "Machine-readable export is present and does not invent scanout FPS");
    string context = BenchmarkHistory.ContextKey(new PluginSettings(), false);
    Check(BenchmarkHistory.SaveSession(historyRoot, context, true, new PixelRegion(0,0,500,500),
        new PixelRegion(0,0,500,500), new PixelRegion(0,0,1920,1080), 1, false, "stage report", movedBench), "Session checkpoint saved");
    var saved = BenchmarkHistory.LoadSession(historyRoot);
    var restored = PerformanceBenchmark.Restore(saved?.State, 90000);
    Check(saved?.Full == true && restored?.Paused == true && restored.Index == 1 && restored.WarmupRemaining(90000) == 5,
        "Persisted session restores paused, with completed stage and fresh warmup");
    Check(PerformanceBenchmark.Restore(movedBench.CaptureCheckpoint() with { Index = 999 }, 0) == null, "Reject corrupt stage index");
    var recommendation = BenchmarkHistory.CreateRecommendation(context, winningChoice!);
    Check(BenchmarkHistory.SaveRecommendation(historyRoot, recommendation) &&
        BenchmarkHistory.LoadRecommendation(historyRoot) is { } persisted &&
        BenchmarkHistory.ChoiceOf(persisted).Mode == winningChoice!.Mode, "Recommendation persists separately");
    Check(BenchmarkHistory.ClearSession(historyRoot) && BenchmarkHistory.LoadSession(historyRoot) == null &&
        BenchmarkHistory.LoadRecommendation(historyRoot) != null && BenchmarkHistory.Load(historyRoot) == "next complete",
        "Discarding a session retains last report and recommendation");
    var writer = new BenchmarkCheckpointWriter(historyRoot, _ => { });
    writer.Publish(saved);
    writer.Publish(null);
    Check(writer.Flush(TimeSpan.FromSeconds(5)) && BenchmarkHistory.LoadSession(historyRoot) == null,
        "Stop supersedes queued checkpoints without resurrection");
    writer.Publish(saved);
    Check(writer.Flush(TimeSpan.FromSeconds(5)) && BenchmarkHistory.LoadSession(historyRoot) != null,
        "New checkpoint after stop can be persisted");
    var changedSettings = new PluginSettings { DdaSinglePoll = true };
    Check(BenchmarkHistory.ContextKey(changedSettings, false) == context, "Measured flags do not invalidate context");
    changedSettings.BlurRadius += 1;
    Check(BenchmarkHistory.ContextKey(changedSettings, false) != context, "Different optics invalidate context");
}
finally { if (System.IO.Directory.Exists(historyRoot)) System.IO.Directory.Delete(historyRoot, true); }
var gpuGate = new GpuAccessGate();
using (var entered = new ManualResetEventSlim())
using (var release = new ManualResetEventSlim())
{
    var gateWorker = Task.Run(() => { using var hold = gpuGate.EnterWorker(); entered.Set(); release.Wait(); });
    Check(entered.Wait(2000), "Worker entered GPU gate");
    try { using var attempt = gpuGate.TryEnterUi(); Check(!attempt.Acquired, "UI never waits behind a blocked worker"); }
    finally { release.Set(); gateWorker.GetAwaiter().GetResult(); }
    using var readyGate = gpuGate.TryEnterUi(); Check(readyGate.Acquired, "UI recovers after native call returns");
}
Check(RenderingPolicy.AsyncFrameFresh(20, 16) && RenderingPolicy.AsyncFrameFresh(70, 45) &&
    !RenderingPolicy.AsyncFrameFresh(76, 0) && !RenderingPolicy.AsyncFrameFresh(20, 51) &&
    !RenderingPolicy.AsyncFrameFresh(double.NaN, 0), "Async accepts bounded two-refresh lag and rejects stale ready frames");
Check(RenderingPolicy.AsyncNeedsSyncRefresh(150, 150) && !RenderingPolicy.AsyncNeedsSyncRefresh(149, 150) &&
    !RenderingPolicy.AsyncNeedsSyncRefresh(300, 149), "Async sync refresh prevents indefinitely held stale frame");
Check(RenderingPolicy.RoiMetadataCanSkip(1, true) && !RenderingPolicy.RoiMetadataCanSkip(2, true) &&
    !RenderingPolicy.RoiMetadataCanSkip(1, false), "ROI skips only primed single-frame metadata");
Check(RenderingPolicy.DeferSupersededCapture(true, 100, 16.7) && !RenderingPolicy.DeferSupersededCapture(false, 100, 16.7) &&
    !RenderingPolicy.DeferSupersededCapture(true, 20, 16.7) && !RenderingPolicy.DeferSupersededCapture(true, 250, 16.7), "Bounded producer pressure relief only during pending mailbox and delayed UI");
Check(RenderingPolicy.PreferAutomaticCrop(new PixelRegion(0,0,1000,800), new PixelRegion(0,0,700,400), 300) &&
    !RenderingPolicy.PreferAutomaticCrop(new PixelRegion(0,0,1000,800), new PixelRegion(0,0,700,400), 100) &&
    !RenderingPolicy.PreferAutomaticCrop(new PixelRegion(0,0,1000,800), new PixelRegion(0,0,950,800), 300), "Auto crop requires settled geometry and material reduction");
var perfSettings = new PluginSettings { RefreshFps = 45, BlurRadius = 13, TintOpacity = .33, ExperimentalAsyncOptical = true, ExperimentalDirectRoi = true };
perfSettings.ApplyBalancedDxgi();
Check(perfSettings.BackgroundSource == BackgroundSourceMode.Auto && perfSettings.DdaCompact && perfSettings.DdaDirect &&
    perfSettings.DdaSinglePoll && perfSettings.ExperimentalOptimizedOptics && !perfSettings.DdaWait &&
    !perfSettings.ExperimentalAsyncOptical && !perfSettings.ExperimentalDirectRoi && perfSettings.RefreshFps == 45 &&
    perfSettings.BlurRadius == 13 && perfSettings.TintOpacity == .33, "Balanced profile preserves appearance and refresh target");
var roiDisplay = new PixelRegion(1910,1080,3830,2160);
var roiRequired = new PixelRegion(2729,1364,3797,1561);
var roiGapCrop = new PixelRegion(2693,1328,3833,1597);
var roiLocal = RenderingPolicy.DirectRoiCrop(roiRequired, roiGapCrop, roiDisplay, 36, new[] { roiDisplay }, new[] { roiDisplay });
Check(roiDisplay.Contains(roiLocal) && roiLocal.Contains(roiRequired) && RenderingPolicy.CanDirectDdaRoi(roiDisplay, roiLocal), "Direct ROI shifts optical padding away from desktop gap");
var roiNeighbor = new PixelRegion(3830,1080,5750,2160);
Check(RenderingPolicy.DirectRoiCrop(roiRequired, roiGapCrop, roiDisplay, 36, new[] { roiDisplay, roiNeighbor }, new[] { roiDisplay, roiNeighbor }) == roiGapCrop, "Direct ROI never replaces actual adjacent display pixels");
Check(RenderingPolicy.DirectRoiCrop(roiRequired, roiGapCrop, roiDisplay, 36, Array.Empty<PixelRegion>(), new[] { roiDisplay }) == roiGapCrop, "ROI requires verified display");
Check(RenderingPolicy.PreflightPresentation(false,true,2) && !RenderingPolicy.PreflightPresentation(false,true,1) &&
    !RenderingPolicy.PreflightPresentation(true,true,10) && !RenderingPolicy.PreflightPresentation(false,false,10), "Preflight only after contention with a steady existing surface");
Check(!RenderingPolicy.YieldToCompositor(0) && !RenderingPolicy.YieldToCompositor(1) && RenderingPolicy.YieldToCompositor(2), "Pulse yields to WPF only after repeated lease contention");
foreach (var profile in new[] { "key", "smoke" })
{
    var shortRun = new PerformanceBenchmark(0, quick: true, screening: profile);
    int count = profile == "key" ? 12 : 4;
    int seconds = profile == "key" ? 9 : 7;
    int duration = count * (3 + seconds);
    Check(shortRun.TotalStages == count && shortRun.Remaining(0) == duration &&
        shortRun.LimitSeconds == (profile == "key" ? 180 : 60), "Short profile schedule and deadline");
    Check(shortRun.TimerStatus(0, false, true, shortRun.LimitSeconds * 1000).Contains(PerformanceBenchmark.FormatDuration(duration)), "Short timer shows total");
    var names = new List<string>();
    for (int stage = 0; stage < count; stage++)
    {
        double start = stage * (3 + seconds) * 1000d;
        names.Add(shortRun.Current.Name);
        var options = new PluginSettings { BackgroundSource = BackgroundSourceMode.WindowGraphicsCapture };
        shortRun.ApplyCurrentTo(options);
        if (shortRun.CurrentOptics)
            Check(options.DdaDirect && options.DdaSinglePoll && options.BackgroundSource == BackgroundSourceMode.Auto &&
                options.ExperimentalOptimizedOptics == shortRun.Current.OptimizedOptics, "Matched optics use identical capture settings");
        Check(!shortRun.Add(start + 3000, 1, 50, 45, (50,16,20,33,1,0)), "Warmup excluded");
        for (int shortTick = 1; shortTick <= seconds; shortTick++)
            Check(shortRun.Add(start + (3 + shortTick) * 1000, 1, 50, 45, (50,16,20,33,1,0)) == (shortTick == seconds), "Short stage retains full measurement window");
        shortRun.CompleteStage();
        if (stage < count - 1)
        {
            Check(shortRun.Advance(start + (3 + seconds) * 1000), "Short stage advances");
            var restoredShort = PerformanceBenchmark.Restore(shortRun.CaptureCheckpoint(), 0);
            Check(restoredShort?.ScreeningProfile == profile && restoredShort.Index == stage + 1 &&
                restoredShort.TotalStages == count && restoredShort.Paused, "Short checkpoint retains profile");
        }
    }
    Check(names.Distinct().Count() == count && names[0] == "baseline" && names[^1] == "baseline-repeat" &&
        shortRun.Remaining(duration * 1000) == 0 && shortRun.BestChoice() == null, "Short screening repeats baseline and never auto-applies");
    Check(PerformanceBenchmark.Restore(shortRun.CaptureCheckpoint() with { Screening = "invalid" }, 0) == null, "Unknown profile rejected");
}
{
    var comparisonMode = PerformanceBenchmark.Modes[0];
    var comparisonWindow = new PerformanceBenchmark.WindowMetrics(90, 0, 90, 0, 0, 0, 0, 0, 100, null, null, null, null, null, "WPF", "Original");
    var comparisonStage = new PerformanceBenchmark.Measurement(comparisonMode, 10, 10, 30, 90, 0, false, null,
        P99: 40, Seconds: 9, Actual: "DXGI", StagePercentiles: true, Windows: new[] { comparisonWindow });
    var comparisonRepeat = comparisonStage with { Mode = comparisonMode with { Name = "baseline-repeat" }, P95 = 33 };
    var previousReport = new BenchmarkHistory.Export(1, DateTimeOffset.UtcNow, "old", "key-compact", 500, 300, 1, false,
        "", 1000, new[] { comparisonStage, comparisonRepeat }, WarmupSeconds: 3, MeasurementSeconds: 9, PlannedStages: 2, WorkloadKey: "test");
    var currentReport = previousReport with { PluginVersion = "new", Stages = new[] { comparisonStage with { P95 = 27 }, comparisonRepeat } };
    Check(BenchmarkHistory.BaselineDrift(previousReport).Contains("+10.0%"), "Repeated baseline reports drift");
    Check(BenchmarkHistory.Compare(currentReport, previousReport).Contains("P95 -10.0%"), "Comparable run reports stage delta");
    Check(BenchmarkHistory.Compare(currentReport with { WorkloadKey = "other" }, previousReport).Contains("unavailable"), "Changed workload rejects comparison");
    Check(BenchmarkHistory.Compare(currentReport with { Relocated = true }, previousReport).Contains("unavailable"), "Relocated report rejects comparison");
    Check(BenchmarkHistory.Compare(currentReport with { Stages = new[] { comparisonStage with { Fallback = true }, comparisonRepeat } }, previousReport)
        .Split(Environment.NewLine).All(line => !line.StartsWith("baseline:")), "Fallback stage excluded from comparison");
}
{
    var rankRun = new PerformanceBenchmark(0, quick: true, screening: "key");
    for (int stageIndex = 0; stageIndex < rankRun.TotalStages; stageIndex++)
    {
        bool roi = rankRun.Current.Name == "crop+direct+roi";
        bool baseMode = rankRun.Current.Name.StartsWith("baseline", StringComparison.Ordinal);
        for (int keyTick = 1; keyTick <= 9; keyTick++)
        {
            var keyIntervals = Enumerable.Repeat(roi ? 35d : 50d, 25).ToArray();
            var keyAges = Enumerable.Repeat(40d, 25).ToArray();
            rankRun.Add(stageIndex * 12000 + (3 + keyTick) * 1000, 1, 25, 24,
                (25, 20, roi ? 35 : 50, roi ? 35 : 50, 5, 0), sourceAgeP95: 40,
                backend: "DuplicateOutput / DXGI", rawIntervals: keyIntervals, rawAges: keyAges,
                metrics: new PerformanceBenchmark.WindowMetrics(24, 1, 25, 0, 0, 0, 0, 0, 800, null, null, null, null, null,
                    "WPF", "Original", CaptureBytes: roi ? 15*1048576 : 300*1048576, DirectRoiFrames: roi ? 24 : 0));
        }
        if (!roi && !baseMode) rankRun.MarkFallback("synthetic rejected mode");
        rankRun.CompleteStage();
        if (stageIndex < rankRun.TotalStages - 1) rankRun.Advance((stageIndex+1)*12000);
    }
    var keyChoice = rankRun.BestChoice();
    Check(keyChoice is { Key: true, Mode.Name: "crop+direct+roi" } && rankRun.Ranking().Contains("crop+direct+roi"), "Key ranks measured valid ROI against stable baseline");
    var keySettings = new PluginSettings { ExperimentalOptimizedOptics = true, BackgroundSource = BackgroundSourceMode.WindowGraphicsCapture };
    var beforeKey = keySettings.Copy();
    keyChoice!.ApplyTo(keySettings);
    Check(keySettings.ExperimentalDirectRoi && keySettings.ExperimentalDdaExclusion && !keySettings.ExperimentalOptimizedOptics &&
        keySettings.BackgroundSource == BackgroundSourceMode.Auto, "Key applies exact capture and optics combination");
    keySettings.CopyBenchmarkOptionsFrom(beforeKey);
    Check(BenchmarkHistory.ContextKey(keySettings, false, quick: true) == BenchmarkHistory.ContextKey(beforeKey, false, quick: true), "Rollback restores exact options");
    var pair = rankRun.RankKey().Take(2).Select(x => x.Mode.Name).ToArray();
    var confirmation = new PerformanceBenchmark(0, quick: true, screening: "confirm", confirmation: pair);
    Check(confirmation.TotalStages == 4 && confirmation.Remaining(0) == 48 && confirmation.Current.Name == pair[0], "Confirmation is ABBA with bounded time");
    Check(PerformanceBenchmark.Restore(confirmation.CaptureCheckpoint(), 0)?.ScreeningProfile == "confirm", "Confirmation pair persists");
}
var quickBench = new PerformanceBenchmark(0, quick: true);
Check(quickBench.TotalStages == 23 && quickBench.Remaining(0) == 322 && quickBench.MeasurementSeconds == 9 && PerformanceBenchmark.QuickLimitSeconds == 350, "Quick profile covers all 23 modes within six minutes nominally");
Check(quickBench.TimerStatus(0, false, true, 350000).StartsWith("Total ~05:22 · limit 05:50"), "Setup displays total and deadline");
Check(quickBench.TimerStatus(2000, true, false, 350000).StartsWith("Total ~05:20 · limit 05:48"), "Warmup counts down total");
Check(quickBench.TimerStatus(2000, false, false, 350000).StartsWith("Total ~05:22"), "Unapplied stage retains full warmup estimate");
var quickNames = new List<string>();
for (int stage = 0; stage < quickBench.TotalStages; stage++)
{
    double start = stage * 14000d;
    quickNames.Add(quickBench.Current.Name);
    Check(quickBench.CurrentSources == (stage >= 13 && stage < 21) && quickBench.CurrentOptics == (stage >= 21), "Quick stage uses its own profile");
    var quickSettings = new PluginSettings { BackgroundSource = BackgroundSourceMode.WindowGraphicsCapture, ExperimentalDdaExclusion = false };
    quickBench.ApplyCurrentTo(quickSettings);
    if (stage < 13) Check(quickSettings.BackgroundSource == BackgroundSourceMode.Auto && quickSettings.ExperimentalDdaExclusion, "Quick render mode requests verified DXGI");
    if (stage < 21) Check(quickSettings.ExperimentalOptimizedOptics == (stage is 11 or 12), "Only combined quick candidates request optimized optics");
    if (stage >= 21) Check(quickSettings.BackgroundSource == BackgroundSourceMode.WindowGraphicsCapture && !quickSettings.ExperimentalDdaExclusion, "Quick optics preserves original capture");
    for (int quickSample = 1; quickSample <= 9; quickSample++)
        Check(quickBench.Add(start + (5 + quickSample) * 1000, 1, 50, 45, (50,16,20,33,1,0)) == (quickSample == 9), "Quick stage has nine measured seconds after warmup");
    quickBench.CompleteStage();
    if (stage < 22) Check(quickBench.Advance(start + 14000), "Quick advances to next stage");
}
Check(quickBench.Remaining(322000) == 0 && quickBench.TimerStatus(322000, true, false, 350000) == "Total 00:00", "Completed quick timer reaches zero");
Check(quickNames.Distinct().Count() == 23 && quickBench.BestChoice() == null && quickBench.Recommendation().Contains("screening"), "Quick report does not rank incompatible groups or apply settings");
Check(PerformanceBenchmark.GeometryInvalid(false, true, true, 5000, 1) &&
    PerformanceBenchmark.GeometryInvalid(true, false, true, 5000, 1) &&
    PerformanceBenchmark.GeometryInvalid(true, true, false, 5000, 1) &&
    PerformanceBenchmark.GeometryInvalid(true, true, true, 400, 1), "Detect geometry and adapter changes independently of frame stalls");
Check(!PerformanceBenchmark.GeometryInvalid(true, true, true, 5000, 3.2), "A slow sampling interval alone is not geometry instability");
var quickRetry = new PerformanceBenchmark(0, quick: true);
for (int quickTick = 1; quickTick <= 9; quickTick++)
    quickRetry.Add((5 + quickTick) * 1000, 1, 50, 45, (50,16,20,33,1,0));
quickRetry.CompleteStage();
quickRetry.Advance(14000);
quickRetry.Add(20000, 1, 50, 45, (50,16,20,33,1,0));
quickRetry.RestartStage(21000);
Check(quickRetry.CompletedStages == 1 && quickRetry.Index == 1 && quickRetry.MeasuredSeconds == 0 &&
    !quickRetry.Paused && quickRetry.WarmupRemaining(21000) == 5, "Automatic retry restarts only the unstable quick stage without entering pause");
var quickPartial = new PerformanceBenchmark(0, quick: true);
quickPartial.Add(6000, 1, 50, 45, (50,16,20,33,1,0));
Check(quickPartial.Recommendation().StartsWith("Incomplete quick screening"), "Incomplete quick results are explicitly identified");
quickPartial.MarkFallback("test capture mismatch");
var quickRestored = PerformanceBenchmark.Restore(quickPartial.CaptureCheckpoint(), 100000);
Check(quickRestored?.Summary().Contains("test capture mismatch") == true, "Fallback attribution survives a checkpoint");
Check(quickRestored is { Quick: true, Paused: true, MeasurementSeconds: 9 } && quickRestored.MeasuredSeconds == 1, "Quick checkpoint restores timing and progress");
Check(quickRestored!.TimerStatus(150000, false, false, null) == "Total ~05:21 (paused)", "Paused ETA retains remaining work and rewarm across elapsed wall time");
Check(quickRestored.TimerStatus(200000, false, true, 550000).StartsWith("Total ~05:21 · limit 05:50"), "Resume preparation displays total and new deadline");
Check(PerformanceBenchmark.Restore(quickPartial.CaptureCheckpoint() with { Cycles = 2 }, 0) == null, "Reject multi-cycle quick checkpoints");
Check(BenchmarkHistory.ContextKey(new PluginSettings { ExperimentalOptimizedOptics = true }, false, quick: true) != BenchmarkHistory.ContextKey(new PluginSettings(), false, quick: true), "Quick resume requires original settings");
var sourceBench = new PerformanceBenchmark(0, 2, true);
Check(sourceBench.TotalStages == 16 && sourceBench.Sources && sourceBench.Current.Name == "auto", "Separate source comparison schedule");
var opticsBench = new PerformanceBenchmark(0, 2, optics: true);
var opticsSettings = new PluginSettings { DdaSinglePoll = true, DdaWait = true };
Check(opticsBench.Optics && opticsBench.TotalStages == 4 && !opticsSettings.ExperimentalOptimizedOptics, "Original optics is default; dedicated two-mode profile");
opticsBench.Advance(25000);
opticsBench.Current.ApplyTo(opticsSettings, false);
Check(opticsSettings.ExperimentalOptimizedOptics && opticsSettings.DdaSinglePoll && opticsSettings.DdaWait, "Optics benchmark preserves capture flags");
var ageBench = new PerformanceBenchmark(0);
for (int i = 6; i <= 25; i++) ageBench.Add(i*1000, 1, 50, 45, (50,16,20,33,1,0), 35, 48, 47, 2, "DXGI");
Check(ageBench.CompleteStage().Contains("age P95=35") && ageBench.Summary().Contains("GPU gate skips=40"), "Age, source and contention metrics are recorded");
var distributionBench = new PerformanceBenchmark(0);
for (int second = 6; second <= 25; second++)
{
    double[] raw = second == 6 ? Enumerable.Repeat(100d, 60).ToArray() : Enumerable.Repeat(10d, 20).ToArray();
    distributionBench.Add(second * 1000, 1, raw.Length, raw.Length,
        (raw.Length, raw[0], raw[0], raw[0], second == 6 ? raw.Length : 0, second == 6 ? raw.Length : 0), raw[0],
        rawIntervals: raw, rawAges: raw);
}
Check(distributionBench.Summary().Contains("stage p50/p95/p99=10") && distributionBench.Summary().Contains("/100") &&
    distributionBench.Summary().Contains("age P95=100"), "Stage percentiles weight individual frames instead of windows");
distributionBench.RestartStage(30000);
distributionBench.Add(36000, 1, 50, 45, (50,16,20,33,1,0), backend: "DXGI");
distributionBench.Add(37000, 1, 50, 45, (50,16,20,33,1,0), backend: "WGC");
Check(distributionBench.Summary().Contains("fallback=True") && distributionBench.Summary().Contains("mixed capture backend"), "Mixed actual capture backends invalidate comparison");
distributionBench.RestartStage(38000);
Check(!distributionBench.Summary().Contains("stage p50/p95/p99"), "Stage reset drops previous distribution");
var exchangeMailbox = new LatestFrameMailbox<string>();
Check(exchangeMailbox.Exchange("first") == null && exchangeMailbox.Exchange("second") == "first" && exchangeMailbox.Take() == "second", "Mailbox exchange transfers disposal ownership outside the state lock");
var measuredUnique = new PerformanceBenchmark.WindowMetrics(12, 48, 65, 2, 4, 1024, 60, 4096, 100, 1000, 2000, 1, 2, 3, "WPF", "Original");
Check(!(measuredUnique with { QueueMaxMs = double.NaN }).Valid && !(measuredUnique with { CallbackMaxMs = -1 }).Valid && !(measuredUnique with { AsyncPresented = -1 }).Valid && !(measuredUnique with { PresentationWaitMaxMs = double.NaN }).Valid, "Reject invalid UI maximum timings");
Check(measuredUnique.Valid && !(measuredUnique with { CropBytes = -1 }).Valid, "Window telemetry rejects invalid counters");
var uniqueBench = new PerformanceBenchmark(0);
for (int i = 6; i <= 25; i++) uniqueBench.Add(i*1000, 1, 60, 60, (60,16,20,25,0,0), metrics: measuredUnique with { QueueMaxMs = 250, CallbackMaxMs = 14 });
Check(uniqueBench.Summary().Contains("UI queue max-window P95/max ms=") && uniqueBench.Summary().Contains("CPU avg logical cores=") && uniqueBench.Summary().Contains("copy MiB/s DDA/crop/shared/WGC="), "Text report includes resource and UI stall attribution");
uniqueBench.CompleteStage();
Check(uniqueBench.Measurements[0].UniqueRate == 12 && uniqueBench.Measurements[0].Optical == 60, "Repeated presentations cannot inflate distinct source rate");
Check(Math.Abs(RenderingPolicy.AlignCaptureDeadline(20, 10, 2, 16, 2)-21.5)<.001,
    "Phase alignment correction is bounded");
Check(RenderingPolicy.AlignCaptureDeadline(20, 10, 100, 16, 2)==20, "Stale pulse cannot alter capture cadence");
var arrivals = new WgcArrivalLatch();
Check(!arrivals.Pending && !arrivals.Consume(), "No empty WGC event work");
Parallel.For(0, 100, _ => arrivals.Signal());
Check(arrivals.Pending && arrivals.Signals == 100 && arrivals.Consume() && !arrivals.Pending, "WGC notifications coalesce into one pending drain");
arrivals.Signal();
Check(arrivals.Pending && WgcArrivalLatch.ShouldRequest(true, true, false, 1, true), "New arrival wakes next eligible worker");
Check(!WgcArrivalLatch.ShouldRequest(true, false, false, 20, true) &&
    WgcArrivalLatch.ShouldRequest(true, false, false, 125, true) &&
    WgcArrivalLatch.ShouldRequest(true, false, true, 0, true), "Idle capture uses watchdog, explicit geometry overrides");
Check(WgcArrivalLatch.SourceBudgetBytes(1920,1080,true) == 1920L*1080*12 &&
    WgcArrivalLatch.SourceBudgetBytes(1920,1080,false) == 1920L*1080*20 &&
    WgcArrivalLatch.SourceBudgetBytes(int.MaxValue,int.MaxValue,false) < 0, "WGC aggregate budget accounts for pool, staging and managed crop");
var sourceSettings = new PluginSettings();
Check(!sourceSettings.ExperimentalWgcEvents && !sourceSettings.ExperimentalWgcModern && !sourceSettings.ExperimentalDuplicateOutput1, "New capture modes remain opt-in for migrated settings");
var modernMode = PerformanceBenchmark.SourceModes.Single(m => m.Name == "wgc-windows-modern");
modernMode.ApplyTo(sourceSettings, true);
Check(sourceSettings.ExperimentalWgcEvents && sourceSettings.ExperimentalWgcModern && !sourceSettings.ExperimentalDuplicateOutput1 &&
    sourceSettings.BackgroundSource == BackgroundSourceMode.WindowGraphicsCapture, "Targeted modern WGC source benchmark selects exact options");
PerformanceBenchmark.SourceModes.Single(m => m.Name == "auto-duplicateoutput1").ApplyTo(sourceSettings, true);
Check(!sourceSettings.ExperimentalWgcEvents && !sourceSettings.ExperimentalWgcModern && sourceSettings.ExperimentalDuplicateOutput1 &&
    sourceSettings.BackgroundSource == BackgroundSourceMode.Auto, "DuplicateOutput1 benchmark isolates the requested API");
Check(WgcArrivalLatch.ValidDirtyRect(0,0,712,131,712,131) &&
    WgcArrivalLatch.ValidDirtyRect(711,130,1,1,712,131) &&
    !WgcArrivalLatch.ValidDirtyRect(-1,0,1,1,712,131) &&
    !WgcArrivalLatch.ValidDirtyRect(711,130,2,1,712,131) &&
    !WgcArrivalLatch.ValidDirtyRect(int.MaxValue,0,int.MaxValue,1,712,131),
    "Dirty metadata must be nonempty and contained without integer overflow");
Check(BenchmarkHistory.ContextKey(new PluginSettings { ExperimentalWgcEvents = true, ExperimentalWgcModern = true }, true) ==
    BenchmarkHistory.ContextKey(new PluginSettings(), true), "Source settings are isolated in source profile context");
Check(BenchmarkHistory.ContextKey(new PluginSettings { ExperimentalWgcEvents = true }, false) !=
    BenchmarkHistory.ContextKey(new PluginSettings(), false), "Capture mode change invalidates other comparison profiles");
Console.WriteLine("Rendering policy and diagnostic journal checks passed.");

sealed class ViewCacheTestProbe : IDisposable { internal bool Disposed { get; private set; } public void Dispose() => Disposed = true; }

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
Check(RenderingPolicy.PresentationWaitMs(3) == 3, "Repeated contention uses a short bounded wait");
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
Check(!RenderingPolicy.CoversDdaRegion(acrossGap, new[] { leftOutput, new PixelRegion(1930, 0, 3850, 1080) }, new[] { leftOutput, new PixelRegion(1930, 0, 3850, 1080) }, out _), "Large gap cannot be synthesized");
Check(!RenderingPolicy.CoversDdaRegion(acrossGap, new[] { leftOutput, rightOutput }, Array.Empty<PixelRegion>(), out _), "Unknown topology cannot justify gap fill");
var edgeOnly = new PixelRegion(1800, 100, 1921, 579);
Check(RenderingPolicy.CoversDdaRegion(edgeOnly, new[] { leftOutput, rightOutput }, new[] { leftOutput, rightOutput }, out bool edgeGap) && edgeGap, "One-pixel edge before adjacent display retains DXGI");
Check(!RenderingPolicy.CoversDdaRegion(edgeOnly, new[] { leftOutput }, new[] { leftOutput, rightOutput }, out _), "Unverified adjacent output cannot justify edge fill");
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
Console.WriteLine("Rendering policy and diagnostic journal checks passed.");

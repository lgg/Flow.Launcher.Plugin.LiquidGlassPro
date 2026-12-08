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
Console.WriteLine("Rendering policy checks passed.");

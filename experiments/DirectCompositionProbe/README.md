# DirectComposition full-optics experiments

These are optional Windows 10+ comparison programs, not plugin backends. Both use the same native optical presenter and production GPU HLSL, moving synthetic input (720 px/s), two blur passes, premultiplied BGRA, and a two-buffer FLIP_SEQUENTIAL composition swap chain. Present/s is submission rate, not scanout FPS.

- `DirectCompositionProbe.exe`: ordinary standalone window; `--compact` selects 712×131 (default 712×479), `--benchmark` measures 20 seconds after five seconds of warmup, `--waitable` requests a frame-latency waitable chain, `--copy` adds a private optical target/copy, `--optimized` selects optimized optics. Keep the scene visible on one monitor.
- `DirectCompositionWpfHost.zip`: extract and run the WPF host with .NET 9 Desktop Runtime x64. An opaque WPF window contains an isolated native child and a separate WPF input field. Physical client dimensions are used on resize; hidden children stop rendering, busy presents are deferred, failed initialization/device loss stops the experiment. Native driver calls can still block; this is not a production latency guarantee.

The WPF guard rejects layered/per-pixel-transparent hosts, overlapping WPF content, transformed clipping and out-of-budget physical dimensions. Flow requires overlapping WPF search/results visuals, so its production D3DImage path remains unchanged. No injection, capture-exclusion changes or unsupported production toggle.

The workflow at `../../.github/workflows/publish-release.yml` generates EmbeddedOptics.h from the production HLSL, builds the standalone executable and native DLL with MSVC, builds the WPF host and packages optional artifacts. It does not launch a graphical hardware session. See the rendering validation guide for interactive checks.

## Windows 11 Composition Swapchain API

Run `DirectCompositionProbe.exe --composition --compact --benchmark --fps 60 --csv composition.csv` and compare with `DirectCompositionProbe.exe --compact --benchmark --fps 60 --csv dxgi.csv`. The same shader workload is used in both. `--waitable` is DXGI-only; `--copy` and `--optimized` work with either. The modern API is runtime-detected, not imported on Windows 10; unsupported systems exit with an explicit error. Three availability-tracked surfaces are reused only when free. Interactive resize/loss recreates the presenter (bounded recovery); timed runs reject interruptions. Output includes CPU and GPU samples, estimated process memory and native status/attributed presentation IDs where available, not independent scanout FPS. `--self-test` runs headless policy tests. For the isolated WPF host, pass `--composition` to select this API; no fallback is silently substituted.

See [Microsoft API examples](https://learn.microsoft.com/en-us/windows/win32/comp_swapchain/comp-swapchain-examples) and [profiling](../Profiling/README.md).

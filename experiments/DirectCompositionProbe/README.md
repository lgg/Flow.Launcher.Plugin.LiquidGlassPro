# DirectComposition standalone prototype

This is an isolated native Windows 10+ experiment, **not** a plugin backend.
It creates its own ordinary test window only when explicitly launched, draws a
720 px/s moving premultiplied-alpha pattern through a D3D11 two-buffer flip-sequential
composition swap chain, and presents it through DirectComposition to DWM.
The title reports successful Present calls per second, not physical scanout FPS.

Build from a Visual Studio Developer Command Prompt at the repository root:

```bat
cl /nologo /EHsc /std:c++17 experiments\DirectCompositionProbe\main.cpp /Fe:DirectCompositionProbe.exe d3d11.lib dxgi.lib dcomp.lib d3dcompiler.lib user32.lib
DirectCompositionProbe.exe
```

The CI compiles this source but does not open a window. The executable is published as a separate optional release asset and is not included in the plugin ZIP. Run manually on the
target adapter. Compare with the plugin's WPF presentation using ETW/GPUView.
The prototype deliberately does not attach a DirectComposition visual to Flow
Launcher, move or create a probe window inside the plugin, manipulate focus,
or alter WCA exclusion. Integration into an existing layered WPF HWND remains
a separate compatibility investigation. No production DirectComposition backend
or performance claim is implied by a successful build.

Run `DirectCompositionProbe.exe --waitable` to compare a frame-latency waitable flip-model chain (maximum frame latency 1) with the regular path. The probe falls back if creation of the waitable chain is unsupported. It reports p95 intervals between successful Present calls, not physical scanout FPS.

`--compact` selects a 712×131 client area; default is 712×479. `--benchmark` performs 5 seconds of warmup and 20 seconds of measurement, prints aggregate Present/s and interval P95/P99, and exits. Combine with `--waitable` to compare swap chains. Keep the window visible on the same display. These are synthetic presentation-only tests, not actual glass capture or optical rendering.

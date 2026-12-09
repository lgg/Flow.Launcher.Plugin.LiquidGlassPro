<p align="center">
  <img src="assets/banner.svg" alt="Liquid Glass Pro Banner" width="100%" />
</p>

<h1 align="center">Liquid Glass Pro for Flow Launcher</h1>

<p align="center">
  <strong>True GPU-accelerated Apple Liquid Glass for Flow Launcher — real-time Snell bezel refraction, BK7 Cauchy edge dispersion, adaptive luminance compression, and axis-aligned specular hairlines.</strong>
</p>

<p align="center">
  <a href="https://github.com/lgg/Flow.Launcher.Plugin.LiquidGlassPro/releases">
    <img src="https://img.shields.io/github/v/release/lgg/Flow.Launcher.Plugin.LiquidGlassPro?style=for-the-badge&color=38BDF8&labelColor=0F172A" alt="Latest Release" />
  </a>
  <img src="https://img.shields.io/badge/Flow%20Launcher-v2.0%2B-A855F7?style=for-the-badge&labelColor=0F172A" alt="Flow Launcher v2.0+" />
  <img src="https://img.shields.io/badge/.NET-9.0%20WPF-512BD4?style=for-the-badge&labelColor=0F172A" alt=".NET 9.0" />
  <img src="https://img.shields.io/badge/GPU-Direct3D%2011%20%2B%20D3DImage-10B981?style=for-the-badge&labelColor=0F172A" alt="Direct3D 11" />
  <a href="LICENSE">
    <img src="https://img.shields.io/badge/License-MIT-F59E0B?style=for-the-badge&labelColor=0F172A" alt="MIT License" />
  </a>
</p>

---

## Live GPU Shader Demo

<p align="center">
  <img src="assets/demo.gif" alt="Liquid Glass Pro Live GPU Refraction Demo" width="760" />
</p>

> *Captured directly from the Direct3D 11 `LiquidGlassGpu.hlsl` pipeline — watch diagonal background lines bend along the curved squircle rim with Cauchy chromatic dispersion as it transitions across Regular Dark, Prism Edge, and Arctic Frost.*

---

## Visual Showcase

<table>
  <tr>
    <td align="center" width="50%">
      <strong>Regular Dark (Apple Tahoe)</strong><br/><br/>
      <img src="assets/preview-dark.png" alt="Regular Dark Preview" />
    </td>
    <td align="center" width="50%">
      <strong>Regular Light (Arctic Frost)</strong><br/><br/>
      <img src="assets/preview-light.png" alt="Arctic Frost Light Preview" />
    </td>
  </tr>
</table>

---

## Why Liquid Glass Pro?

Standard Flow Launcher `.xaml` themes can only toggle Windows DWM Acrylic/Mica blur — they cannot bend light, disperse edges, or lift pure-black desktops cleanly. **Liquid Glass Pro** brings a real multi-pass GPU optical pipeline directly behind Flow Launcher's `Alt+Space` window while keeping every native Flow Launcher feature (`ResultListBox`, `History`, `ContextMenu`, `Preview`, `ClockPanel`, `DropShadow`) 100% intact.

### Optical & Engineering Highlights

| Capability | Implementation |
| :--- | :--- |
| **GPU-direct Pipeline** | DXGI Desktop Duplication or Windows Graphics Capture feeds GPU textures without per-frame CPU pixel transfers where supported. Dirty/move rectangles and cached blur/optical passes reduce redundant work. Rendering pauses when hidden. |
| **Quartic Squircle + Snell Refraction** | Models the glass bezel as $f(x) = (1 - (1 - x)^4)^{1/4}$ and ray-traces BK7 crown glass ($n_d = 1.5168$) weighted by $(1 - \text{Fresnel})$ with padded capture bounds (`u_PaddingPx`) so rim refraction never clips. |
| **BK7 Cauchy Edge Dispersion** | Applies Fraunhofer spectral ratios ($656\text{nm}$ Red, $588\text{nm}$ Green, $486\text{nm}$ Blue) strictly inside the curved bezel while keeping the interior razor-sharp. |
| **Adaptive Luminance Compression** | Uses Control Center-calibrated tone compression ($0.58L + 34/255$) plus live backdrop sampling so white or dark typography remains legible over bright apps or dark wallpapers. |
| **Studio Surface Gloss & Mirror Sweep** | Pearlescent diagonal surface reflection + animated sweeping mirror light beam gliding across the glass and lighting up the curved bezel rim at locked VSync (*Continuous*, *Once on Open*, or *Off*). |
| **Axis-Aligned Specular Hairlines** | Asymmetric Fresnel rim ($0.18 : 0.25$) paired with bright top/bottom horizontal hairlines and darker side flanks — no artificial conic gradients or distracting cursor blobs. |
| **Zero-Layout Backdrop Layer** | Custom `ZeroLayoutBackdropLayer` ensures `FlowMainWindow` hugs only the visible search bar and results, never stretching to the bottom of the screen. |
| **Auto-Synced Concentric Themes** | Automatically generates and syncs valid Flow Launcher 2.x `.xaml` themes (`Liquid Glass Pro` & `Liquid Glass Pro Light`) following the concentric corner rule ($r_{\text{inner}} = r_{\text{outer}} - \text{padding}$). |

---

## Quick Controls (`lg` Keyword) & Presets

`lg settings balanced` explicitly applies the experimental balanced DXGI profile (compact crop, direct sampling, single poll, optimized optics; no frame wait, async, ROI or compositor clock). It retains visual and FPS settings, selects Auto capture with verified DXGI and WGC event fallback, and does not change settings merely by installing an update. Validate on your own hardware.

Press **`Alt+Space`** and type **`lg`** to control everything on the fly:

- **Preset: Regular Dark (Apple Tahoe)** — Balanced frosted blur (`12px`), Snell bezel refraction, neutral `#222226` scrim
- **Preset: Clear Dark (Crystal)** — Crisp low-blur crystal lens (`3.5px`) with luminous rim highlight
- **Preset: Regular Light (Arctic Frost)** — Airy `#F8F8FA` frosted glass with dark typography
- **Preset: Prism Edge (Hero)** — Exaggerated BK7 Cauchy RGB edge dispersion & deep convex lens
- **Preset: Eco (15 FPS)** — lower refresh rate, static highlights and lighter blur for integrated GPUs
- **Toggle Liquid Glass On / Off**, **Switch Dark ↔ Light Frost**, **Toggle Adaptive Contrast**, or **Open Settings**

You can fine-tune **Corner Radius**, **Gaussian Blur**, **Bezel Width**, **Snell Refraction**, **Cauchy Dispersion**, **Neutral Scrim Opacity**, **Specular Rim**, **Backdrop Saturation**, and **GPU Refresh Rate (FPS; 0 = update on open/geometry/settings only)** in **Flow Launcher Settings → Plugins → Liquid Glass Pro**.

---

## Installation

### Option 1: Install via Flow Launcher (`pm install`)
1. Open Flow Launcher (`Alt+Space`).
2. Run:
   ```text
   pm install https://github.com/lgg/Flow.Launcher.Plugin.LiquidGlassPro/releases/latest/download/Flow.Launcher.Plugin.LiquidGlassPro.zip
   ```
3. Restart Flow Launcher when prompted.

### Option 2: Manual Install
1. Download `Flow.Launcher.Plugin.LiquidGlassPro.zip` from [Releases](https://github.com/lgg/Flow.Launcher.Plugin.LiquidGlassPro/releases).
2. Extract it into `%APPDATA%\FlowLauncher\Plugins\Liquid Glass Pro\`.
3. Restart Flow Launcher.

---

## Requirements

- **OS:** Windows 10 (build `19041` / 2004+) or **Windows 11** (recommended, with *Transparency effects* enabled)
- **App:** [Flow Launcher](https://www.flowlauncher.com/) `2.0.0+` (`.NET 9.0`)
- **GPU:** Direct3D 11-compatible GPU *(automatically falls back to `ps_2_0` WPF `ShaderEffect` if D3D11/D3D9Ex is unavailable)*

---

## Windows compatibility

The optical effect uses Direct3D 11 and WPF `D3DImage`; the background capture method is selected at runtime, not by Windows version alone.

| Windows / configuration | Preferred live capture | Fallbacks / limitations |
| --- | --- | --- |
| Windows 10 2004–22H2 (19041–19045) | Native DXGI exclusion where supported; otherwise marker-verified experimental DXGI (WCA) | WGC window composition (system capture border possible), verified GDI or pre-show snapshot, rounded tint |
| Windows 11 | Native DXGI exclusion where supported; otherwise marker-verified experimental DXGI (WCA) | Same fallback chain; WGC monitor capture is opt-in and requires confirmed WDA exclusion and a single display |
| Mixed DPI, multiple displays, DisplayLink or hybrid GPUs | GPU-direct DXGI on eligible outputs of the renderer adapter | WGC windows, verified GDI / snapshot or tint; unsupported, rotated or different-adapter outputs may require fallback |
| D3D11/D3D9Ex unavailable | WPF shader fallback where available | Rounded tint if a trustworthy source is unavailable |

The guarded WGC monitor experiment is available from Windows 10 2004 onward but requires confirmed `WDA_EXCLUDEFROMCAPTURE`, a single display and the shared GPU device. Experimental WCA marker verification is not proof of correct pixels on every display. Windows 10 22H2 / UHD 620 has demonstrated GPU-direct experimental DXGI in a four-display setup; Windows 11 and other hardware still require validation. See [rendering reference](docs/rendering-reference.md) and [hardware validation](docs/rendering-validation.md).

### Controls and diagnostics

| Command | Action |
| --- | --- |
| `lg` | Basic controls |
| `lg settings` / `lg settings open` | Settings commands / graphical settings |
| `lg settings ddaroi on/off` | Experimental single-output ROI copy; off by default |
| `lg settings optimizedoptics on/off` | Opt-in optimized optics; Original is the default and fallback |
| `lg settings wgcevents on/off` | Opt-in coalesced WGC frame-arrival scheduling |
| `lg settings wgcmodern on/off` | Opt-in Windows 11 WGC dirty metadata and minimum update interval |
| `lg settings duplicateoutput1 on/off` | Opt-in BGRA8 DuplicateOutput1 with independent exclusion proof |
| `lg test` | Diagnostics and benchmarks |
| `lg test benchmark key` | Recommended compact screening: 12 stages, 3s warmup + 9s measurement (2m24s nominal, 180s active deadline), repeated baseline and matched shader comparison |
| `lg test benchmark smoke` | Four stages, 3s warmup + 7s measurement (40s nominal, 60s active deadline); smoke check only |
| `lg test benchmark deep` | Three alternating cycles of eleven render modes (13m45s nominal); source and optics profiles remain separate |
| `lg test benchmark quick` | One combined compact-window screening pass: 23 render, source, optics and combined modes; 5s warmup + 9s measurement each (5m22s nominal) |
| `lg test benchmark quick compact` | Alias for the default compact screening pass |
| `lg test benchmark quick full` | Optional larger seven-row workload |
| `lg test benchmark [full] [repeat]` | DXGI tuning (eleven stages per cycle, including direct+singlepoll, crop+direct+singlepoll+clock and direct ROI) |
| `lg test benchmark optics [repeat]` | Compare Original and Optimized optics with capture settings unchanged |
| `lg test benchmark sources [repeat]` | Compare eight modes: Auto/modern duplication, WGC windows/monitor with polling, events and modern options |
| `lg test benchmark pause` / `resume` / `stop` | Pause, resume or explicitly discard unfinished run |
| `lg test last` | Last completed report |
| `lg test benchmark apply` | Explicitly apply the last compatible saved recommendation |
| `lg test benchmark ranking` | View the latest Key configuration ranking |
| `lg test benchmark confirm` | Compare the top two eligible Key modes in ABBA order (48s nominal) |
| `lg test benchmark restore` | Restore rendering settings saved before applying a recommendation |

Hiding Flow or changing its query pauses the run. Select Resume from the benchmark menu or use `lg test benchmark resume`: completed stages and checkpointed partial measurements at the same position survive, with a fresh profile-specific warmup (3s for Key/Smoke, 5s otherwise). Returning to the measurement screen alone does not resume a paused run. Moving or changing display, size, DPI or adapter restarts only the incomplete stage after explicit resume. Relocation is reported and prevents a new automatic ranking; the last valid saved recommendation remains separate. Session checkpoints are saved every five seconds of measurement, on pause and between stages. Restarting Flow restores the session on explicit resume; incompatible settings must be restored or the session explicitly stopped. After a comparable run, select **Apply recommended configuration** to save the winning settings. No setting is applied without selection. Legacy explicit commands remain supported.

---

## Building from Source

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) on Windows:

```powershell
git clone https://github.com/lgg/Flow.Launcher.Plugin.LiquidGlassPro.git
cd Flow.Launcher.Plugin.LiquidGlassPro
dotnet run --project tests/RenderingPolicy.Tests -c Release
dotnet run --project tests/WpfRegression.Tests -c Release
dotnet publish Flow.Launcher.Plugin.LiquidGlassPro.csproj -c Release -o ./publish
```

See [hardware validation](docs/rendering-validation.md) for GPU and monitor checks.

## License

Released under the [MIT License](LICENSE). Original project by [Naman Sharma](https://github.com/naman-sharma-dev/Flow.Launcher.Plugin.LiquidGlassPro).

The experimental Optimized optics shader uses algebraic Snell refraction, a reference-equivalent flat-edge gradient fast path and one RGB sample when UVs coincide. The original trig shader remains the default. Diagnostics show the actual GPU shader. Native WARP checks compare original/optimized BGRA8 output with a maximum per-channel delta of 3, including realistic compact/full sizes, DPI and light/dark optics. Releases embed the four tested GPU shader bytecode resources; source builds can compile HLSL. Hardware performance is not inferred from WARP.

Quick screening uses all eleven DXGI modes, two combined candidates (single poll + optimized optics, and that combination with ROI), eight source modes and both optics modes once, at one window size. The render and source groups explicitly use Original optics except the combined candidates. The schedule changed, so older unfinished checkpoints and automatic recommendations are invalidated; completed reports are retained. Compact is the default (one result row); full is optional. It waits for one second of stable geometry and automatically restarts an incomplete stage on geometry changes without entering manual pause or extending the deadline. Completed stages are retained and relocation is flagged. Manual pause/hide still requires explicit resume; a paused measurement row offers Resume directly. When a saved run exists, the quick menu also offers an explicit discard-and-start-new action, useful for switching from full to compact. Slow sampling intervals alone are not considered geometry instability in quick mode. Synchronous DXGI video-memory queries are omitted from quick screening to avoid driver-induced UI stalls; GPU pass timing, process CPU/RAM, copy counters and frame timing remain. It temporarily requests verified DXGI for the render group and restores original settings afterward; unavailable paths are flagged as fallback. The optics group preserves original capture settings. Compare groups separately; no automatic recommendation is created by quick screening. Short stages cannot establish rare-stutter rates or distinguish small differences reliably. The progress badge always starts with the estimated total remaining work (mm:ss), including warmup and stage setup, and shows the separate quick deadline while active. The estimate can increase when an incomplete stage is restarted or needs a fresh warmup; the deadline does not extend automatically. Text reports now include process CPU/RAM, sampled GPU pass median/max, UI queue/callback maximum and maximum window P95, per-path copy rates and mailbox drops. JSON retains window metrics; CSV includes UI maxima. After repeated WPF lease refusals the renderer yields its next pulse to the compositor and avoids redundant private optical work until a steady surface can be locked. The reports also include WPF lease deferrals, preflight skips, maximum sampled lock wait, actual async presentations, direct ROI frames and explicit fallback reasons. WGC composite source age is the oldest contributing window timestamp, not necessarily the age of the moving layer. These are diagnostic samples, not proof of causal attribution or displayed FPS. An uninterrupted quick run has a 350-second active deadline (checked on the UI render loop); if the deadline expires, the partial report is exported with an explicit outcome and incomplete stage count. A blocked UI can delay handling the deadline. Explicit pause/resume starts a fresh deadline. The quick JSON includes the final-stage diagnostic snapshot and timing, so one file is sufficient for initial analysis. Use longer profiles only to confirm close or suspicious results.

Completed benchmark runs also write `last-benchmark.json` and `last-benchmark.csv` beside `last-benchmark.txt` in the diagnostic directory. JSON includes per-second windows, distinct sources, repeated submissions, capture/crop/shared copy bytes, CPU and memory (whole Flow process) and queue/callback samples. Key ranks eligible measured DXGI modes after a complete stable run and offers explicit apply, ranking, confirmation and rollback; Smoke and Quick remain screening-only. None auto-apply a winner. Key rejects fallback, missing frame evidence and unstable baselines. DWM timing is sampled off the dispatcher and reports include UI geometry, mailbox, render and sampling maxima plus the slowest measured native operation. Baseline drift and previous complete same-profile comparisons are included when recorded settings, adapter, geometry and timing match; maintain equivalent background workload and treat short-tail statistics as screening evidence. CSV numbers use invariant culture; `displayed_fps` is deliberately empty because plugin scanout attribution is unavailable. `stage_percentiles=false` denotes median-of-window fallback rather than a pooled distribution.

The DirectComposition probe embeds the same full GPU HLSL at build time (not a substitute stripe-only shader). It uses a moving synthetic input, two blur passes, original or `--optimized` optics, premultiplied BGRA, and a two-buffer flip-sequential composition swapchain. `--copy` adds a private optical target and copy for comparison; omit it for direct back-buffer rendering. `--waitable`, `--compact`, and `--benchmark` can be combined. A separate `DirectCompositionWpfHost.zip` experiment uses the same native presenter in an opaque WPF child with its own airspace and separate WPF input controls. Transparent/layered or overlapping Flow WPF visuals are explicitly unsupported; production remains WPF D3DImage. No production toggle or scanout FPS claim is made.

For optional ETW correlation, enable provider `FlowLauncher-LiquidGlassPro` in an ETW collection tool (e.g. PerfView), and collect PresentMon process events over the same interval. SourceAccepted, OpticalSubmitted, WpfSubmitted and StageCompleted carry monotonic QPC ticks and snapshot/stage IDs; divide QPC deltas by `QpcFrequency` from the JSON export. SourceAccepted distinguishes unchanged snapshots. WpfSubmitted means a WPF dirty-surface submission, not display scanout. PresentMon process-level presents can include Flow Launcher content outside this plugin; do not identify them as glass-only displayed frames. ETW markers are disabled unless an ETW listener enables the provider.

With `lg settings ddaroi on` and compact capture enabled, a stable single-output ROI (at most half the output area, settled for 500 ms) can use one direct duplication-to-immutable-snapshot GPU copy. The full-output cache is invalidated on entry; movement, topology/geometry changes or refresh invalidation close the direct session and return to the full compositor with freshly acquired pixels. Publication pacing keeps at most one pending immutable ROI; no released duplication texture is sampled. Optional warmup is restricted to eligible nearby outputs.

### Capture and native experiments (2.1.34)

WGC reuses validated geometry plans and unchanged compositions; frame-arrival scheduling is optional and drains only the newest available frames on the capture worker, with a 125 ms idle watchdog. Aggregate source-pool estimates are capped at 256 MiB. On Windows 11 build 26100+ `wgcmodern` queries supported WinRT interfaces at runtime. ReportOnly keeps the full surface valid; dirty metadata is validated and counted, never treated as complete cross-frame coverage after a skipped frame. Unsupported modern settings retain the old capture path and are marked as fallback in source benchmarks. `duplicateoutput1` uses BGRA8 only, never assumes HDR, and must prove exclusion for the actual duplication API. Windows 10 keeps its existing defaults.

The standalone native probe additionally supports `--composition` (Windows 11 Composition Swapchain API, three availability-tracked shared surfaces), `--fps 60` and `--csv result.csv`. Compare it with the existing DXGI mode using identical geometry and optics. The isolated WPF child also accepts `--composition`; this is not a switch for Flow's layered WPF UI. See [native probe instructions](experiments/DirectCompositionProbe/README.md) and [local profiling](experiments/Profiling/README.md). No native production rewrite is justified by the current evidence. Hardware throughput, latency and independent flip remain unverified until measured on the target machine.

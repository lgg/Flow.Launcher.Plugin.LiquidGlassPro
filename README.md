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
   pm install <URL of the ZIP asset from the selected release>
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

## Rendering and Windows compatibility

The plugin selects a capture path based on the capabilities of the launcher window and display:

| Backend | Behavior |
| --- | --- |
| Desktop Duplication with display affinity | Uses the supported Windows exclusion path when the launcher accepts it. |
| Experimental DXGI exclusion | Uses `WCA_EXCLUDED_FROM_DDA` after the launcher passes a two-phase marker probe. Successful checks are cached for the current attachment and display topology. Adjacent verified outputs on the same renderer adapter can be composed directly on the GPU, including physical gaps and portions outside the physical desktop (neutral pixels only where no monitor exists). The default adapter-wide trial extends eligibility after a real launcher marker proof to compatible, unrotated outputs on the same renderer device; other outputs are not individually proven. Strict per-output verification remains available. |
| Windows Graphics Capture | Composes up to four opaque background windows; GPU-direct where possible, CPU transfer otherwise. Windows 10 may show the system capture indicator. |
| GDI and static snapshot | Verified layered GDI capture or a clean pre-show image, when available. |
| Safe tint | Rounded translucent fallback when no trustworthy optical source is available. |

Experimental DXGI is enabled by default and can be toggled with `lg dda`. The two-phase probe checks marker disappearance, not visual correctness of the entire background: black samples can pass because they may be genuine background. If the result is black, recursive, or otherwise incorrect, disable it. The compatibility attribute affects the launcher's own Desktop Duplication visibility while active; no global capture settings are changed. Unsupported outputs, rotated displays and driver failures can require WGC. No auxiliary top-level probe windows are created: they can cause Flow Launcher to hide on loss of activation. The default adapter-wide trial avoids first-visit checks on compatible outputs after a successful actual launcher probe, but cannot prove clean capture on every output. Use `lg ddascope` to switch it OFF and restore strict first-visit marker checks. If capture is black or recursive on a new output, switch off the adapter-wide trial (or `lg dda` to disable DXGI). Capture/presentation failures suspend the trial for the attachment; a manual retry or topology change allows another attempt. Ineligible physical display pixels are never synthesized. The experimental mode still requires visual validation. Windows 10 layered windows may reject ordinary display affinity. Native Acrylic is disabled for layered windows to avoid rectangular spill.

## Performance and multiple displays

- The default D3D11/D3D9 snapshot device is retained across monitor movement and hidden launcher periods; capture sessions stop while hidden. Device failures and display topology changes invalidate resources. Shader bytecode is cached within the plugin session.
- Verified DXGI outputs retain desktop textures for movement over stationary content. Dirty and move rectangles update cached textures when reliable; the composition copies only the required region (with padding where available). DXGI uses a long-lived serial worker with absolute deadlines and a high-resolution waitable timer when available. A one-frame mailbox transfers only the latest completed texture; older queued textures are recycled. A serial recovery budget permits one duplication reopen after a long native call returns or a previously working stream fails. The UI avoids submitting new optical GPU work during an observed stall, holding the last image briefly then using tint. Native calls cannot be forcibly interrupted. The active capture worker prepares eligible inactive outputs and acquires their first frame with a zero-timeout call, one output per 75 ms after a short stable interval, with at most three attempts per output. Warmup never publishes frames independently, never runs while hidden and never acquires ineligible pixels. The four-output/16-million-pixel budget still applies. Eligibility is invalidated on renderer device changes; actual marker-proven output count and trial-eligible output count are reported separately. Output and composition allocations may be reused across same-device stream restarts; sessions close while hidden and each output must acquire a fresh frame before its retained texture is valid. Invalidation clears the retained allocation pools. Eligible sessions are retained while visible and within budget. Successful verification survives a DPI-only change; topology changes, explicit retry and device failures invalidate it.
- Optical rendering and background capture have independent frame pacing. A high-resolution presentation clock posts at most one outstanding WPF render-priority update; composition callbacks are measured independently. The DXGI worker schedules at most one intermediate empty-poll retry per nominal frame during active 60 FPS capture without shifting the nominal deadline; retries are suppressed during active movement, and stable unchanged desktops reduce capture polling to at most 30 Hz until activity returns. The presentation rate remains independent, and the fallback preference has a bounded deadline rather than extending with every movement. Diagnostics include dispatcher queue delay, full callback cost and DXGI frame delivery age. This does not bypass WPF/DWM display limits. Physical geometry is cached and invalidated by window position, size, DPI and topology events, with a 100 ms watchdog and per-tick sampling during the opening animation; a padded stable GPU capture region avoids reallocation on small movements, predicts fast movement with at most 512 additional pixels in its direction, and prefetches adjacent verified outputs within the existing capture budget. Obsolete capture failures and out-of-bounds packets cannot replace a current stream result; rejected packets invalidate the producer's composition cache so an unchanged desktop can be republished. Diagnostics separate geometry and mailbox drain cost from rendering. Snapshot rendering reuses the controller's sampled monitor and skips redundant virtual-desktop metric calls. Initial marker checks use a 250 ms settle delay and a 140 ms phase delay, retaining positive-control and exclusion verification. Exact-size shared presentation surfaces, expanded capture/blur and DXGI composition texture caches remain bounded and device-local. Snapshot padding shifts within available pixels to retain target dimensions near edges; monitor bounds are cached during movement and invalidated on topology changes. DPI changes retain the device and reusable size-specific resources. The optical pass draws into a private GPU target and only the final copy to the shared surface requires the WPF presentation lease on steady-size frames. WPF retains the last valid frame during short contention, reuses a deferred private optical pass when all inputs are unchanged, and never intentionally waits for a presentation lease in the UI update. Slow native stages, dispatcher delays, geometry and presentation substeps are logged separately. Initial DXGI probing takes precedence over WGC for a bounded grace period after geometry settles; unsupported outputs still fall back. Large blur radii use half-resolution intermediate textures; refraction and output retain full resolution.
- The configured FPS is a target, not a hardware guarantee. DisplayLink, mixed DPI, different adapters and protected windows require real-machine validation. Uncovered WGC regions use an opening snapshot or neutral tint; diagnostics report partial coverage.

## Diagnostics

Use `lg diagnostics` to copy or save the active backend, GPU adapter, monitor/DPI, marker verification and cached outputs, retry state, capture and presentation rates, CPU submission time, sampled GPU pass time, unique compositor callbacks and skip reasons, UI render duration, independent DXGI poll/production rates and superseded mailbox frames. Display mode refresh rates, system-wide DWM timing and native DXGI acquisition counters distinguish capture polling, actual desktop changes, UI submissions and compositor activity. DWM timing is system-wide, not a per-window displayed-FPS measurement. GPU timestamp queries are nonblocking; unavailable measurements are reported as such. Use `lg retry` to reset the renderer and probe cache, or `lg live` to toggle background refresh.

The startup and rendering journal is enabled by default. Local rotating files under `%LOCALAPPDATA%\\FlowLauncher\\LiquidGlassPro\\Diagnostics` retain five sessions (about 3 MiB each). The report includes the first 100 and latest 1,400 current events and an excerpt of the previous session. No screenshots, search queries or window titles are logged; only two marker sample colors are recorded. Disk errors do not disable rendering.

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

### Low-latency DXGI (2.1.26)

`lg ddafast` toggles the new default low-latency path: bounded primary-output frame waits, settled compact capture and direct GPU snapshot sampling. OFF retains the previous poll/crop/copy path. Moving windows keep the predictive capture envelope; eligible inactive duplications and first-frame warmup remain available. Direct sampling clamps bilinear taps to the same logical crop and keeps the existing optical and blur resolution. Per-output source timestamps, accumulated updates, timeouts, capture/copy CPU time, optical submission intervals and source age are logged. These are not physical scanout FPS.

`lg asyncgpu` enables an experimental stationary-DXGI optical worker (default OFF). It records state-restoring D3D11 command lists on a dedicated thread, retains snapshot leases until GPU submission completes, and publishes only completed private frames through a bounded three-slot pool. The WPF thread still owns the D3DImage lease, shared-surface copy and D3D11/D3D9Ex flush. Driver-dependent command-list overhead and an extra frame of latency are possible. Moving/resizing, hide, reset and failure return to the synchronous renderer; the worker never creates windows. `lg compclock` optionally uses unique WPF composition callbacks with the high-resolution timer as fallback and a shared pacing gate. `lg uiprof` optionally records long dispatcher operations by priority/duration without query text or delegate contents. These trials are independent of the default low-latency path.

The standalone [DirectComposition probe](experiments/DirectCompositionProbe/README.md) implements a native two-buffer flip-model presentation test at 720 px/s. It does not replace the production WPF backend. CI builds the probe as a separate optional release asset and uses WARP to compare legacy copied-crop and direct-SRV output at blur radii 0, 3.5 and 12; this is a rendering regression check, not a hardware performance benchmark.

The default renderer does not enable asynchronous command lists or compositor-clock pacing automatically. These are isolated opt-in trials to avoid introducing hardware-dependent regressions; compare one at a time. Capture and presentation timestamps are sampled on a common QPC clock. Copy GPU samples can include interleaved work on the protected immediate context and are not an end-to-end display latency measurement.

### Capture sources and performance controls (2.1.27)

`lg source` selects Automatic / DXGI (default), `lg source wgc` for WGC background-window composition, or `lg source wgc-monitor` for experimental monitor capture. The monitor source requires Windows 10 19041+, confirmed `WDA_EXCLUDEFROMCAPTURE` on the real launcher, a single display and the shared GPU device; WCA-only DXGI proof is insufficient. Unsupported cases fall back to WGC windows, not unverified desktop capture. Windows 10 may show the WGC capture indicator. The source selection is persisted independently of DXGI exclusion and restored on restart. The settings panel exposes the same choices and performance toggles.

`lg asyncgpu`, `lg compclock`, `lg uiprof`, `lg ddafast`, `lg ddascope`, `lg dda`, `lg live` and `lg adaptive` refresh search results after execution; explicit `on` / `off` commands are idempotent. Press Enter or Alt+1 to execute; the title reports the saved value. Diagnostics log selected and active source and all performance modes. Adaptive primary waits use measured DXGI intervals, capped at 12 ms (3 ms when the visible window spans outputs); padding-only neighbors are sampled at most 30 Hz when stationary, while missing frames and movement bypass that throttle. Nearby dirty copies are coalesced, and bounded device-local SRV caches reuse views for recycled GPU textures. The dispatcher profiler records both queue delay and execution duration, without query text. These changes do not guarantee physical 60 FPS.

The standalone DirectComposition probe now optionally uses a waitable flip-model swap chain (`DirectCompositionProbe.exe --waitable`) and reports p95 Present-call intervals. It is not injected into the existing WPF launcher; a production DComp backend remains a compatibility investigation.

### Independent performance options (2.1.28)

`lg ddawait on/off` enables a bounded experimental wait (up to 2 ms, 1 ms across a display seam). OFF uses zero-timeout acquisition to reduce potential driver serialization of the shared D3D11 context. `lg ddacrop on/off` controls the compact settled crop; `lg ddadirect on/off` controls direct GPU sampling. `lg ddafast on/off` remains a master switch. Existing all-off configurations stay off; positive waits become opt-in on upgrade. The composition clock is still opt-in: callbacks own cadence and the timer is a missed-callback watchdog. The async worker polls one outstanding completion query per presentation request rather than spinning or failing after 30 ms; sustained stalls retire the trial. It still shares a protected immediate context, so hardware validation remains required.

`lg benchmark` starts/stops a temporary seven-configuration DXGI benchmark at 60 FPS (5 seconds warmup + 20 seconds measured per mode). Leave the launcher stationary over the same moving background. Since 2.1.29, selecting the benchmark canonicalizes the query to `lg benchmark` and displays a live countdown in a non-interactive zero-layout overlay. Enter again stops; deleting or replacing the active query cancels. Hiding pauses the current stage and restores original settings while hidden. Reopening on the same command resumes the current stage, preserving measured time and completed stages, with a new five-second warmup. If Flow cleared the query while hidden, retype `lg benchmark` to resume. `lg benchmark stop` explicitly cancels even a paused run. The benchmark restores original settings on completion/cancellation; temporary settings are never persisted. Results appear in diagnostics under BENCHMARK. P95/P99 are medians of sampled windows, not physical scanout latency. Background acceptance uses actual live-frame count deltas; the async result is marked if it fell back. The benchmark cancels when the window moves or resizes during measurement. Compare only under identical source conditions.

The opt-in dispatcher profiler coalesces repeated slow-operation messages into 250 ms reports while retaining maximum observed queue/execution duration; individual operations taking at least 100 ms still log immediately. The new asynchronous worker polls once per job and may submit the newest frame in the same job once the previous event is ready. It retains only one outstanding GPU completion query, and private slots cannot be reused until ready or safely retired.

The countdown changes only the overlay text (no per-second query refresh or launcher resize). Resume requires the original measurement geometry and a working DXGI source. If geometry changes during measurement, the run stops rather than mixing incompatible samples. A full Flow Launcher process exit ends the in-memory benchmark session.

### Command groups and benchmark profiles (2.1.30)

- `lg settings`: capture/performance, theme/preset and appearance settings, including the graphical settings dialog. For example `lg settings ddadirect on`, `lg settings source auto`.
- `lg test`: diagnostics, benchmark variants, stop and last completed report. `lg test benchmark` is the compact seven-stage run; `lg test benchmark full` uses seven normal result rows (actual size depends on Flow's configured result count); `lg test benchmark repeat` and `lg test benchmark full repeat` run two cycles in opposite order. `lg test last` shows the last complete report; `lg test benchmark stop` cancels. Legacy explicit commands still work.
- `lg`: basic enable, retry, refresh, theme sync and group navigation. The benchmark canonicalizes its query to the chosen `lg test benchmark...` variant and resumes on that same query after hide. Completed reports are stored locally in Diagnostics/last-benchmark.txt and survive another run or process restart. The recommendation ranks measured optical/source rates and long intervals; it never changes settings automatically. Actual window geometry is recorded.

The high-resolution timer now remains cadence owner in the opt-in compositor mode; composition assists only after a late timer tick. Async GPU completion is polled on its serial worker at 3ms one-shot intervals without flushing or spinning; this reduces an extra UI-frame wait but does not guarantee a particular end-to-end latency. Sustained D3DImage contention on the verified DDA path allows a bounded 1ms lease attempt after three misses and records deferral burst size/age. Native capture keeps zero-wait presentation. No Windows version is selected by OS name alone: successful native capture exclusion remains preferred, experimental DXGI remains guarded by its existing proof, and WGC fallback is retained. The target framework remains Windows 10 19041 / .NET 9; Windows 11 hardware validation is separate from build/WARP tests.

The benchmark currently compares verified DDA modes only (requires active live DXGI capture at 60 FPS); native/GDI and WGC remain available for normal use and diagnostics. The full profile requests seven normal result rows, not forced resizing; the report records actual dimensions. `lg settings` opens the command group; `lg settings open` opens the graphical settings. Existing explicitly typed aliases remain valid.

### Capture isolation and diagnostics (2.1.31)

The DDA capture worker, async optical worker and UI rendering now share an explicit access gate. Workers serialize native work, while the UI attempts acquisition without waiting and retains its previous image if busy. This addresses concurrent access to the shared device; it is not a guarantee against driver-wide stalls or WPF/native cleanup blocking. DDA recovery remains serial. GPU gate skips are reported separately from D3DImage lease contention; hidden intervals no longer inflate deferral burst duration. Experimental async ready frames older than 50 ms or more than 34 ms behind the newest source are discarded.

`lg settings ddaautocrop on/off` enables geometry-dependent compact capture (at least 25% smaller, settled for 300 ms); off by default. Existing manual choices remain unchanged. `lg test benchmark sources` compares Auto, WGC windows and guarded WGC monitor; append `repeat` for reverse-order repetition. Monitor fallback is explicitly marked and excluded from ranking. No claim of WGC monitor availability on layered Windows 10 windows. DXGI tuning benchmarks retain seven stages and now record acquisition/production rates, source age, gate skips and actual backend; source age is unavailable when no trustworthy timestamp exists. Ranking penalizes age above 25 ms when available. Hardware comparisons remain observational and must use the same scene, monitor, window geometry and visual settings.

The DirectComposition probe now supports `--compact` and `--benchmark` for controlled 712×131 / 712×479 presentation-only comparisons. This is intentionally a separate executable: no production DComp backend is injected into the layered WPF HWND. Deferred reset uses a nonblocking GPU gate and compositor lease, so a busy renderer can be retried on a subsequent presentation instead of waiting during reset. Full plugin/process shutdown still uses normal resource cleanup; driver-wide hangs are not ruled out.

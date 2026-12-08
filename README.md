<p align="center">
  <img src="assets/banner.svg" alt="Liquid Glass Pro Banner" width="100%" />
</p>

<h1 align="center">Liquid Glass Pro for Flow Launcher</h1>

<p align="center">
  <strong>True GPU-accelerated Apple Liquid Glass for Flow Launcher — real-time Snell bezel refraction, BK7 Cauchy edge dispersion, adaptive luminance compression, and axis-aligned specular hairlines.</strong>
</p>

<p align="center">
  <a href="https://github.com/naman-sharma-dev/Flow.Launcher.Plugin.LiquidGlassPro/releases/latest">
    <img src="https://img.shields.io/github/v/release/naman-sharma-dev/Flow.Launcher.Plugin.LiquidGlassPro?style=for-the-badge&color=38BDF8&labelColor=0F172A" alt="Latest Release" />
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
| **Zero-Copy GPU Pipeline** | `IDXGIOutputDuplication` crops the needed region directly (with `BitBlt` upload fallback for unsupported/spanning outputs); DXGI dirty/move rectangles avoid refreshing unchanged regions, and cached blur/optical passes run only when needed. Rendering pauses when hidden. |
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
   pm install https://github.com/naman-sharma-dev/Flow.Launcher.Plugin.LiquidGlassPro/releases/latest/download/Flow.Launcher.Plugin.LiquidGlassPro.zip
   ```
3. Restart Flow Launcher when prompted.

### Option 2: Manual Install
1. Download `Flow.Launcher.Plugin.LiquidGlassPro.zip` from [Releases](https://github.com/naman-sharma-dev/Flow.Launcher.Plugin.LiquidGlassPro/releases).
2. Extract it into `%APPDATA%\FlowLauncher\Plugins\Liquid Glass Pro\`.
3. Restart Flow Launcher.

---

## Requirements

- **OS:** Windows 10 (build `19041` / 2004+) or **Windows 11** (recommended, with *Transparency effects* enabled)
- **App:** [Flow Launcher](https://www.flowlauncher.com/) `2.0.0+` (`.NET 9.0`)
- **GPU:** Direct3D 11-compatible GPU *(automatically falls back to `ps_2_0` WPF `ShaderEffect` if D3D11/D3D9Ex is unavailable)*

---

## Rendering diagnostics and Windows compatibility

Run `lg diagnostics` to open a copyable report of the active backend, capture exclusion result and Win32 error, GPU adapter, monitor/DPI, front buffer, image source, preset and measured GPU output update rate. The diagnostics window follows the selected light/dark glass mode and respects system high contrast. Run `lg retry` to reset the renderer. The native fallback is a best-effort material request, not proof of optical refraction.

Windows 10 2004+ supports WDA_EXCLUDEFROMCAPTURE, but layered WPF windows can reject it. In that case the plugin briefly displays two tiny colored test markers and verifies that GDI SRCCOPY omits them while CAPTUREBLT includes them. Only a successful probe permits GDI-only optical rendering on that display (no DXGI). Layered windows use a rounded translucent WPF tint when optical capture is unavailable; native accent is disabled for them because it can draw a rectangular material outside the glass. Non-layered Windows 10 windows can request legacy Acrylic/Blur. Windows 11 build 22621+ can request the documented system backdrop on non-layered windows. Legacy accent policy is not a supported public contract; its visual success depends on OS and drivers. No capture is attempted without an exclusion path.

## Multiple displays and performance

The GPU renderer rebinds when the launcher moves to another monitor or Windows reports a display change. Capture uses physical desktop coordinates, including negative monitor origins. A region crossing multiple outputs, a rotated display, or an unsupported duplication adapter uses desktop-region BitBlt with GPU upload. If the GPU path is unavailable, the WPF fallback caps CPU capture at 15 FPS and reuses the blurred image for unchanged pixels. DisplayLink and mixed-DPI configurations should be verified on actual hardware.

## Building from Source

Requires the [.NET 9.0 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) on Windows:

```powershell
git clone https://github.com/naman-sharma-dev/Flow.Launcher.Plugin.LiquidGlassPro.git
cd Flow.Launcher.Plugin.LiquidGlassPro
dotnet publish Flow.Launcher.Plugin.LiquidGlassPro.csproj -c Release -o ./publish
```

*(Note: `D3DCompiler_47.dll` ships natively with Windows 10/11 — no external `fxc.exe` or Windows SDK installation required.)*

---

## License

Released under the [MIT License](LICENSE).

When desktop exclusion fails, Windows Graphics Capture composes up to four opaque background windows in front-to-back Z-order. Each source contributes only its visible, non-overlapping rectangles under the launcher. The worker samples at up to 60 Hz (capped by the configured optical FPS), composes cropped GPU textures on the renderer's D3D11 device when supported, skips unchanged uploads and backs off on repeated errors. Uncovered or unsupported areas use the pre-show desktop snapshot if available or neutral pixels; diagnostics report partial coverage. Layered or protected windows and the desktop itself may not be reproduced accurately. The visible launcher is never cloaked for capture. Windows may display its capture border; disabling it is not supported on Windows 10 build 19045. Eco disables periodic capture; `lg live` toggles it. All sessions stop when the launcher closes. Actual capture and optical FPS depend on hardware.

WGC frame pools are resized in place using actual ContentSize. Surface pixels outside the valid content are never used. During a transient capture failure, a valid pre-show snapshot can be used as a static optical backup for the current opening.

If native surface interop fails on a capture source, the worker can use the previous SoftwareBitmap readback path for that source. Diagnostics show GPU versus software crop counts; the fallback may have higher latency.

The GPU-direct path uses a shared D3D11 device with multithread protection and copies the composited backdrop directly to the optical shader. No per-frame CPU pixel readback/upload is required for supported WGC sources. If direct interop fails, the independent-device CPU transfer path remains available. Recently intersected capture sessions are retained briefly (750 ms, up to two inactive sources) to smooth transitions. The last completed image may be held briefly while a new source warms up; stale content is bounded and reported in diagnostics. Background target FPS is not a hardware performance guarantee.

Composition textures are pooled and returned only after the renderer has submitted its copy or a result has been discarded. The WPF presentation step uses a non-blocking lock and retains the previous frame when the compositor is busy. Diagnostics include the last capture worker duration and presentation deferrals. GPU-direct capture can fall back to CPU transfer while retaining GPU optical rendering.

WPF presentation now balances every completed D3DImage.TryLock call, including timeouts. A 3 ms wait increases to 8 ms after repeated contention; no unbounded wait is introduced in the per-frame path. Capture polling no longer invokes a second optical presentation loop, and resize detaches the old back buffer only under the acquired presentation lease. Diagnostics expose consecutive deferrals and lock duration.

The optical frame scheduler uses WPF composition timestamps and suppresses duplicate callbacks. Capture polling is independent and can request new frames without presenting twice per compositor tick.

### Experimental borderless DXGI capture

On Windows 10 build 16299 and later, `lg dda` toggles an experimental compatibility path (enabled by default in the test build). When ordinary display affinity is unavailable, the plugin verifies the actual visible launcher with a two-phase DXGI marker probe before using WCA_EXCLUDED_FROM_DDA. It rejects missing positive controls and retained markers. Black and near-black samples are accepted for an experimental visual trial because they may be genuine background pixels; the probe does not establish that the desktop behind the launcher is correctly reconstructed. A passed marker test selects a GPU-only Desktop Duplication snapshot on an unrotated output of the renderer's adapter; the full desktop is retained in GPU memory for movement over static backgrounds. WGC remains the automatic fallback, including indirect DisplayLink outputs which may not expose a compatible DXGI output. The experimental attribute is cleared when capture stops or the plugin detaches. The probe briefly draws two small colored markers in the launcher. If the result is black, recursive, or otherwise incorrect, use `lg dda` to return to WGC; the diagnostics distinguish a passed marker check from confirmed visual correctness. `lg retry` repeats the test; diagnostics show the result and active backend. This is not a guarantee of borderless capture on every driver, and the OS attribute is a compatibility API.

The experimental test temporarily changes only the launcher's own DDA exclusion attribute, which also affects other Desktop Duplication consumers while it is active. It does not modify global Windows capture settings or suppress the WGC system indicator. The initial prototype retains one full-output GPU texture; only the required region feeds the optical shader. No measured improvement on specific hardware is claimed until tested.

The DXGI probe uses a dedicated D3D11 device on the renderer's adapter and samples up to 12 desktop frames per phase within a 1.2-second acquisition budget (excluding driver call latency). Pointer-only updates do not count. The diagnostic reports how many actual desktop frames were sampled. This avoids rejecting a single initial black frame and avoids staging-map synchronization on the renderer's context.

### Extended rendering journal

Diagnostics are enabled by default from plugin initialization. `lg diagnostics` includes the startup and latest technical events from the current session, plus startup/recent events from the previous session. Copy or save the entire report after reproducing a monitor transition. Logs are written locally by a bounded background writer under `%LOCALAPPDATA%\\FlowLauncher\\LiquidGlassPro\\Diagnostics`; five recent sessions are retained, with a preserved startup segment and two rotating recent segments (about 3 MiB per session). The report keeps the first 100 and latest 1,400 current-session events, with omissions explicitly marked. No screenshots, captured desktop pixels (apart from the two diagnostic marker samples), search queries or window titles are logged. Disk errors do not disable rendering. Per-second performance summaries include capture worker average/max duration, slow results, busy age, and presentation statistics. No capture policy is changed by the journal.

DXGI probing now waits for 400 ms of stable physical window bounds. A probe interrupted by motion or visibility changes does not consume the failure budget; inconclusive results retry with bounded backoff (up to three failures), while a rejected attribute or repeated genuine failures retain WGC until explicit retry or display change. Probe workers are serialized and canceled when obsolete. Monitor switches cancel stale capture epochs; WGC checks cancellation between source windows. Native driver calls already in progress may still take time to return. A window spanning outputs still uses the compatibility path.

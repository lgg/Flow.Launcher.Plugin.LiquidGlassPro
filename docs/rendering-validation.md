# Rendering regression checklist

Run on Windows 10 22H2 and Windows 11 with Flow Launcher 2.x. Compare against the upstream build using identical window size and presets. In Task Manager observe CPU, GPU 3D/Copy and dedicated/shared memory; record actual values instead of assuming a speedup.

| Scenario | Expected result |
|---|---|
| 15/30/60/120 FPS with continuous sweep | Configured cap applies to animation; frame cadence bounded by display composition |
| 0 FPS, any sweep setting | Static image; refresh after opening, geometry or settings changes; no continuous sweep |
| Static desktop with no sweep | No optical draws after capture/contrast settle, including updates outside the capture region |
| Static desktop with animated sweep | Blur reused between desktop updates |
| GPU adaptive contrast | Nonblocking staging read; no CPU wait for luminance |
| CPU fallback | Max 15 FPS for regular refresh, unchanged pixels skip blur |
| Eco preset | 15 FPS, no sweep, no open animation, 8 px blur |
| Hide/reopen repeatedly | No background capture while hidden; new backdrop on open |
| Secondary display to left/above primary | Correct background with negative origin |
| Different DPI (100/150/200%) | Correct region, radius and position after moving |
| Window spans two outputs | GDI region upload, no clipped/wrong-monitor image |
| Portrait monitor | GDI path, correct orientation |
| DisplayLink dock or hybrid GPU | GPU upload fallback or WPF fallback; no crash or stale image |
| Disconnect/reconnect monitor, resolution change | Reinitialize capture; next visible frame uses current topology |
| Lock/unlock and sleep/resume | No dead renderer; reopen recovers; front-buffer return invalidates the image |
| Desktop gap/offscreen padding | No out-of-bounds GPU copies; no stale uninitialized pixels |
| Change theme/blur/contrast settings | Current visual settings take effect; no stale cached blur |

Manual hardware results are required before claiming DisplayLink compatibility.

## Windows 10 compatibility and diagnostics

- Run `lg diagnostics` after opening on a patterned desktop. Verify the report names the actual rendered backend, not merely the requested preset.
- If affinity fails on a layered HWND, the two-marker GDI probe must pass before any GDI-only optical capture. Test both pass and fail cases; if it fails, native Acrylic/Blur is only a best-effort request and a tinted WPF background remains.
- Move to another monitor and change DPI; a previous probe must not authorize capture on a different display. Spanning windows without WDA use the native/tint fallback.
- Run `lg retry`, disable/re-enable the plugin, switch presets and close during the probe; confirm no markers or native material remain after detach.
- Compare diagnostics with actual visual output, especially D3DImage on layered WPF windows and Windows 10 DisplayLink. Native API success is not proof of blur.

## Static snapshot and diagnostics appearance

- On Windows 10 with failed WDA, open over a patterned desktop. Verify `Static snapshot: True` and `capture: Hidden-window desktop snapshot (static)` or inspect the diagnostic reason if unavailable.
- Move between monitors and reopen after a long pause; verify no image from the wrong display or stale snapshot is used. Change presets while open and confirm optical settings apply to the static background.
- Run diagnostics with dark and light presets, check text contrast, copy/close buttons and native title bar; also verify Windows high contrast.

## Backdrop layout and clipboard regression

- With a 700×131 DIP launcher and a tall source image, the backdrop layer must arrange at 700×131 DIP, not at the natural image height. Verify the root DIP and image layout in diagnostics at several result counts and DPI scales.
- If the system clipboard is busy, Copy report should retry without blocking the UI or opening a modal error. Save report must work independently of the clipboard. Close during a retry and confirm the operation is canceled.

## No-cloak window capture (Windows 10)

- Open over a maximized browser, scroll without moving Flow Launcher, and check that capture/changed counters advance. No temporary DWM cloak is allowed while visible. Windows may display its capture border.
- Move and resize repeatedly; check rounded layer clipping and no pixels outside the root. Close and reopen while a worker is busy; session must stop and outdated frames must not be published.
- Place across overlapping application windows; verify the visible parts compose in Z-order. Across unsupported regions or monitor boundaries, verify explicit partial/static fallback. Test protected/black frames (preserve OS-redacted black content) and capture unavailable. Disable `lg live` and verify the session stops, then use manual refresh.

- Verify a new D3DImage shared surface is attached only after its first completed GPU pass. Check repeated resizing at mixed DPI and ensure no extra rectangular area appears outside the rounded backdrop.

## WGC size recovery and layered fallback

- Test a maximized browser on a monitor at (3840,-3) with a 1920x1080 visible area and a larger invisible outer border. WGC ContentSize changes must recreate the existing pool, not restart the session from the old size. Verify diagnostics report the actual content dimensions.
- Force WGC failure after a successful pre-show snapshot: optical rendering should remain on the same display with explicit static source diagnostics. On unsupported geometry with no valid snapshot, only a rounded WPF tint should remain on layered HWNDs (no native Acrylic rectangle).
- Repeated identical layout events must not continually increment the capture generation or prevent a new frame from being accepted.

## Multi-window real-time capture

- Place the launcher across two adjacent browsers or overlapping Explorer/browser windows. Verify both visible parts, Z-order and no pixels from hidden parts of the back window. Diagnostics should report two source windows and full live coverage.
- Scroll continuously with the launcher stationary; compare accepted/s, changed/s and optical GPU FPS. Target background rate is 30 FPS, not a guaranteed measured rate. Test 15 FPS and Eco, window resize, source replacement, and close/reopen.
- Verify only cropped regions are copied from WGC GPU surfaces, frame pools and staging resources are reused, and capture indicators disappear when the launcher closes. Test the neutral/pre-show partial path on the desktop and unsupported layered windows.

## Direct GPU and source transitions

- Move the launcher continuously between one and two overlapping windows; do not reset the renderer on source count changes. Check for brief transition holds instead of WPF tint flashes. Verify no stale frame remains after close or a monitor change.
- With 60 FPS configured, scroll a browser while the launcher is stationary. Compare background accepted/s, changed/s and optical FPS. `GPU-direct: True` should be reported when same-device interop works; test CPU transfer fallback too. Actual performance on UHD 620 and DisplayLink requires hardware verification.

- During a WPF compositor lock or a source session warm-up, do not switch to the software renderer. Inspect presentation deferral count and capture worker time. If GPU-direct transfer is unavailable, the CPU-transfer capture path should still feed the GPU optical shader where possible.

## WPF presentation recovery

- Force repeated TryLock timeouts; every attempt must release WPF's nested lock count and later presentation must resume. Regression checks model the actual WPF LockImpl semantics and exercise reacquisition on a D3DImage.
- Move between one and two background windows while scrolling, resize the results list, and verify optical output never permanently stops while GPU capture continues. Check consecutive deferrals and lock wait milliseconds. Hardware presentation still requires the actual Windows 10/DisplayLink setup.

## Experimental DXGI exclusion

- Use a bright patterned background, keep the launcher stationary for the two-phase probe, and inspect `Experimental DXGI exclusion` in diagnostics. Both normal DDA control pixels must match the visible marker colors, and both excluded samples must differ from their marker colors. Black or near-black samples may pass for the visual trial but must not be interpreted as proof of clean background.
- If the marker check passes, inspect actual glass over a scrolling page and several overlapping windows; ensure no recursion, no capture border, no unexpected black regions and a GPU-direct DXGI source. Test internal/HDMI/DisplayLink outputs separately. Verify WGC fallback after an unsupported output, DDA access loss or a failed probe.
- Close or disable the launcher during either probe phase and verify the marker is removed and the attribute restored. Toggle `lg dda` off to return to WGC; `lg retry` retries. Check movement, resizing and monitor changes while a capture worker is busy. No physical hardware result is assumed from CI.

- With a bright moving test page, verify the underlying pattern actually moves through the glass. If the output is black or incorrect, disable the experiment with `lg dda`. Repeat over a dark page to ensure a genuine dark background does not cause a false rejection.

- Retry over a bright moving test page with the launcher stationary. Confirm the probe ignores initial black frames until both positive controls appear, skips pointer-only frames and reports sample counts. Verify a missing positive control still preserves WGC; the isolated diagnostic device should not map the renderer's context.

## Persistent diagnostics

- Start Flow Launcher, open the test page and confirm the startup journal starts at plugin initialization. Move the launcher between outputs, reproduce fallback or yellow borders, and copy `lg diagnostics` before retrying. Check monitor IDs/bounds, DDA-GATE, DDA-PROBE, WGC session start/stop, GPU resets, worker results and PERF events.
- Restart Flow Launcher and verify previous startup/recent events appear. Check local files persist, bounded memory and rotating disk segments, and graceful degradation if the log directory is inaccessible. Confirm no captured image content or launcher queries enter logs.

- On a monitor with a successful DXGI trial, move the launcher continuously across two outputs, then stop completely inside the destination. Check that the journal reports stabilization and interrupted probes without exhausting the retry budget. Repeat back and forth and close/reopen after a cancellation; DXGI should retry automatically when eligible. An unsupported output must not retry indefinitely. Inspect worker cancellations and verify there is no concurrent probe readback after a canceled probe.

## Multi-output DXGI and retained GPU resources

- Verify each monitor individually, then move repeatedly between verified adjacent outputs. In diagnostics inspect cached outputs and active DXGI; no WGC session should be required for fully covered regions. Repeat on unverified, rotated or different-adapter outputs to confirm safe fallback. Test mixed DPI and display topology changes, which invalidate verification.
- Close and reopen the launcher several times on a verified display. No capture should continue while hidden; the default GPU device should remain initialized. Verify no previous-opening content is presented and the GPU initialization count stays stable.
- Scroll the test page and compare GPU pass time, CPU submission time, worker delay, capture FPS and presented FPS. Repeat with Blur 2 and Blur 12; wide-blur intermediate downsampling must preserve the optical effect visually. Timestamp queries may be unavailable; they must never block rendering.

## Independent DXGI stream and mixed-DPI transitions

- Visit each display once, then cross back and forth across 100% and 150% scaling. Verify that DPI-only changes retain cached outputs, physical topology changes invalidate them, and a three-pixel physical gap is filled neutrally rather than activating WGC. An unverified output or a larger uncovered region must not be synthesized.
- Inspect `PACING` and `DDA-STREAM` events during stationary scrolling and while moving. Producer polls, produced frames, delivered frames and unique WPF callbacks are distinct measures. Verify that no stale queued frames accumulate, closing cancels the stream and releases the mailbox, and failures revert to WGC. Check the high-resolution timer flag. Compare UI render wall time and presentation deferrals with version 2.1.16. Verify steady-size and resized surfaces visually; no change to the full-resolution optical shader.

## Independent presentation and physical geometry

- Run at 60 FPS over the moving test page; compare `PACING` pulse requests, pulse UI, unique WPF callbacks and submitted optical frames. `DWM` reports system-wide timing, `DISPLAY-RATE` reports display modes, `DDA-INPUT` counts actual native acquisitions, accumulated frames, timeouts, pointer-only and relevant frames. Do not equate any of these with physically displayed plugin frames.
- Move quickly across already verified outputs, including one-pixel edge strips in the physical desktop gap. Verify the padded region stays stable during small movements; old geometry is discarded and refreshed. Confirm no previous-opening image is shown. Compare surface allocations and cache hits after resizing and reopening. Cross-display transition hold is capped at 150 ms for nonmatching monitors. Verify high contrast and disabled mode still stop the live path.

## Resumable benchmark and measured recommendation

- Pause during warmup or measurement; reopen or retype the original command. Verify completed stages and measured seconds are retained, and warmup restarts. Move the window and verify only the incomplete stage is repeated; relocation prevents automatic ranking. A different display or size must wait for compatible geometry.
- Complete a comparable run; verify the Apply recommended configuration and View benchmark report results appear without changing the query manually. Select Apply and restart Flow; verify exactly the measured capture flags persist, with optical appearance unchanged. Incomplete, relocated or all-fallback runs must not offer Apply.
- Compare crop+direct against crop+direct+singlepoll using the same moving background. Check optical/accepted rates, source age, long intervals and gate skips; single poll must not change shader output or fallback requirements.

## v2.1.33 regression and comparison notes

Automated CI covers policy, WPF lease/layout/host guards and WARP image equivalence. WARP is not a GPU performance benchmark. The standalone probe and isolated WPF host are separate optional artifacts. For interactive testing, type into the WPF input, resize, move between monitors, minimize/restore and close; verify native rendering is confined to the reserved region, reports physical client dimensions, stops cleanly on unsupported creation or device loss, and does not steal focus. The layered Flow window is deliberately excluded. No manual result is assumed by a green build.

Compare Original and Optimized with the same quality settings. For each repeat profile keep the same moving scene, monitor, DPI and window size. Examine distinct source submissions, stage P95/P99, long intervals, actual paths, capture/crop/shared byte estimates and process-wide resource samples. A relocated or fallback-contaminated run must not create a new recommendation; a previously saved compatible recommendation remains explicitly available. Inspect JSON/CSV alongside QPC ETW events. Scanout FPS remains unavailable unless independently attributed; do not substitute WPF submission or global DWM counts.

## Capture/native follow-up hardware matrix

- Windows 10: verify original defaults; enable WGC events, inspect arrival/frame/copy counts and idle watchdog, change window geometry/stacking, hide/show, resize, move monitor, then disable events. Confirm no stale/foreign pixels. Verify modern WGC request is reported as fallback. Test DuplicateOutput1 only on supported adapter and check the actual proof/backend; reset by toggling or retry.
- Windows 11 24H2+: repeat with WGC modern options, confirm both options are actually active or reported as fallback. Dirty metadata is diagnostic only; compare full-frame validity and protected content handling.
- Native probes: run identical compact/full timed DXGI and composition API trials on one visible monitor. Record CSV, GPU times, copy costs, CPU and memory. Reject resize, monitor/DPI change and loss; unsupported capability is not a performance result. Run isolated WPF child with both backends and verify input remains independent.
- Profiling: use the packaged local collector; inspect attributed CPU/GC/GPU traces before deciding to move managed code to a native ABI. No hardware throughput, visual or scanout claim follows from a green build.

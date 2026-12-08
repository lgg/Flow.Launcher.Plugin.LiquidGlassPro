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

## Snapshot lifecycle / refresh

- On Windows 10 with failed WDA, open over image A, close, scroll to image B, reopen without restarting. The new background capture counter/UTC must advance and the displayed image must be B.
- Move within a display and between displays; after the movement settles, snapshot must be replaced with a fresh one. An unavailable or spanning capture must show safe fallback, never stale pixels from another monitor.
- Use `lg refresh background` while visible, then enable `lg live` and scroll a background window. Check update rate, possible flicker, focus and input. Disable periodic refresh if it is distracting. With FPS 0, periodic refresh is suppressed.
- Verify no temporary cloak for verified live capture; close during a refresh and ensure the launcher remains usable.

## Worker regression

- Drag repeatedly; diagnostic generation advances and only the latest accepted snapshot is used. Change monitor or close/reopen during a worker capture; late frames must be discarded.
- Turn on `lg live`; on a static desktop, captures increase while changed frames stop increasing after the capture bounds stabilize. Scroll behind the launcher and check that changed frames increase.
- Check the 350 ms cloak watchdog, shutdown/disable while capturing, and the absence of a persistent hidden window. This must be validated on the actual Windows 10 desktop; unit tests cover request acceptance, not DWM behavior.

## No-cloak window capture (Windows 10)

- Open over a maximized browser, scroll without moving Flow Launcher, and check that capture/changed counters advance. No temporary DWM cloak is allowed while visible. Windows may display its capture border.
- Move and resize repeatedly; check rounded layer clipping and no pixels outside the root. Close and reopen while a worker is busy; session must stop and outdated frames must not be published.
- Place across overlapping application windows or monitor boundaries; verify a safe fallback instead of a wrong single-window image. Test protected/black frames and capture unavailable. Disable `lg live` and verify the session stops, then use manual refresh.

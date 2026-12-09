# Key recommendations and stall investigation

- Complete, stable Key runs rank eligible DXGI configurations with actual source, frame interval and freshness measurements, CPU and copy costs. Fallback modes are excluded. Results are provisional and applied only explicitly; the exact capture and shader settings are restored by the rollback action.
- View ranking, confirm the top two in ABBA order (48 seconds nominal), or restore the previous settings. Key remains 12 stages, 2m24s nominal and a 180-second active deadline.
- DWM diagnostic timing no longer blocks the UI. Reports include per-window geometry, mailbox drain, render and sampling maxima and the slowest observed native operation.
- Keep latest-only capture with bounded pressure relief during UI stalls. Preserve verified ROI and adjacent monitor coverage.
- Async consumes completed work before submitting more, uses bounded freshness and a completion-based watchdog, and retains synchronous fallback.

The actual cause of hardware stalls and visual correctness at monitor edges require target-machine validation. No scanout FPS claim or automatic settings application.

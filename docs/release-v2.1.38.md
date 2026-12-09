# Capture and presentation optimization

Hardware screening (v2.1.36, Windows 10, UHD 620, 1068×197 physical pixels, 150% DPI) recorded 21/21 stages. Baseline: 28.67 WPF submissions/s, 16.48 distinct source submissions/s, 1.37 average logical CPU cores (whole process), 352.2 MiB/s DDA capture copies and 319.47 ms P99. Crop+direct+singlepoll: 37.71 submissions/s, 19.85 distinct/s, 0.44 cores, 215.25 MiB/s and 251.73 ms P99. Clock+crop+direct: 23.37 distinct/s. Sampled GPU passes were typically under 1 ms; a last-window UI queue maximum was 190.48 ms and maximum completed WPF deferral burst 365.7 ms. This is screening evidence, not causal proof or physical scanout FPS.

- Reduce shared GPU gate hold time by validating DDA metadata and WGC input surfaces before immediate-context operations. Avoid unnecessary topology allocations and repeated DDA cleanup in WGC mode.
- Move mailbox texture release outside its stream state lock.
- Avoid redundant private optical submissions when a steady WPF surface repeatedly refuses a presentation lease. Keep the existing frame and bounded lock policy. Yield the pulse to WPF rendering priority after repeated lease refusals; restore normal priority after recovery.
- Improve direct ROI eligibility at a desktop gap while preserving real adjacent-display pixels. Prime the ROI before trusting unchanged metadata.
- Recover a transient async stall once after a cooldown; stale frames are not presented, and synchronous rendering remains the fallback.
- Explicit balanced profile and two combined quick candidates. 23 stages, 5m22s nominal, unchanged 350s uninterrupted deadline. Original/optimized shader comparison remains separate; no automatic profile selection.
- Report actual async and ROI frame counts, fallback reasons, WPF contention and copy metrics. Throttle verbose quick-mode logging while preserving window measurements.

Actual gains, visual equivalence at monitor edges, and remaining rare stalls require target-machine validation. No speculative native rewrite.

# Faster benchmark screening

- Key: 12 stages, 2m24s nominal, three-minute uninterrupted deadline. Keep nine seconds of measurements per mode and repeat the baseline to expose drift.
- Smoke: four stages, 40 seconds nominal, one-minute deadline. Intended for basic regressions, not ranking.
- Deep: three alternating render cycles (13m45s nominal); existing Quick, source and optics commands are unchanged.
- Both short profiles retain telemetry, pause/resume, geometry recovery, exports, fallback checks and the total countdown. No automatic settings selection.
- Key optics stages use identical capture settings. Completed compatible runs retain per-profile history and report previous-run deltas; the background workload must still be held constant.

Target-machine timing and visual/performance equivalence remain to be verified.

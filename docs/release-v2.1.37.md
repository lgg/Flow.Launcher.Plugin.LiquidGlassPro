# Benchmark progress and stall diagnostics

- Always show total remaining work during warmup, measurement, setup, recovery and pause, with the separate quick time limit and zero on completion.
- Include UI dispatcher queue and callback maximum timings, sampled GPU pass timings, CPU/RAM, copy rates and mailbox drops in the text report. Export UI maxima in JSON and CSV.
- Keep compact quick mode, existing 21 stages and the 350-second active deadline. No automatic rendering configuration changes based on short screening.

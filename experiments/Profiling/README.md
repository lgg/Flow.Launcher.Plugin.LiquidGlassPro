# Local profiling and native acceleration decision

Install the .NET diagnostics CLI with `dotnet tool install --global dotnet-trace` if missing. Open Flow, select the same window, adapter, monitor, DPI, optical preset and source profile for both trials. Use the native probe as a repeatable moving background (do not cover it with another window). Start a benchmark stage, then collect a 30-second trace:

```powershell
Get-Process Flow.Launcher
.\Collect-RenderingProfile.ps1 -TargetPid 1234 -Seconds 30 -OutputDirectory .\profiles
```

Replace the example PID. Optional `-GpuTrace` starts WPR GeneralProfile and GPU profiles (administrator, Windows Performance Recorder installed; check `wpr -profiles`); the script stops only a recording it started. Do not run during another WPR session. `-BenchmarkJson` copies an already completed benchmark export beside the trace. Repeat under the same conditions. The collection includes CPU samples, runtime GC events and plugin ETW events; analyze allocation stacks where the runtime emits them, and use WPA/GPUView for GPU queues, compositor/presentation and native CPU attribution. The topN summary is only a starting point, not evidence of exclusive plugin cost. Traces can contain personal window/process/path information; keep them local and review before sharing.

## Decision gate (no speculative native rewrite)

A native worker is a candidate only when at least two comparable runs attribute a contiguous managed/COM hot path to >= max(2 ms, 25% of frame budget) at p95, and a realistic coarse-ABI design predicts >=20% CPU reduction without GPU/presentation dominating. Exclude fallback, monitor/DPI/geometry/optics changes, differing workload and incomplete attribution. A candidate still requires an isolated equivalent-output implementation, bounded ownership, Win10 fallback, no regression in frame age/latency, allocation, or output correctness. The script's self-test checks the conservative decision policy; it deliberately does not convert an unattributed process trace to a recommendation.

**Current decision: NO-GO for rewriting a hot path in Rust/C++.** The repository has shader equivalence tests, copy/submission instrumentation and GPU-native D3D11 work, but no comparable hardware traces attributing a material managed/COM bottleneck. A new native DLL in the production plugin would therefore be speculative. The optional native presentation probe is a different API experiment, not evidence that moving managed orchestration is faster.

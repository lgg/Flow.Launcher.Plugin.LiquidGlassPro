#requires -Version 5.1
[CmdletBinding()]
param(
    [int]$TargetPid = 0,
    [ValidateRange(10,120)][int]$Seconds = 30,
    [string]$OutputDirectory = (Join-Path $PWD 'LiquidGlass-profile'),
    [string]$BenchmarkJson,
    [switch]$GpuTrace,
    [switch]$SelfTest
)
$ErrorActionPreference = 'Stop'
function Get-NativeDecision($Evidence) {
    # Never infer a native bottleneck from whole-process CPU or GPU pass timing.
    if (!$Evidence -or @($Evidence).Count -lt 2) { return 'NO-GO: two attributed comparable traces required' }
    $key = $Evidence[0].WorkloadKey
    if ([string]::IsNullOrWhiteSpace($key)) { return 'NO-GO: missing workload identity' }
    foreach ($e in $Evidence) {
        if ($e.WorkloadKey -ne $key -or !$e.Attributed -or !$e.Equivalent -or $e.Fallback -or
            $null -eq $e.FrameBudgetMs -or $null -eq $e.ManagedPathP95Ms -or $null -eq $e.ExpectedCpuReductionPct) {
            return 'NO-GO: incomparable or unattributed evidence'
        }
        foreach ($n in @($e.FrameBudgetMs,$e.ManagedPathP95Ms,$e.ExpectedCpuReductionPct)) {
            if ([double]::IsNaN([double]$n) -or [double]::IsInfinity([double]$n) -or $n -lt 0) { return 'NO-GO: invalid measurements' }
        }
        if ($e.FrameBudgetMs -le 0 -or $e.ExpectedCpuReductionPct -gt 100 -or
            $e.ManagedPathP95Ms -lt [Math]::Max(2,0.25*$e.FrameBudgetMs) -or
            $e.ExpectedCpuReductionPct -lt 20 -or $e.GpuOrPresentDominates) {
            return 'NO-GO: insufficient material managed-path savings'
        }
    }
    return 'CANDIDATE ONLY: benchmark isolated coarse ABI; no automatic production change'
}
if ($SelfTest) {
    if ((Get-NativeDecision $null) -notlike 'NO-GO*') { throw 'Missing evidence accepted' }
    $sample = [pscustomobject]@{WorkloadKey='test';Attributed=$true;Equivalent=$true;Fallback=$false;FrameBudgetMs=16.67;ManagedPathP95Ms=5;ExpectedCpuReductionPct=25;GpuOrPresentDominates=$false}
    if ((Get-NativeDecision @($sample,$sample)) -notlike 'CANDIDATE*') { throw 'Valid candidate rejected' }
    $sample.Fallback=$true
    if ((Get-NativeDecision @($sample,$sample)) -notlike 'NO-GO*') { throw 'Fallback accepted' }
    $sample.Fallback=$false; $sample.ManagedPathP95Ms=1
    if ((Get-NativeDecision @($sample,$sample)) -notlike 'NO-GO*') { throw 'Immaterial bottleneck accepted' }
    Write-Output 'PASS: profiling evidence policy'
    exit 0
}
if ($TargetPid -le 0) { throw 'Pass -TargetPid with the Flow Launcher process ID.' }
$process = Get-Process -Id $TargetPid -ErrorAction Stop
if ($process.ProcessName -notlike 'Flow.Launcher*') { throw 'Target must be Flow Launcher.' }
$trace = Get-Command dotnet-trace -ErrorAction Stop
$root = New-Item -ItemType Directory -Force -Path $OutputDirectory
$stamp = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ')
$prefix = Join-Path $root.FullName $stamp
$duration = [TimeSpan]::FromSeconds($Seconds).ToString('hh\:mm\:ss')
$wprStarted = $false
try {
    if ($GpuTrace) {
        $wpr = Get-Command wpr.exe -ErrorAction Stop
        & $wpr.Source -start GeneralProfile -start GPU -filemode
        if ($LASTEXITCODE -ne 0) { throw 'WPR did not start. Check administrator access, available profiles and existing trace sessions.' }
        $wprStarted = $true
    }
    & $trace.Source collect --process-id $TargetPid --duration $duration --output "$prefix.nettrace" --providers 'Microsoft-DotNETCore-SampleProfiler,Microsoft-Windows-DotNETRuntime:0x1:5,FlowLauncher-LiquidGlassPro:0xFFFFFFFFFFFFFFFF:4'
    if ($LASTEXITCODE -ne 0) { throw 'dotnet-trace collection failed' }
} finally {
    if ($wprStarted) {
        & $wpr.Source -stop "$prefix.etl"
        if ($LASTEXITCODE -ne 0) { Write-Warning 'WPR stop failed; inspect your trace session before retrying.' }
    }
}
if ($BenchmarkJson) {
    $b = Get-Item -LiteralPath $BenchmarkJson
    if ($b.Length -gt 2097152) { throw 'Unexpected benchmark export size' }
    $report = Get-Content -LiteralPath $b.FullName -Raw | ConvertFrom-Json
    if (!$report.Stages -or $report.Width -le 0 -or $report.Height -le 0) { throw 'Invalid benchmark export' }
    Copy-Item -LiteralPath $b.FullName -Destination "$prefix.benchmark.json"
}
& $trace.Source report "$prefix.nettrace" topN -n 30 | Out-File "$prefix.topN.txt" -Encoding utf8
if ($LASTEXITCODE -ne 0) { Write-Warning 'TopN summary unavailable; inspect the .nettrace in PerfView or Visual Studio.' }
[pscustomobject]@{
    StartedUtc=$stamp; TargetPid=$TargetPid; Seconds=$Seconds
    Decision=(Get-NativeDecision $null)
    Note='Process-level trace and counters are not attributed plugin-only measurements. Inspect call stacks and ETW/GPU timing before considering native code.'
} | ConvertTo-Json | Set-Content "$prefix.metadata.json" -Encoding utf8
Write-Output "Local trace files: $prefix.*"

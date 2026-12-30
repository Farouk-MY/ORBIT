<#
.SYNOPSIS
  ORBIT P0-06 Comparative Benchmark & Stability Harness (WPF .NET 10 vs Tauri 2 React/TS).
  Implements experiments/P0-06/benchmarks/methodology.md:
  - Release builds only, one candidate at a time, alternating order (A, B, A, B).
  - Parent-chain process-tree resolution (never matches msedgewebview2 globally).
  - Locale-proof Win32 PdhAddEnglishCounterW for Private Working Set, GPU Engine %, and GPU Memory on German Windows.
  - 10+ warm startups, 30+ show/hide/expand/collapse latencies, steady-state CPU/RAM/GPU across all states,
    5-min & 10-min idle soak, stability stress + forced-kill orphan checks, and release footprint inventory.
#>
param(
    [int]$WarmRunsPerCandidate = 10,
    [int]$IdleSoakSeconds = 600
)

$ErrorActionPreference = "Stop"
$p006Root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$wpfExe = Join-Path $p006Root "orbit-wpf-poc\bin\Release\net10.0-windows\Orbit.P006.Wpf.exe"
$tauriExe = Join-Path $p006Root "orbit-tauri-poc\src-tauri\target\release\orbit-tauri-poc.exe"
$rawOutPath = Join-Path $p006Root "benchmarks\raw-results.json"

if (-not (Test-Path $wpfExe)) { throw "Missing WPF Release binary: $wpfExe" }
if (-not (Test-Path $tauriExe)) { throw "Missing Tauri Release binary: $tauriExe" }

# Embedded C# PdhAddEnglishCounterW helper so localized German Windows counters work reliably
Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public sealed class PdhEnglishSampler : IDisposable
{
    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const uint PDH_FMT_LARGE  = 0x00000400;
    private const uint PDH_MORE_DATA  = 0x800007D2;

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_DOUBLE
    {
        public uint CStatus;
        public double doubleValue;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PDH_FMT_COUNTERVALUE_ITEM_DOUBLE
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string szName;
        public PDH_FMT_COUNTERVALUE_DOUBLE FmtValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr hCounter, uint dwFormat, ref uint lpdwBufferSize, out uint lpdwItemCount, IntPtr ItemBuffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr hQuery);

    private IntPtr _query;
    private IntPtr _cPid;
    private IntPtr _cPrivWs;
    private IntPtr _cGpuUtil;
    private IntPtr _cGpuDed;
    private IntPtr _cGpuShared;
    private bool _hasGpu;

    public PdhEnglishSampler()
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0)
            throw new InvalidOperationException("PdhOpenQueryW failed.");

        PdhAddEnglishCounterW(_query, @"\Process(*)\ID Process", IntPtr.Zero, out _cPid);
        PdhAddEnglishCounterW(_query, @"\Process(*)\Working Set - Private", IntPtr.Zero, out _cPrivWs);
        uint r1 = PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _cGpuUtil);
        uint r2 = PdhAddEnglishCounterW(_query, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out _cGpuDed);
        uint r3 = PdhAddEnglishCounterW(_query, @"\GPU Process Memory(*)\Shared Usage", IntPtr.Zero, out _cGpuShared);
        _hasGpu = (r1 == 0 && r2 == 0 && r3 == 0);
        PdhCollectQueryData(_query);
    }

    private Dictionary<int, long> _lastPrivWsByPid = new Dictionary<int, long>();

    private PDH_FMT_COUNTERVALUE_ITEM_DOUBLE[] ReadItemsArray(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return Array.Empty<PDH_FMT_COUNTERVALUE_ITEM_DOUBLE>();
        uint bufSize = 0;
        uint count = 0;
        uint st = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, out count, IntPtr.Zero);
        if (st != PDH_MORE_DATA || bufSize == 0) return Array.Empty<PDH_FMT_COUNTERVALUE_ITEM_DOUBLE>();

        IntPtr buf = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            st = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, out count, buf);
            if (st != 0) return Array.Empty<PDH_FMT_COUNTERVALUE_ITEM_DOUBLE>();
            var arr = new PDH_FMT_COUNTERVALUE_ITEM_DOUBLE[count];
            int itemSize = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM_DOUBLE>();
            for (int i = 0; i < count; i++)
            {
                IntPtr ptr = IntPtr.Add(buf, i * itemSize);
                arr[i] = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM_DOUBLE>(ptr);
            }
            return arr;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    public double GetLastPidPrivateWsMb(int pid)
    {
        return _lastPrivWsByPid.TryGetValue(pid, out long bytes)
            ? Math.Round(bytes / (1024.0 * 1024.0), 2)
            : 0.0;
    }

    public void Collect() => PdhCollectQueryData(_query);

    public (long PrivateWsBytes, double GpuPercent, long GpuDedicatedBytes, long GpuSharedBytes, string GpuAdapters) SampleForPids(int[] targetPids)
    {
        PdhCollectQueryData(_query);
        var pidSet = new HashSet<int>(targetPids);
        var pidItems = ReadItemsArray(_cPid);
        var wsItems = ReadItemsArray(_cPrivWs);

        long totalPrivWs = 0;
        var byPid = new Dictionary<int, long>();
        int n = Math.Min(pidItems.Length, wsItems.Length);
        for (int i = 0; i < n; i++)
        {
            int p = (int)Math.Round(pidItems[i].FmtValue.doubleValue);
            if (pidSet.Contains(p))
            {
                long wsBytes = (long)Math.Round(wsItems[i].FmtValue.doubleValue);
                totalPrivWs += wsBytes;
                byPid[p] = byPid.TryGetValue(p, out long prev) ? prev + wsBytes : wsBytes;
            }
        }
        _lastPrivWsByPid = byPid;

        double gpuUtil = 0.0;
        long gpuDed = 0;
        long gpuShared = 0;
        var adapters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (_hasGpu)
        {
            var utilItems = ReadItemsArray(_cGpuUtil);
            for (int i = 0; i < utilItems.Length; i++)
            {
                string key = utilItems[i].szName ?? string.Empty;
                double val = utilItems[i].FmtValue.doubleValue;
                foreach (int pid in pidSet)
                {
                    if (key.StartsWith("pid_" + pid + "_", StringComparison.OrdinalIgnoreCase))
                    {
                        gpuUtil += val;
                        int physIdx = key.IndexOf("phys_", StringComparison.OrdinalIgnoreCase);
                        if (physIdx >= 0 && val > 0.01)
                        {
                            int end = key.IndexOf('_', physIdx + 5);
                            adapters.Add(end > physIdx ? key.Substring(physIdx, end - physIdx) : key.Substring(physIdx));
                        }
                    }
                }
            }

            var dedItems = ReadItemsArray(_cGpuDed);
            for (int i = 0; i < dedItems.Length; i++)
            {
                string key = dedItems[i].szName ?? string.Empty;
                foreach (int pid in pidSet)
                {
                    if (key.StartsWith("pid_" + pid + "_", StringComparison.OrdinalIgnoreCase))
                        gpuDed += (long)Math.Round(dedItems[i].FmtValue.doubleValue);
                }
            }

            var shItems = ReadItemsArray(_cGpuShared);
            for (int i = 0; i < shItems.Length; i++)
            {
                string key = shItems[i].szName ?? string.Empty;
                foreach (int pid in pidSet)
                {
                    if (key.StartsWith("pid_" + pid + "_", StringComparison.OrdinalIgnoreCase))
                        gpuShared += (long)Math.Round(shItems[i].FmtValue.doubleValue);
                }
            }
        }

        return (totalPrivWs, Math.Round(gpuUtil, 3), gpuDed, gpuShared, string.Join(",", adapters));
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero)
        {
            PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }
    }
}
"@

function Get-ProcessTreePids([int]$RootPid) {
    $allProcs = Get-CimInstance Win32_Process | Select-Object ProcessId, ParentProcessId, Name
    $byParent = @{}
    foreach ($p in $allProcs) {
        $pp = [int]$p.ParentProcessId
        if (-not $byParent.ContainsKey($pp)) { $byParent[$pp] = [System.Collections.Generic.List[int]]::new() }
        $byParent[$pp].Add([int]$p.ProcessId)
    }
    $result = [System.Collections.Generic.List[int]]::new()
    $queue = [System.Collections.Generic.Queue[int]]::new()
    $queue.Enqueue($RootPid)
    while ($queue.Count -gt 0) {
        $cur = $queue.Dequeue()
        if (-not $result.Contains($cur)) {
            $result.Add($cur)
            if ($byParent.ContainsKey($cur)) {
                foreach ($child in $byParent[$cur]) { $queue.Enqueue($child) }
            }
        }
    }
    return ,$result.ToArray()
}

function Get-StatsSummary([double[]]$Values) {
    if (-not $Values -or $Values.Count -eq 0) {
        return [ordered]@{ count = 0; min = 0; p50 = 0; p95 = 0; max = 0; mean = 0 }
    }
    $sorted = @($Values | Sort-Object)
    $n = $sorted.Count
    $p50 = $sorted[[int][math]::Floor(($n - 1) * 0.50)]
    $p95 = $sorted[[int][math]::Floor(($n - 1) * 0.95)]
    $mean = ($sorted | Measure-Object -Average).Average
    return [ordered]@{
        count = $n
        min   = [math]::Round($sorted[0], 3)
        p50   = [math]::Round($p50, 3)
        p95   = [math]::Round($p95, 3)
        max   = [math]::Round($sorted[$n - 1], 3)
        mean  = [math]::Round($mean, 3)
        raw   = $sorted
    }
}

$logicalCpus = [Environment]::ProcessorCount
$pdh = [PdhEnglishSampler]::new()

try {
    Write-Host "=== BLOCK 0: BACKGROUND MACHINE BASELINE (3s) ==="
    $cpuBg0 = (Get-Process | Measure-Object CPU -Sum).Sum
    Start-Sleep -Seconds 3
    $cpuBg1 = (Get-Process | Measure-Object CPU -Sum).Sum
    $bgCpuPct = [math]::Round((($cpuBg1 - $cpuBg0) / (3.0 * $logicalCpus)) * 100.0, 2)
    Write-Host "Background system CPU before run: $bgCpuPct%"

    # =========================================================================
    # BLOCK 1: ALTERNATING WARM STARTUP + LATENCY + MOTION PARITY (ABAB)
    # =========================================================================
    Write-Host "=== BLOCK 1: $WarmRunsPerCandidate ALTERNATING WARM RUNS PER CANDIDATE (ABAB) ==="
    $warmRuns = @{ wpf = @(); tauri = @() }
    $lastBenchPayload = @{ wpf = $null; tauri = $null }

    for ($r = 1; $r -le $WarmRunsPerCandidate; $r++) {
        $order = if ($r % 2 -eq 1) { @("tauri", "wpf") } else { @("wpf", "tauri") }
        foreach ($cand in $order) {
            $exe = if ($cand -eq "wpf") { $wpfExe } else { $tauriExe }
            $tmpJson = Join-Path $env:TEMP "orbit_p006_warm_${cand}_${r}_$([Guid]::NewGuid().ToString('N')).json"
            $launchUtcMs = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
            $proc = Start-Process -FilePath $exe -ArgumentList @("--bench", "`"$tmpJson`"") -PassThru -Wait
            Start-Sleep -Milliseconds 400

            if ($proc.ExitCode -ne 0 -or -not (Test-Path $tmpJson)) {
                throw "Warm run #$r failed for $cand (exit=$($proc.ExitCode))."
            }
            $b = Get-Content $tmpJson -Raw | ConvertFrom-Json
            Remove-Item $tmpJson -Force -ErrorAction SilentlyContinue
            $lastBenchPayload[$cand] = $b

            $extFirstFrame = [double]($b.first_frame_utc_ms - $launchUtcMs)
            $extInteractive = [double]($b.interactive_utc_ms - $launchUtcMs)
            $warmRuns[$cand] += [ordered]@{
                run = $r
                launcher_to_first_frame_ms = [math]::Round($extFirstFrame, 3)
                launcher_to_interactive_ms = [math]::Round($extInteractive, 3)
                internal_start_to_first_frame_ms = [double]$b.internal_start_to_first_frame_ms
                internal_start_to_interactive_ms = [double]$b.internal_start_to_interactive_ms
                show_p50_ms = [double]$b.latencies_ms.show.p50
                show_p95_ms = [double]$b.latencies_ms.show.p95
                hide_p50_ms = [double]$b.latencies_ms.hide.p50
                hide_p95_ms = [double]$b.latencies_ms.hide.p95
                collapse_p50_ms = [double]$b.latencies_ms.collapse.p50
                expand_p50_ms = [double]$b.latencies_ms.expand.p50
                frame_dt_p50_ms = [double]$b.active_frame_intervals_ms.p50
                frame_dt_p95_ms = [double]$b.active_frame_intervals_ms.p95
            }
            Write-Host ("  [{0} #{1}] extFirst={2:F1}ms extInter={3:F1}ms intFirst={4:F1}ms showP50={5:F2}ms dtP50={6:F2}ms" -f $cand, $r, $extFirstFrame, $extInteractive, $b.internal_start_to_first_frame_ms, $b.latencies_ms.show.p50, $b.active_frame_intervals_ms.p50)
        }
    }

    # =========================================================================
    # BLOCK 2: STEADY-STATE RESOURCE SAMPLING ACROSS STATES (CPU / RAM / GPU)
    # =========================================================================
    function Measure-CandidateState([string]$Cand, [string]$StateName, [int]$SampleSec) {
        $exe = if ($Cand -eq "wpf") { $wpfExe } else { $tauriExe }
        $holdSec = $SampleSec + 8
        $proc = Start-Process -FilePath $exe -ArgumentList @("--bench-state", $StateName, "--hold-seconds", "$holdSec") -PassThru
        try {
            # Allow 2.5s settle before sampling
            Start-Sleep -Milliseconds 2500
            $pids = Get-ProcessTreePids -RootPid $proc.Id
            $pdh.Collect()

            $cpuSamples = [System.Collections.Generic.List[double]]::new()
            $privBytesSamples = [System.Collections.Generic.List[double]]::new()
            $privWsSamples = [System.Collections.Generic.List[double]]::new()
            $ordWsSamples = [System.Collections.Generic.List[double]]::new()
            $gpuPctSamples = [System.Collections.Generic.List[double]]::new()
            $gpuDedSamples = [System.Collections.Generic.List[double]]::new()
            $gpuSharedSamples = [System.Collections.Generic.List[double]]::new()
            $adaptersSeen = [System.Collections.Generic.HashSet[string]]::new()
            $perProcBreakdown = @()

            # Initial CPU snapshot per PID
            $prevCpu = @{}
            foreach ($pidItem in $pids) {
                $gp = Get-Process -Id $pidItem -ErrorAction SilentlyContinue
                if ($gp) { $prevCpu[$pidItem] = $gp.TotalProcessorTime.TotalSeconds }
            }
            $swInterval = [System.Diagnostics.Stopwatch]::StartNew()

            for ($s = 1; $s -le $SampleSec; $s++) {
                Start-Sleep -Seconds 1
                $dt = $swInterval.Elapsed.TotalSeconds
                $swInterval.Restart()

                $pids = Get-ProcessTreePids -RootPid $proc.Id
                $cpuDelta = 0.0
                $sumPrivBytes = 0L
                $sumOrdWs = 0L
                $curBreakdown = @()

                $pdhTuple = $pdh.SampleForPids($pids)
                $privWsB = $pdhTuple.Item1
                $gpuPct = $pdhTuple.Item2
                $gpuDedB = $pdhTuple.Item3
                $gpuShB = $pdhTuple.Item4
                if ($pdhTuple.Item5) { [void]$adaptersSeen.Add($pdhTuple.Item5) }

                foreach ($pidItem in $pids) {
                    $gp = Get-Process -Id $pidItem -ErrorAction SilentlyContinue
                    if ($gp) {
                        $curCpuSec = $gp.TotalProcessorTime.TotalSeconds
                        if ($prevCpu.ContainsKey($pidItem)) {
                            $cpuDelta += [math]::Max(0.0, $curCpuSec - $prevCpu[$pidItem])
                        }
                        $prevCpu[$pidItem] = $curCpuSec
                        $sumPrivBytes += $gp.PrivateMemorySize64
                        $sumOrdWs += $gp.WorkingSet64
                        if ($s -eq $SampleSec) {
                            $curBreakdown += [ordered]@{
                                name = $gp.ProcessName
                                private_working_set_mb = $pdh.GetLastPidPrivateWsMb($pidItem)
                                private_bytes_mb = [math]::Round($gp.PrivateMemorySize64 / 1MB, 2)
                                working_set_mb = [math]::Round($gp.WorkingSet64 / 1MB, 2)
                            }
                        }
                    }
                }
                if ($s -eq $SampleSec) { $perProcBreakdown = $curBreakdown }

                $cpuPct = ($cpuDelta / ($dt * $logicalCpus)) * 100.0
                $cpuSamples.Add([math]::Round($cpuPct, 3))
                $privBytesSamples.Add([math]::Round($sumPrivBytes / 1MB, 2))
                $privWsSamples.Add([math]::Round($privWsB / 1MB, 2))
                $ordWsSamples.Add([math]::Round($sumOrdWs / 1MB, 2))
                $gpuPctSamples.Add($gpuPct)
                $gpuDedSamples.Add([math]::Round($gpuDedB / 1MB, 2))
                $gpuSharedSamples.Add([math]::Round($gpuShB / 1MB, 2))
            }

            return [ordered]@{
                process_count = $pids.Count
                private_bytes_mb = Get-StatsSummary $privBytesSamples.ToArray()
                private_working_set_mb = Get-StatsSummary $privWsSamples.ToArray()
                ordinary_working_set_supplementary_mb = Get-StatsSummary $ordWsSamples.ToArray()
                cpu_percent_machine = Get-StatsSummary $cpuSamples.ToArray()
                gpu_percent = Get-StatsSummary $gpuPctSamples.ToArray()
                gpu_dedicated_mb = Get-StatsSummary $gpuDedSamples.ToArray()
                gpu_shared_mb = Get-StatsSummary $gpuSharedSamples.ToArray()
                gpu_adapters = ($adaptersSeen -join ";")
                per_process_last_sample = $perProcBreakdown
            }
        } finally {
            if (-not $proc.HasExited) {
                [void]$proc.CloseMainWindow()
                if (-not $proc.WaitForExit(3000)) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
            }
            Start-Sleep -Milliseconds 600
        }
    }

    Write-Host "=== BLOCK 2: STEADY-STATE MATRIX ==="
    $statesToSample = @(
        @{ Name = "static-rest"; Sec = 10 },
        @{ Name = "calm-idle";   Sec = 10 },
        @{ Name = "expanded";    Sec = 8  },
        @{ Name = "hidden";      Sec = 10 },
        @{ Name = "listening";   Sec = 12 },
        @{ Name = "thinking";    Sec = 10 },
        @{ Name = "speaking";    Sec = 12 },
        @{ Name = "gaming";      Sec = 10 }
    )
    $stateMatrix = @{ wpf = [ordered]@{}; tauri = [ordered]@{} }
    $idx = 0
    foreach ($st in $statesToSample) {
        $idx++
        $order = if ($idx % 2 -eq 1) { @("wpf", "tauri") } else { @("tauri", "wpf") }
        foreach ($cand in $order) {
            Write-Host "  Sampling $cand / $($st.Name) ($($st.Sec)s)..."
            $res = Measure-CandidateState -Cand $cand -StateName $st.Name -SampleSec $st.Sec
            $stateMatrix[$cand][$st.Name] = $res
            Write-Host ("    -> procs={0} PrivWS={1}MB PrivBytes={2}MB CPU={3}% GPU={4}% ({5}MB ded)" -f $res.process_count, $res.private_working_set_mb.p50, $res.private_bytes_mb.p50, $res.cpu_percent_machine.mean, $res.gpu_percent.mean, $res.gpu_dedicated_mb.p50)
        }
    }

    # =========================================================================
    # BLOCK 3: 5-MINUTE & 10-MINUTE IDLE SOAK (ONE CANDIDATE AT A TIME)
    # =========================================================================
    Write-Host "=== BLOCK 3: IDLE SOAK ($IdleSoakSeconds s per candidate, one at a time) ==="
    $soakResults = [ordered]@{}
    foreach ($cand in @("wpf", "tauri")) {
        $exe = if ($cand -eq "wpf") { $wpfExe } else { $tauriExe }
        $hold = $IdleSoakSeconds + 25
        Write-Host "  Starting $cand idle soak ($IdleSoakSeconds s)..."
        $proc = Start-Process -FilePath $exe -ArgumentList @("--hold-seconds", "$hold") -PassThru
        try {
            # Warmup sample at t=20s (just after 15s static-rest transition!)
            Start-Sleep -Seconds 20
            $pids20 = Get-ProcessTreePids -RootPid $proc.Id
            $t20 = $pdh.SampleForPids($pids20)
            $pb20 = [math]::Round((($pids20 | ForEach-Object { (Get-Process -Id $_ -ErrorAction SilentlyContinue).PrivateMemorySize64 } | Measure-Object -Sum).Sum) / 1MB, 2)

            $midWait = [math]::Max(5, [int]($IdleSoakSeconds / 2) - 20)
            Start-Sleep -Seconds $midWait
            # 5-minute check (including 5s CPU delta)
            $pidsMid = Get-ProcessTreePids -RootPid $proc.Id
            $cpu0 = ($pidsMid | ForEach-Object { (Get-Process -Id $_ -ErrorAction SilentlyContinue).TotalProcessorTime.TotalSeconds } | Measure-Object -Sum).Sum
            Start-Sleep -Seconds 5
            $pidsMid = Get-ProcessTreePids -RootPid $proc.Id
            $cpu1 = ($pidsMid | ForEach-Object { (Get-Process -Id $_ -ErrorAction SilentlyContinue).TotalProcessorTime.TotalSeconds } | Measure-Object -Sum).Sum
            $cpu5MinPct = [math]::Round((($cpu1 - $cpu0) / (5.0 * $logicalCpus)) * 100.0, 3)
            $tMid = $pdh.SampleForPids($pidsMid)
            $pbMid = [math]::Round((($pidsMid | ForEach-Object { (Get-Process -Id $_ -ErrorAction SilentlyContinue).PrivateMemorySize64 } | Measure-Object -Sum).Sum) / 1MB, 2)

            $endWait = [math]::Max(5, $IdleSoakSeconds - 25 - $midWait)
            Start-Sleep -Seconds $endWait
            $pidsEnd = Get-ProcessTreePids -RootPid $proc.Id
            $tEnd = $pdh.SampleForPids($pidsEnd)
            $pbEnd = [math]::Round((($pidsEnd | ForEach-Object { (Get-Process -Id $_ -ErrorAction SilentlyContinue).PrivateMemorySize64 } | Measure-Object -Sum).Sum) / 1MB, 2)

            $soakResults[$cand] = [ordered]@{
                soak_duration_sec = $IdleSoakSeconds
                process_count = $pidsEnd.Count
                warmup_20s_priv_ws_mb = [math]::Round($t20.Item1 / 1MB, 2)
                warmup_20s_priv_bytes_mb = $pb20
                min5_priv_ws_mb = [math]::Round($tMid.Item1 / 1MB, 2)
                min5_priv_bytes_mb = $pbMid
                min5_cpu_percent = $cpu5MinPct
                min10_priv_ws_mb = [math]::Round($tEnd.Item1 / 1MB, 2)
                min10_priv_bytes_mb = $pbEnd
                drift_priv_ws_mb = [math]::Round(($tEnd.Item1 - $t20.Item1) / 1MB, 2)
            }
            Write-Host ("    -> {0} soak: 20s={1}MB, 5m={2}MB (CPU {3}%), 10m={4}MB (drift {5}MB)" -f $cand, $soakResults[$cand].warmup_20s_priv_ws_mb, $soakResults[$cand].min5_priv_ws_mb, $cpu5MinPct, $soakResults[$cand].min10_priv_ws_mb, $soakResults[$cand].drift_priv_ws_mb)
        } finally {
            if (-not $proc.HasExited) {
                [void]$proc.CloseMainWindow()
                if (-not $proc.WaitForExit(3000)) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
            }
            Start-Sleep -Seconds 1
        }
    }

    # =========================================================================
    # BLOCK 4: STABILITY, REOPEN & FORCED-TERMINATION ORPHAN CHECK
    # =========================================================================
    Write-Host "=== BLOCK 4: STABILITY & FORCED-KILL ORPHAN SUITE ==="
    $stabilityResults = [ordered]@{}
    foreach ($cand in @("wpf", "tauri")) {
        $exe = if ($cand -eq "wpf") { $wpfExe } else { $tauriExe }
        $stressJson = Join-Path $p006Root "results\${cand}_stress_report.json"
        $pStress = Start-Process -FilePath $exe -ArgumentList @("--stress", "`"$stressJson`"") -PassThru -Wait
        $stressData = if (Test-Path $stressJson) { Get-Content $stressJson -Raw | ConvertFrom-Json } else { $null }

        # 3 normal close/reopen cycles
        $reopenClean = 0
        for ($c = 1; $c -le 3; $c++) {
            $pr = Start-Process -FilePath $exe -ArgumentList @("--hold-seconds", "2") -PassThru -Wait
            if ($pr.ExitCode -eq 0) { $reopenClean++ }
        }

        # 3 forced kills checking child process tree cleanup
        $forcedKillOrphans = 0
        for ($k = 1; $k -le 3; $k++) {
            $pk = Start-Process -FilePath $exe -ArgumentList @("--hold-seconds", "30") -PassThru
            Start-Sleep -Milliseconds 2200
            $treeBeforeKill = Get-ProcessTreePids -RootPid $pk.Id
            Stop-Process -Id $pk.Id -Force -ErrorAction SilentlyContinue
            Start-Sleep -Milliseconds 1800
            foreach ($childPid in $treeBeforeKill) {
                if ($childPid -ne $pk.Id) {
                    $stillAlive = Get-Process -Id $childPid -ErrorAction SilentlyContinue
                    if ($stillAlive) {
                        $forcedKillOrphans++
                        Stop-Process -Id $childPid -Force -ErrorAction SilentlyContinue
                    }
                }
            }
        }

        $stabilityResults[$cand] = [ordered]@{
            stress_exit_code = $pStress.ExitCode
            stress_report = $stressData
            normal_reopen_cycles_passed = "$reopenClean/3"
            forced_kill_orphan_children_total = $forcedKillOrphans
        }
        Write-Host "  $cand stability: stressExit=$($pStress.ExitCode) reopen=$reopenClean/3 forcedKillOrphans=$forcedKillOrphans"
    }

    # =========================================================================
    # BLOCK 5: RELEASE FOOTPRINT INVENTORY
    # =========================================================================
    Write-Host "=== BLOCK 5: RELEASE FOOTPRINT ==="
    $tauriExeBytes = (Get-Item $tauriExe).Length
    $wpfReleaseDir = Split-Path -Parent $wpfExe
    $wpfFwDepBytes = (Get-ChildItem $wpfReleaseDir -File | Where-Object { $_.Extension -in '.exe','.dll','.json' } | Measure-Object Length -Sum).Sum

    $wpfScDir = Join-Path $p006Root "orbit-wpf-poc\bin\PublishSelfContained"
    & dotnet publish (Join-Path $p006Root "orbit-wpf-poc\Orbit.P006.Wpf.csproj") -c Release -r win-x64 --self-contained true -o $wpfScDir --nologo | Out-Null
    $wpfScBytes = (Get-ChildItem $wpfScDir -Recurse -File | Measure-Object Length -Sum).Sum
    Remove-Item $wpfScDir -Recurse -Force -ErrorAction SilentlyContinue

    $footprint = [ordered]@{
        tauri_release_exe_bytes = $tauriExeBytes
        tauri_release_exe_mb = [math]::Round($tauriExeBytes / 1MB, 2)
        wpf_framework_dependent_bytes = $wpfFwDepBytes
        wpf_framework_dependent_mb = [math]::Round($wpfFwDepBytes / 1MB, 2)
        wpf_self_contained_win_x64_bytes = $wpfScBytes
        wpf_self_contained_win_x64_mb = [math]::Round($wpfScBytes / 1MB, 2)
    }

    # =========================================================================
    # AGGREGATE & SAVE RAW RESULTS
    # =========================================================================
    $finalPayload = [ordered]@{
        generated_at_utc = [DateTimeOffset]::UtcNow.ToString("o")
        background_system_cpu_percent_pre_run = $bgCpuPct
        warm_runs_count_per_candidate = $WarmRunsPerCandidate
        warm_startup_summary = [ordered]@{
            wpf = [ordered]@{
                launcher_to_first_frame_ms = Get-StatsSummary @($warmRuns.wpf | ForEach-Object { [double]$_.launcher_to_first_frame_ms })
                launcher_to_interactive_ms = Get-StatsSummary @($warmRuns.wpf | ForEach-Object { [double]$_.launcher_to_interactive_ms })
                internal_start_to_first_frame_ms = Get-StatsSummary @($warmRuns.wpf | ForEach-Object { [double]$_.internal_start_to_first_frame_ms })
                internal_start_to_interactive_ms = Get-StatsSummary @($warmRuns.wpf | ForEach-Object { [double]$_.internal_start_to_interactive_ms })
                runs = $warmRuns.wpf
            }
            tauri = [ordered]@{
                launcher_to_first_frame_ms = Get-StatsSummary @($warmRuns.tauri | ForEach-Object { [double]$_.launcher_to_first_frame_ms })
                launcher_to_interactive_ms = Get-StatsSummary @($warmRuns.tauri | ForEach-Object { [double]$_.launcher_to_interactive_ms })
                internal_start_to_first_frame_ms = Get-StatsSummary @($warmRuns.tauri | ForEach-Object { [double]$_.internal_start_to_first_frame_ms })
                internal_start_to_interactive_ms = Get-StatsSummary @($warmRuns.tauri | ForEach-Object { [double]$_.internal_start_to_interactive_ms })
                runs = $warmRuns.tauri
            }
        }
        latest_in_app_bench_detail = $lastBenchPayload
        steady_state_resources = $stateMatrix
        idle_soak = $soakResults
        stability = $stabilityResults
        footprint = $footprint
    }

    [System.IO.File]::WriteAllText($rawOutPath, ($finalPayload | ConvertTo-Json -Depth 9), [System.Text.UTF8Encoding]::new($false))
    Write-Host "=== SAVED COMPLETE BENCHMARK DATA TO: $rawOutPath ==="
} finally {
    $pdh.Dispose()
}

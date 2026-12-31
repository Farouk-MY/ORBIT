param(
    [int]$HiddenSoakSeconds = 300
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..\..")).Path
$shellExe = Join-Path $repoRoot "experiments\P0-07\orbit-shell\src-tauri\target\release\orbit-shell.exe"
$ipcStubExe = Join-Path $repoRoot "experiments\P0-07\orbit-core-ipc-stub\bin\Release\net10.0-windows\Orbit.P007.CoreIpcStub.exe"
$outJson = Join-Path $repoRoot "experiments\P0-07\benchmarks\raw-results.json"

$tempDir = Join-Path $env:TEMP "orbit_p007_bench"
if (Test-Path $tempDir) { Remove-Item -Recurse -Force $tempDir }
New-Item -ItemType Directory -Force -Path $tempDir | Out-Null

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public static class P007PdhCollector {
    [StructLayout(LayoutKind.Sequential)]
    public struct PDH_FMT_COUNTERVALUE {
        public uint CStatus;
        public double doubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PDH_FMT_COUNTERVALUE_ITEM_W {
        public IntPtr szName;
        public PDH_FMT_COUNTERVALUE FmtValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern uint PdhOpenQueryW(string szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern uint PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll")]
    public static extern uint PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern uint PdhGetFormattedCounterArrayW(IntPtr hCounter, uint dwFormat, ref uint lpdwBufferSize, out uint lpdwItemCount, IntPtr ItemBuffer);

    [DllImport("pdh.dll")]
    public static extern uint PdhCloseQuery(IntPtr hQuery);

    public const uint PDH_FMT_DOUBLE = 0x00000200;
    public const uint PDH_MORE_DATA = 0x800007D2;

    public class PidSample {
        public int Pid { get; set; }
        public string Name { get; set; }
        public double WorkingSetPrivateMb { get; set; }
        public double PrivateBytesMb { get; set; }
        public double CpuPercentNormalized { get; set; }
    }

    private static PDH_FMT_COUNTERVALUE_ITEM_W[] ReadArray(IntPtr counter) {
        uint bufSize = 0;
        uint count = 0;
        uint status = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, out count, IntPtr.Zero);
        if (status != PDH_MORE_DATA || bufSize == 0) return Array.Empty<PDH_FMT_COUNTERVALUE_ITEM_W>();

        IntPtr buf = Marshal.AllocHGlobal((int)bufSize);
        try {
            status = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, out count, buf);
            if (status != 0) return Array.Empty<PDH_FMT_COUNTERVALUE_ITEM_W>();

            int stride = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM_W>();
            var items = new PDH_FMT_COUNTERVALUE_ITEM_W[count];
            for (int i = 0; i < count; i++) {
                items[i] = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM_W>(IntPtr.Add(buf, i * stride));
            }
            return items;
        } finally {
            Marshal.FreeHGlobal(buf);
        }
    }

    public static List<PidSample> SamplePids(int[] targetPids, int sampleCount, int intervalMs) {
        var pidSet = new HashSet<int>(targetPids);
        IntPtr query;
        if (PdhOpenQueryW(null, IntPtr.Zero, out query) != 0) throw new InvalidOperationException("PdhOpenQueryW failed");
        try {
            IntPtr cPid, cWs, cPb, cCpu;
            PdhAddEnglishCounterW(query, @"\Process(*)\ID Process", IntPtr.Zero, out cPid);
            PdhAddEnglishCounterW(query, @"\Process(*)\Working Set - Private", IntPtr.Zero, out cWs);
            PdhAddEnglishCounterW(query, @"\Process(*)\Private Bytes", IntPtr.Zero, out cPb);
            PdhAddEnglishCounterW(query, @"\Process(*)\% Processor Time", IntPtr.Zero, out cCpu);

            PdhCollectQueryData(query);
            var results = new List<PidSample>();
            int cpuCores = Math.Max(1, Environment.ProcessorCount);

            for (int s = 0; s < sampleCount; s++) {
                System.Threading.Thread.Sleep(intervalMs);
                PdhCollectQueryData(query);

                var aPid = ReadArray(cPid);
                var aWs  = ReadArray(cWs);
                var aPb  = ReadArray(cPb);
                var aCpu = ReadArray(cCpu);

                int len = Math.Min(Math.Min(aPid.Length, aWs.Length), Math.Min(aPb.Length, aCpu.Length));
                for (int i = 0; i < len; i++) {
                    int pid = (int)Math.Round(aPid[i].FmtValue.doubleValue);
                    if (!pidSet.Contains(pid)) continue;
                    string name = Marshal.PtrToStringUni(aPid[i].szName) ?? "";
                    results.Add(new PidSample {
                        Pid = pid,
                        Name = name,
                        WorkingSetPrivateMb = aWs[i].FmtValue.doubleValue / (1024.0 * 1024.0),
                        PrivateBytesMb = aPb[i].FmtValue.doubleValue / (1024.0 * 1024.0),
                        CpuPercentNormalized = aCpu[i].FmtValue.doubleValue / cpuCores
                    });
                }
            }
            return results;
        } finally {
            PdhCloseQuery(query);
        }
    }
}
"@

function Get-ProcessTreePids([int]$rootPid) {
    $all = Get-CimInstance Win32_Process | Select-Object ProcessId, ParentProcessId
    $set = [System.Collections.Generic.HashSet[int]]::new()
    [void]$set.Add($rootPid)
    $added = $true
    while ($added) {
        $added = $false
        foreach ($p in $all) {
            if ($set.Contains([int]$p.ParentProcessId) -and -not $set.Contains([int]$p.ProcessId)) {
                [void]$set.Add([int]$p.ProcessId)
                $added = $true
            }
        }
    }
    return @($set)
}

function Summarize-Numbers([double[]]$vals) {
    if ($vals.Count -eq 0) { return [ordered]@{ count = 0; min = 0; p50 = 0; p95 = 0; max = 0 } }
    $sorted = @($vals | Sort-Object)
    $p50 = $sorted[[Math]::Floor($sorted.Count * 0.5)]
    $p95 = $sorted[[Math]::Min($sorted.Count - 1, [Math]::Floor($sorted.Count * 0.95))]
    return [ordered]@{
        count = $sorted.Count
        min   = [Math]::Round($sorted[0], 3)
        p50   = [Math]::Round($p50, 3)
        p95   = [Math]::Round($p95, 3)
        max   = [Math]::Round($sorted[$sorted.Count - 1], 3)
    }
}

function Measure-CategoryState([int]$shellRootPid, [int]$stubPid, [int]$samples, [int]$intervalMs) {
    $treePids = Get-ProcessTreePids $shellRootPid
    $queryPids = @($treePids)
    if ($stubPid -gt 0) { $queryPids += $stubPid }

    $raw = [P007PdhCollector]::SamplePids($queryPids, $samples, $intervalMs)

    # Group per sample tick by reconstructing snapshots per PID occurrence index
    $hostWs = @(); $hostPb = @(); $hostCpu = @()
    $treeWs = @(); $treePb = @(); $treeCpu = @()
    $combWs = @(); $combPb = @(); $combCpu = @()

    $byPid = @{}
    foreach ($r in $raw) {
        if (-not $byPid.ContainsKey($r.Pid)) { $byPid[$r.Pid] = [System.Collections.Generic.List[object]]::new() }
        $byPid[$r.Pid].Add($r)
    }

    for ($tick = 0; $tick -lt $samples; $tick++) {
        $hW = 0.0; $hP = 0.0; $hC = 0.0
        $tW = 0.0; $tP = 0.0; $tC = 0.0
        $sW = 0.0; $sP = 0.0; $sC = 0.0

        foreach ($pidKey in $byPid.Keys) {
            $list = $byPid[$pidKey]
            if ($tick -ge $list.Count) { continue }
            $item = $list[$tick]
            if ($pidKey -eq $shellRootPid) {
                $hW += $item.WorkingSetPrivateMb; $hP += $item.PrivateBytesMb; $hC += $item.CpuPercentNormalized
            }
            if ($treePids -contains $pidKey) {
                $tW += $item.WorkingSetPrivateMb; $tP += $item.PrivateBytesMb; $tC += $item.CpuPercentNormalized
            }
            if ($stubPid -gt 0 -and $pidKey -eq $stubPid) {
                $sW += $item.WorkingSetPrivateMb; $sP += $item.PrivateBytesMb; $sC += $item.CpuPercentNormalized
            }
        }

        $hostWs += $hW; $hostPb += $hP; $hostCpu += $hC
        $treeWs += $tW; $treePb += $tP; $treeCpu += $tC
        if ($stubPid -gt 0) {
            $combWs += ($tW + $sW); $combPb += ($tP + $sP); $combCpu += ($tC + $sC)
        }
    }

    $res = [ordered]@{
        shell_tree_process_count = $treePids.Count
        shell_host_only = [ordered]@{
            scope = "Shell process only (orbit-shell.exe)"
            private_working_set_mb = Summarize-Numbers $hostWs
            private_bytes_mb       = Summarize-Numbers $hostPb
            cpu_percent            = Summarize-Numbers $hostCpu
        }
        complete_shell_process_tree = [ordered]@{
            scope = "Complete shell process tree (orbit-shell.exe + WebView2 children)"
            process_count          = $treePids.Count
            private_working_set_mb = Summarize-Numbers $treeWs
            private_bytes_mb       = Summarize-Numbers $treePb
            cpu_percent            = Summarize-Numbers $treeCpu
        }
    }

    if ($stubPid -gt 0) {
        $res["shell_tree_plus_dotnet_ipc_stub"] = [ordered]@{
            scope = "Shell process tree plus .NET 10 IPC host stub"
            process_count          = ($treePids.Count + 1)
            private_working_set_mb = Summarize-Numbers $combWs
            private_bytes_mb       = Summarize-Numbers $combPb
            cpu_percent            = Summarize-Numbers $combCpu
        }
    }
    return $res
}

function Read-Telem([string]$p) {
    for ($i = 0; $i -lt 60; $i++) {
        if (Test-Path $p) {
            try { return (Get-Content -LiteralPath $p -Raw | ConvertFrom-Json) } catch {}
        }
        Start-Sleep -Milliseconds 70
    }
    throw "Telemetry timeout: $p"
}

Get-Process -Name "orbit-shell", "Orbit.P007.CoreIpcStub" -ErrorAction SilentlyContinue | Stop-Process -Force

$bench = [ordered]@{
    executed_at_utc = [DateTimeOffset]::UtcNow.ToString("O")
    machine_logical_cpus = [Environment]::ProcessorCount
    warm_startup_runs = @()
    transition_latencies_20_cycles = [ordered]@{}
    resource_states = [ordered]@{}
    hidden_soak = [ordered]@{}
    orphan_verification = [ordered]@{}
}

try {
    # 1. Warm Startup (5 runs)
    $ffVals = @(); $intVals = @()
    for ($r = 1; $r -le 5; $r++) {
        $sf = Join-Path $tempDir "startup_settings_$r.json"
        $tf = Join-Path $tempDir "startup_telem_$r.json"
        $p = Start-Process -FilePath $shellExe -ArgumentList @("--settings-file", $sf, "--telemetry-file", $tf) -PassThru
        $snap = $null
        for ($w = 0; $w -lt 80; $w++) {
            Start-Sleep -Milliseconds 80
            if (Test-Path $tf) {
                try {
                    $cand = Get-Content -LiteralPath $tf -Raw | ConvertFrom-Json
                    if ($null -ne $cand.startup_to_interactive_ms) { $snap = $cand; break }
                } catch {}
            }
        }
        if ($null -eq $snap) { throw "Startup run $r did not record interactive mark" }
        $ffVals  += [double]$snap.startup_to_first_frame_ms
        $intVals += [double]$snap.startup_to_interactive_ms
        $bench.warm_startup_runs += [ordered]@{
            run = $r
            first_frame_ms = [double]$snap.startup_to_first_frame_ms
            interactive_ms = [double]$snap.startup_to_interactive_ms
        }
        Start-Process -FilePath $shellExe -ArgumentList @("--exit") -Wait | Out-Null
        $p.WaitForExit(5000) | Out-Null
        Start-Sleep -Milliseconds 500
    }
    $bench["warm_startup_summary_ms"] = [ordered]@{
        first_frame = Summarize-Numbers $ffVals
        interactive = Summarize-Numbers $intVals
    }

    # 2. Persistent session for transitions + all lifecycle resource states + 5-min hidden soak
    $mainSf = Join-Path $tempDir "bench_settings.json"
    $mainTf = Join-Path $tempDir "bench_telem.json"
    $shellProc = Start-Process -FilePath $shellExe -ArgumentList @("--settings-file", $mainSf, "--telemetry-file", $mainTf) -PassThru
    Start-Sleep -Seconds 3

    # 2A. 20 Hide / TrySuspend / Resume / Show cycles
    $hideLat = @(); $resumeLat = @(); $showLat = @()
    $suspendSuccessCount = 0
    for ($c = 1; $c -le 20; $c++) {
        Start-Process -FilePath $shellExe -ArgumentList @("--hide") -Wait | Out-Null
        Start-Sleep -Milliseconds 320
        $sh = Read-Telem $mainTf
        if ($null -ne $sh.webview_suspend.last_hide_latency_ms) { $hideLat += [double]$sh.webview_suspend.last_hide_latency_ms }
        if ($sh.webview_suspend.last_is_successful -eq $true) { $suspendSuccessCount++ }

        Start-Process -FilePath $shellExe -ArgumentList @("--show") -Wait | Out-Null
        Start-Sleep -Milliseconds 260
        $ss = Read-Telem $mainTf
        if ($null -ne $ss.webview_suspend.last_resume_latency_ms) { $resumeLat += [double]$ss.webview_suspend.last_resume_latency_ms }
        if ($null -ne $ss.webview_suspend.last_show_latency_ms) { $showLat += [double]$ss.webview_suspend.last_show_latency_ms }
    }
    $bench.transition_latencies_20_cycles = [ordered]@{
        cycles = 20
        trysuspend_reported_successes = $suspendSuccessCount
        hide_ms   = Summarize-Numbers $hideLat
        resume_ms = Summarize-Numbers $resumeLat
        show_ms   = Summarize-Numbers $showLat
    }

    # 2B. Visible Idle (wait 16s so >15s static-rest zero-tick quiescence activates, then 12 samples @ 1s)
    Write-Host "Measuring Visible Idle..."
    Start-Sleep -Seconds 16
    $bench.resource_states["visible_idle"] = Measure-CategoryState $shellProc.Id 0 12 1000

    # 2C. Hidden Idle After TrySuspend
    Write-Host "Measuring Hidden Idle after TrySuspend..."
    Start-Process -FilePath $shellExe -ArgumentList @("--hide") -Wait | Out-Null
    Start-Sleep -Seconds 5
    $hiddenSnap = Read-Telem $mainTf
    $hiddenMetrics = Measure-CategoryState $shellProc.Id 0 12 1000
    $hiddenMetrics["webview_trysuspend_telemetry"] = [ordered]@{
        lifecycle_state       = $hiddenSnap.lifecycle_state
        is_currently_suspended = $hiddenSnap.webview_suspend.is_currently_suspended
        last_is_successful    = $hiddenSnap.webview_suspend.last_is_successful
        last_detail           = $hiddenSnap.webview_suspend.last_detail
    }
    $bench.resource_states["hidden_after_trysuspend"] = $hiddenMetrics

    # 2D. Gaming Mode (D-021)
    Write-Host "Measuring Gaming Mode (D-021)..."
    Start-Process -FilePath $shellExe -ArgumentList @("--gaming-on") -Wait | Out-Null
    Start-Sleep -Seconds 4
    $bench.resource_states["gaming_mode"] = Measure-CategoryState $shellProc.Id 0 12 1000

    # 2E. Resume after Hidden / Gaming Mode
    Write-Host "Measuring Resumed Visible Idle..."
    Start-Process -FilePath $shellExe -ArgumentList @("--gaming-off") -Wait | Out-Null
    Start-Sleep -Seconds 16
    $bench.resource_states["resumed_visible_idle"] = Measure-CategoryState $shellProc.Id 0 10 1000

    # 2F. Mission Control Open
    Write-Host "Measuring Mission Control Open..."
    Start-Process -FilePath $shellExe -ArgumentList @("--mission-control") -Wait | Out-Null
    Start-Sleep -Seconds 4
    $bench.resource_states["mission_control_open"] = Measure-CategoryState $shellProc.Id 0 10 1000

    # Close Mission Control window via WM_CLOSE (EnumWindows by PID to avoid null-class FindWindow quirk)
    Add-Type -TypeDefinition @"
    using System;
    using System.Text;
    using System.Runtime.InteropServices;
    public static class BenchCloser {
        public delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder sb, int n);
        [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
        public static IntPtr FindByPidAndTitle(uint targetPid, string substr) {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, _) => {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (pid == targetPid) {
                    var sb = new StringBuilder(256); GetWindowTextW(h, sb, 256);
                    if (sb.ToString().IndexOf(substr, StringComparison.OrdinalIgnoreCase) >= 0) {
                        found = h; return false;
                    }
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }
    }
"@ -ErrorAction SilentlyContinue
    $mcHwnd = [BenchCloser]::FindByPidAndTitle([uint32]$shellProc.Id, "Mission Control")
    if ($mcHwnd -ne [IntPtr]::Zero) { [BenchCloser]::PostMessageW($mcHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null }
    Write-Host "Measuring Mission Control Closed recovery..."
    Start-Sleep -Seconds 16
    $bench.resource_states["mission_control_closed"] = Measure-CategoryState $shellProc.Id 0 10 1000

    # 2G. Shell + .NET 10 Named Pipe IPC Stub Active
    Write-Host "Measuring Shell + .NET 10 Named Pipe IPC Stub..."
    $stubProc = Start-Process -FilePath $ipcStubExe -ArgumentList @("--serve", "--duration-seconds", "40") -WindowStyle Hidden -PassThru
    Start-Sleep -Seconds 2
    Start-Process -FilePath $shellExe -ArgumentList @("--ping-ipc") -Wait | Out-Null
    Start-Sleep -Seconds 2
    $bench.resource_states["visible_with_dotnet10_ipc_stub"] = Measure-CategoryState $shellProc.Id $stubProc.Id 10 1000
    if (-not $stubProc.HasExited) { Stop-Process -Id $stubProc.Id -Force -ErrorAction SilentlyContinue }

    # 2H. 5-Minute Hidden / Suspended Idle Soak
    Write-Host "Running $HiddenSoakSeconds-second Hidden Idle Soak..."
    Start-Process -FilePath $shellExe -ArgumentList @("--hide") -Wait | Out-Null
    Start-Sleep -Seconds 4
    $intervals = [Math]::Max(4, [int]($HiddenSoakSeconds / 15))
    $soakCheckpoints = @()
    for ($step = 1; $step -le $intervals; $step++) {
        $snapM = Measure-CategoryState $shellProc.Id 0 1 15000
        $soakCheckpoints += [ordered]@{
            elapsed_sec = ($step * 15)
            host_ws_mb  = $snapM.shell_host_only.private_working_set_mb.p50
            tree_ws_mb  = $snapM.complete_shell_process_tree.private_working_set_mb.p50
            tree_cpu_pct = $snapM.complete_shell_process_tree.cpu_percent.p50
            tree_procs  = $snapM.shell_tree_process_count
        }
    }
    Start-Process -FilePath $shellExe -ArgumentList @("--show") -Wait | Out-Null
    Start-Sleep -Milliseconds 500
    $postSoakSnap = Read-Telem $mainTf
    $bench.hidden_soak = [ordered]@{
        duration_seconds = ($intervals * 15)
        post_soak_resume_latency_ms = $postSoakSnap.webview_suspend.last_resume_latency_ms
        post_soak_visible = [bool]$postSoakSnap.capsule_visible
        checkpoints = $soakCheckpoints
    }

    # 3. Clean Exit + Orphan Verification
    Start-Process -FilePath $shellExe -ArgumentList @("--exit") -Wait | Out-Null
    $shellProc.WaitForExit(6000) | Out-Null
    Start-Sleep -Seconds 1
    $remShell = @(Get-Process -Name "orbit-shell" -ErrorAction SilentlyContinue).Count
    $remStub  = @(Get-Process -Name "Orbit.P007.CoreIpcStub" -ErrorAction SilentlyContinue).Count
    $bench.orphan_verification = [ordered]@{
        orbit_shell_remaining = $remShell
        dotnet_stub_remaining = $remStub
        zero_orphans = ($remShell -eq 0 -and $remStub -eq 0)
    }

} finally {
    Get-Process -Name "orbit-shell", "Orbit.P007.CoreIpcStub" -ErrorAction SilentlyContinue | Stop-Process -Force
}

$bench | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $outJson -Encoding UTF8
Write-Host "Benchmarks complete -> $outJson"

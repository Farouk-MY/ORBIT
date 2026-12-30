# ORBIT — Phase 0 Test Plan

Run only after the owner approves it. Spike code is disposable and lives in `experiments/`. Each spike ends with `experiments/P0-xx/RESULT.md`: environment, method, raw numbers, verdict, decision affected. **Core** spikes must finish before Phase 1–2.

| ID | Core | Question | Method | Pass or decision |
|---|---|---|---|---|
| P0-01 | ✓ | What machine is this? | Read-only inventory (§1) | Edition, build, runtimes, audio devices, Smart App Control, free disk recorded |
| P0-02 | ✓ | Which wake engine and phrase? | sherpa-onnx vs a custom openWakeWord model; "Orbit" vs "Hey Orbit"; 8 h negatives; CPU and memory | PERF-13; D-002, D-003 |
| P0-03 | ✓ | Can ORBIT hear you while it talks? | Windows communications AEC vs WebRTC AEC3; speakers and headphones; check volume ducking | No self-trigger in 30 min playback; barge-in works |
| P0-04 | ✓ | Which voice path? | Same 50 commands on full-duplex live, native audio live and cascade: latency, barge-in, tool delegation, cost, data terms | D-004 |
| P0-05 | ✓ | How good is Derja? | 200 labelled utterances on the P0-04 candidates plus Azure `ar-TN` | BM-V4 baseline; language policy |
| P0-06 | ✓ | Native or web shell? | Same capsule in WPF and in Tauri: idle memory and CPU, show latency, animation, transparency, glass | D-007 |
| P0-07 | ✓ | Does the overlay behave? | Focus, click-through, DPI 100–200%, two monitors, fullscreen | FR-U02–U04 |
| P0-08 | | What does UIA cover? | Notepad, Explorer, Excel, VS Code, a browser, plus the owner's apps; compare Cua Driver after code audit | Coverage matrix; D-012 |
| P0-09 | ✓ | Does stop really stop? | Test harness typing into a scratch window; hotkey, voice, physical input; frozen core; elevated window focused | PERF-06 hard gate; no late input |
| P0-10 | | Are browser lanes light and isolated? | Four Playwright contexts | Memory within PERF-11; no shared state |
| P0-11 | | Is the document pipeline correct? | 20 sample invoices → workbook; library vs Excel COM | Totals identical; formulas computed |
| P0-12 | | Framework or own loop? | Agent Framework vs direct SDK with our scheduler: resume, approval, tracing | D-011 |
| P0-13 | | Can code be contained? | MXC process container: file and network limits; note session isolation status only | Restrictions enforced or no code execution |
| P0-14 | ✓ | Does wake listening block sleep? | `powercfg /requests` with capture open and closed; battery report | NFR-08 design confirmed |
| P0-15 | | What happens with Bluetooth audio? | Built-in mic + BT output vs BT mic | Default device rule confirmed |
| P0-16 | | Do injection and approvals hold? | Threat tests on the harness | No bypass |
| P0-17 | | Game baseline | PresentMon on one owned single-player title | Baseline for PERF-12 |
| P0-18 | | How good are existing tools? | 10 tasks on tools you have access to (model APIs; Skydive if your plan has it) | Success, time, cost baseline |

## 1. Read-only inventory commands

```powershell
winver
Get-ComputerInfo -Property WindowsProductName,WindowsEditionId,OsBuildNumber,OsArchitecture,CsTotalPhysicalMemory
dotnet --list-sdks
node --version
git --version
nvidia-smi
Get-PSDrive C
Get-PnpDevice -Class AudioEndpoint
Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy' -Name VerifiedAndReputablePolicyState -ErrorAction SilentlyContinue
```

A missing command is a result, not an error to fix. `powercfg /requests` and `powercfg /energy` need an elevated terminal: **you** run those yourself; the development agent must not elevate.

## 2. Spike budget

Ask for approval of: API keys (kept outside the repository), a spend cap (suggested $30 for Phase 0, **[Estimate]**), package installs listed per spike, and consent to record your own test utterances locally.

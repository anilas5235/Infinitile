<#
.SYNOPSIS
  Dry run of watch-editor.ps1 against dummy processes. No Unity Editor needed.

.DESCRIPTION
  Each case starts a hidden powershell.exe that shows a small WinForms window off screen, then
  behaves like an Editor in one state, and runs the watchdog on it with short thresholds
  (-ProcessName powershell.exe, -IntervalSeconds 2, -HungSeconds 12). The cases:
    busy-cpu   window blocked by a CPU loop (a long EditMode test)        -> no trip, DONE at -MaxMinutes
    busy-log   window blocked, CPU idle, the log keeps being written      -> no trip, DONE at -MaxMinutes
    hung       window blocked, CPU idle, log silent                       -> exit 3 NOT RESPONDING
    stall      window answers, CPU idle, log silent                       -> exit 1 STALL
    health     health mode, window blocked by a CPU loop                  -> exit 3 NOT RESPONDING
  Unity Hub must run (the watchdog trips HUB otherwise). Takes about 3 minutes.
  The dummy windows are transparent and sit at -3000,-3000; only a taskbar button shows.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File .claude/skills/unity-cli/test-watch-editor.ps1
#>
param([string]$Only = "")   # comma list of case names, e.g. -Only hung,stall

$ErrorActionPreference = "Stop"
$watch = Join-Path $PSScriptRoot "watch-editor.ps1"
if (-not (Get-Process "Unity Hub" -ErrorAction SilentlyContinue)) { Write-Output "SKIP: Unity Hub is not running"; exit 2 }

$root = Join-Path ([IO.Path]::GetTempPath()) ("watch-editor-test-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path (Join-Path $root "Temp") -Force | Out-Null

# The dummy: show a window, pump it for 3 s so Windows sees a live window, then block the UI thread.
$dummy = @'
param([string]$Kind, [int]$Seconds)
Add-Type -AssemblyName System.Windows.Forms
$f = New-Object System.Windows.Forms.Form
$f.StartPosition = 'Manual'; $f.Location = New-Object System.Drawing.Point(-3000, -3000)
$f.Opacity = 0; $f.Text = 'watch-editor dummy'   # no ShowInTaskbar=false: an owned window has no MainWindowHandle
$f.Show(); $f.Hide(); $f.Show()   # the first show takes the hidden start state; the second really shows it
$t = (Get-Date).AddSeconds(3); while ((Get-Date) -lt $t) { [System.Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 50 }
$end = (Get-Date).AddSeconds($Seconds)
switch ($Kind) {
  'spin'  { while ((Get-Date) -lt $end) { $x = [Math]::Sqrt(12345.678) } }
  'sleep' { [System.Threading.Thread]::Sleep($Seconds * 1000) }   # Start-Sleep pumps messages on STA, so the window would answer
  'pump'  { while ((Get-Date) -lt $end) { [System.Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 100 } }
}
'@
$dummyFile = Join-Path $root "dummy.ps1"
Set-Content -Path $dummyFile -Value $dummy -Encoding ASCII

$cases = @(
    @{ Name = 'busy-cpu'; Kind = 'spin';  Mode = 'run';    WriteLog = $false; Max = 0.75; Expect = 0 },
    @{ Name = 'busy-log'; Kind = 'sleep'; Mode = 'run';    WriteLog = $true;  Max = 0.75; Expect = 0 },
    @{ Name = 'hung';     Kind = 'sleep'; Mode = 'run';    WriteLog = $false; Max = 1.0;  Expect = 3 },
    @{ Name = 'stall';    Kind = 'pump';  Mode = 'run';    WriteLog = $false; Max = 1.0;  Expect = 1 },
    @{ Name = 'health';   Kind = 'spin';  Mode = 'health'; WriteLog = $false; Max = 1.0;  Expect = 3 }
)
if ($Only -ne "") {
    $names = @($Only -split ',' | ForEach-Object { $_.Trim() })
    $cases = @($cases | Where-Object { $names -contains $_.Name })
    if ($cases.Count -eq 0) { Write-Output "USAGE: no case named $Only"; exit 2 }
}

$fail = 0
foreach ($c in $cases) {
    $log = Join-Path $root ("{0}.log" -f $c.Name)
    Set-Content -Path $log -Value "dummy log" -Encoding ASCII
    $proc = Start-Process powershell.exe -WindowStyle Hidden -PassThru -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $dummyFile, '-Kind', $c.Kind, '-Seconds', '90')
    Start-Sleep -Seconds 4   # window shown and pumped, UI thread now blocked (or pumping)

    $out = Join-Path $root ("{0}.out" -f $c.Name)
    $wargs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $watch,
        '-Worktree', $root, '-EditorPid', $proc.Id, '-ProcessName', 'powershell.exe', '-LogFile', $log,
        '-Mode', $c.Mode, '-IntervalSeconds', '2', '-HungSeconds', '12', '-StallSeconds', '16',
        '-NotRespondingSeconds', '12', '-MinCpuSeconds', '0.5', '-MaxMinutes', $c.Max, '-Heartbeat')
    $w = Start-Process powershell.exe -WindowStyle Hidden -PassThru -ArgumentList $wargs -RedirectStandardOutput $out
    $null = $w.Handle   # keep the handle, or ExitCode stays empty after the exit

    while (-not $w.HasExited) {
        if ($c.WriteLog) { Add-Content -Path $log -Value ("line {0}" -f (Get-Date -Format "HH:mm:ss")) }
        Start-Sleep -Seconds 3
    }
    $w.WaitForExit()
    $code = $w.ExitCode
    if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force }

    $lines = @(Get-Content $out)
    $last = $lines | Where-Object { $_ -like 'WATCH *' } | Select-Object -Last 1
    $resp = @($lines | Where-Object { $_ -match 'resp=False' }).Count
    # A busy or hung case proves nothing unless Windows saw the dummy window stop answering.
    $ok = ($code -eq $c.Expect) -and ($c.Kind -eq 'pump' -or $resp -gt 0)
    if (-not $ok) { $fail++ }
    Write-Output ("{0} {1,-9} exit {2} (want {3}), {4} beats unresponsive | {5}" -f $(if ($ok) { 'PASS' } else { 'FAIL' }), $c.Name, $code, $c.Expect, $resp, $last)
    if (-not $ok) { $lines | ForEach-Object { Write-Output ("    " + $_) } }
}

Remove-Item -Recurse -Force $root
if ($fail -gt 0) { Write-Output "$fail case(s) failed"; exit 1 }
Write-Output "all cases passed"
exit 0

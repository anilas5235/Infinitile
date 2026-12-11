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
  Nothing shows: every process starts with -WindowStyle Hidden, and the dummy windows are transparent,
  off screen, never take focus and have no taskbar button.

.EXAMPLE
  powershell -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File .claude/skills/unity-cli/test-watch-editor.ps1
#>
param([string]$Only = "")   # comma list of case names, e.g. -Only hung,stall

$ErrorActionPreference = "Stop"

# Never show a window. Started from the Bash or PowerShell tool it has no console; started with
# Start-Process without -WindowStyle Hidden it gets a console of its own, and that one is hidden here.
# A console shared with the shell that started it (someone running it by hand) stays as it is.
try {
    Add-Type -Namespace WatchEditorTest -Name Con -MemberDefinition @'
[DllImport("kernel32.dll")] public static extern System.IntPtr GetConsoleWindow();
[DllImport("kernel32.dll")] public static extern uint GetConsoleProcessList(uint[] list, uint count);
[DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr h, int cmd);
[DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();
'@
    $conWin = [WatchEditorTest.Con]::GetConsoleWindow()
    if ($conWin -ne [IntPtr]::Zero -and [WatchEditorTest.Con]::GetConsoleProcessList((New-Object uint[] 4), 4) -le 1) {
        [WatchEditorTest.Con]::ShowWindow($conWin, 0) | Out-Null
    }
} catch { }
$watch = Join-Path $PSScriptRoot "watch-editor.ps1"
if (-not (Get-Process "Unity Hub" -ErrorAction SilentlyContinue)) { Write-Output "SKIP: Unity Hub is not running"; exit 2 }

$root = Join-Path ([IO.Path]::GetTempPath()) ("watch-editor-test-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path (Join-Path $root "Temp") -Force | Out-Null

# The dummy: show a window, pump it for 3 s so Windows sees a live window, then block the UI thread.
# The window must be top-level and unowned (or Process.MainWindowHandle is 0 and Responding always
# true), so it is a transparent off-screen tool window that never takes focus and has no taskbar button.
$dummy = @'
param([string]$Kind, [int]$Seconds)
Add-Type -ReferencedAssemblies System.Windows.Forms, System.Drawing -TypeDefinition @"
public class QuietForm : System.Windows.Forms.Form {
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override System.Windows.Forms.CreateParams CreateParams {
        get { var p = base.CreateParams; p.ExStyle |= 0x80 | 0x08000000; return p; }   // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
    }
}
"@
$f = New-Object QuietForm
$f.StartPosition = 'Manual'; $f.Location = New-Object System.Drawing.Point(-3000, -3000)
$f.Opacity = 0; $f.Text = 'watch-editor dummy'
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
        '-NoProfile', '-NonInteractive', '-WindowStyle', 'Hidden', '-ExecutionPolicy', 'Bypass', '-File', $dummyFile, '-Kind', $c.Kind, '-Seconds', '90')
    Start-Sleep -Seconds 4   # window shown and pumped, UI thread now blocked (or pumping)

    $out = Join-Path $root ("{0}.out" -f $c.Name)
    $wargs = @('-NoProfile', '-NonInteractive', '-WindowStyle', 'Hidden', '-ExecutionPolicy', 'Bypass', '-File', $watch,
        '-Worktree', $root, '-EditorPid', $proc.Id, '-ProcessName', 'powershell.exe', '-LogFile', $log,
        '-Mode', $c.Mode, '-IntervalSeconds', '2', '-HungSeconds', '12', '-StallSeconds', '16',
        '-NotRespondingSeconds', '12', '-MinCpuSeconds', '0.5', '-MaxMinutes', $c.Max, '-Heartbeat')
    $w = Start-Process powershell.exe -WindowStyle Hidden -PassThru -ArgumentList $wargs -RedirectStandardOutput $out
    $null = $w.Handle   # keep the handle, or ExitCode stays empty after the exit

    $stole = 0
    while (-not $w.HasExited) {
        $dp = Get-Process -Id $proc.Id -ErrorAction SilentlyContinue
        if ($dp -and $dp.MainWindowHandle -ne [IntPtr]::Zero -and [WatchEditorTest.Con]::GetForegroundWindow() -eq $dp.MainWindowHandle) { $stole++ }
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
    # ... and the dummy must never take the foreground (the owner's windows stay in front).
    $ok = ($code -eq $c.Expect) -and ($c.Kind -eq 'pump' -or $resp -gt 0) -and ($stole -eq 0)
    if (-not $ok) { $fail++ }
    Write-Output ("{0} {1,-9} exit {2} (want {3}), {4} beats unresponsive, foreground {5}x | {6}" -f $(if ($ok) { 'PASS' } else { 'FAIL' }), $c.Name, $code, $c.Expect, $resp, $stole, $last)
    if (-not $ok) { $lines | ForEach-Object { Write-Output ("    " + $_) } }
}

Remove-Item -Recurse -Force $root
if ($fail -gt 0) { Write-Output "$fail case(s) failed"; exit 1 }
Write-Output "all cases passed"
exit 0

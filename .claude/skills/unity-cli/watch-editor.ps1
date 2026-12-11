<#
.SYNOPSIS
  Fail-fast watchdog for one Unity Editor. Read-only: it sends no command to the Editor.

.DESCRIPTION
  Every -IntervalSeconds it checks the Editor process of -Worktree (or -EditorPid):
    alive, Responding, CPU time of the Editor and its import workers, growth of its log,
    the window title, Unity Hub, Temp\pipeline_test_status.json, and new log lines that
    match known failure signatures.
  It exits as soon as one check trips, with ONE line "WATCH <REASON>: <detail>" and a
  non-zero code. Exit 0 means DONE (a test run finished, or -MaxMinutes ran out).
  DONE in run mode: an async run ends only through Temp\pipeline_test_status.json rewritten
  after the start; a sync run through a "Run finished" log line written after the start that
  closes an open run. An older "Run finished" in the same log never counts.

  -Mode run    (default) work is expected (tests, imports, recompiles, eval loops):
               STALL trips when the log does not grow AND CPU stays near idle for -StallSeconds.
               NOT RESPONDING trips only when the window does not answer AND the Editor is flat:
               no CPU growth (-MinCpuSeconds per interval) and no log growth or log write time
               for -HungSeconds. A long EditMode test blocks the main thread, so the window stops
               answering for minutes while CPU and log keep moving: that is busy, not hung.
  -Mode health no work is expected (an idle Editor, a Play session between shots):
               only DEAD, NOT RESPONDING (window silent for -NotRespondingSeconds, whatever the
               CPU does), HUB and failure lines trip.

  Exit codes: 0 DONE, 1 STALL, 2 DEAD, 3 NOT RESPONDING, 4 COMPILE ERROR, 5 SAFE MODE,
              6 CRASH, 7 HUB, 8 BURST ERROR, 9 SILENT, 10 TEST ERROR, 11 BUSY TITLE, 20 usage.

  It never prints the Editor command line, headers or tokens. Matched log lines are cut
  to 160 characters and dropped if they look like they carry a credential.

  It never shows a window: start it from the Bash tool (run_in_background), which gives it no console.
  Started with Start-Process, always pass -WindowStyle Hidden; a console it owns alone is hidden anyway.

.EXAMPLE
  powershell -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File .claude/skills/unity-cli/watch-editor.ps1 -Worktree "N:\...\my-worktree"

.NOTES
  -ProcessName exists for test-watch-editor.ps1, which runs the checks against dummy processes.
  Leave it at Unity.exe for real runs.
#>
param(
    [string]$Worktree = (Get-Location).Path,
    [int]$EditorPid = 0,
    [string]$LogFile = "",
    [ValidateSet("run", "health")][string]$Mode = "run",
    [int]$StallSeconds = 120,
    [int]$NotRespondingSeconds = 180,
    [int]$HungSeconds = 120,
    [int]$SilentSeconds = 600,
    [int]$IntervalSeconds = 20,
    [double]$MinCpuSeconds = 2.0,
    [double]$MaxMinutes = 0,
    [switch]$Heartbeat,
    [string]$ProcessName = "Unity.exe"
)

$ErrorActionPreference = "Stop"

# Never show a window. Started from the Bash or PowerShell tool it has no console; started with
# Start-Process without -WindowStyle Hidden it gets a console of its own, and that one is hidden here.
# A console shared with the shell that started it (someone running it by hand) stays as it is.
try {
    Add-Type -Namespace WatchEditor -Name Con -MemberDefinition @'
[DllImport("kernel32.dll")] public static extern System.IntPtr GetConsoleWindow();
[DllImport("kernel32.dll")] public static extern uint GetConsoleProcessList(uint[] list, uint count);
[DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr h, int cmd);
'@
    $conWin = [WatchEditor.Con]::GetConsoleWindow()
    if ($conWin -ne [IntPtr]::Zero -and [WatchEditor.Con]::GetConsoleProcessList((New-Object uint[] 4), 4) -le 1) {
        [WatchEditor.Con]::ShowWindow($conWin, 0) | Out-Null
    }
} catch { }

function Out-Trip([string]$reason, [string]$detail, [int]$code) {
    Write-Output ("WATCH {0}: {1} (pid {2}, {3})" -f $reason, $detail, $script:EditorPid, (Get-Date -Format "HH:mm:ss"))
    exit $code
}

function Get-SafeLine([string]$line) {
    if ($line -match '(?i)token|bearer|authorization|password|secret|apikey|api_key') { return "(line hidden)" }
    $l = $line.Trim()
    if ($l.Length -gt 160) { $l = $l.Substring(0, 160) + "..." }
    return $l
}

function Get-NormPath([string]$p) {
    return ([IO.Path]::GetFullPath($p)).TrimEnd('\', '/').ToLowerInvariant()
}

# --- find the Editor --------------------------------------------------------------------
$wtNorm = Get-NormPath $Worktree
$wtName = Split-Path $wtNorm -Leaf
$cim = @(Get-CimInstance Win32_Process -Filter "Name='$ProcessName'")
$cmdLine = ""
if ($EditorPid -eq 0) {
    foreach ($c in $cim) {
        $cl = [string]$c.CommandLine
        if ($cl -match 'AssetImportWorker') { continue }
        if ($cl -match '(?i)-projectpath\s+"?([^"]+?)"?(\s+-|\s*$)') {
            if ((Get-NormPath $Matches[1]) -eq $wtNorm) { $EditorPid = [int]$c.ProcessId; $cmdLine = $cl; break }
        }
    }
    if ($EditorPid -eq 0) { Write-Output "WATCH USAGE: no Editor found for worktree $wtName (pass -EditorPid)"; exit 20 }
} else {
    $c = $cim | Where-Object { $_.ProcessId -eq $EditorPid } | Select-Object -First 1
    if (-not $c) { Write-Output "WATCH DEAD: no $ProcessName with pid $EditorPid"; exit 2 }
    $cmdLine = [string]$c.CommandLine
}
$script:EditorPid = $EditorPid

# --- find its log -----------------------------------------------------------------------
$logOwn = $false
if ($LogFile -ne "") {
    $logOwn = $true
} elseif ($cmdLine -match '(?i)-logfile\s+"?([^"]+?)"?(\s+-|\s*$)') {
    $LogFile = $Matches[1]; $logOwn = $true
} else {
    $LogFile = Join-Path $env:LOCALAPPDATA "Unity\Editor\Editor.log"
}
$cmdLine = $null

function Read-LogFrom([long]$offset, [int]$maxBytes) {
    # returns @(newLength, text); opens shared so Unity keeps writing
    if (-not (Test-Path $LogFile)) { return @(0, "") }
    $fs = [IO.File]::Open($LogFile, 'Open', 'Read', 'ReadWrite')
    try {
        $len = $fs.Length
        if ($offset -gt $len) { $offset = 0 }
        $n = [int][Math]::Min([long]$maxBytes, $len - $offset)
        if ($n -le 0) { return @($len, "") }
        $fs.Seek($len - $n, 'Begin') | Out-Null
        $buf = New-Object byte[] $n
        $read = $fs.Read($buf, 0, $n)
        return @($len, [Text.Encoding]::UTF8.GetString($buf, 0, $read))
    } finally { $fs.Close() }
}

# A shared Editor.log may belong to another Editor. The Editor that started the file names
# its project in the first lines, so check the head of the file for this worktree.
function Test-LogHead {
    if (-not (Test-Path $LogFile)) { return $false }
    $fs = [IO.File]::Open($LogFile, 'Open', 'Read', 'ReadWrite')
    try {
        $n = [int][Math]::Min(200000, $fs.Length)
        $buf = New-Object byte[] $n
        $read = $fs.Read($buf, 0, $n)
        $head = [Text.Encoding]::UTF8.GetString($buf, 0, $read)
        return ($head.IndexOf($wtName, [StringComparison]::OrdinalIgnoreCase) -ge 0)
    } finally { $fs.Close() }
}
$logOffset = if (Test-Path $LogFile) { (Get-Item $LogFile).Length } else { 0 }
$logWritePrev = if (Test-Path $LogFile) { (Get-Item $LogFile).LastWriteTimeUtc } else { [DateTime]::MinValue }
if (-not $logOwn) { $logOwn = Test-LogHead }
$logNote = if ($logOwn) { "log checks on" } else { "shared Editor.log belongs to another Editor: log checks off, CPU only (open with -logFile, see unity-cli)" }

# Run markers of the pipeline's result collector. A "Run finished" only ends the wait when it closes a
# run that is open: one whose "Run started" came after the watchdog started, or the run that was
# already going when it started (the last marker before the start offset is a "Run started").
$reRunStarted = '\[TestResultCollector\] Run started'
$reRunFinished = '\[TestResultCollector\] Run finished'

function Read-LogBefore([long]$offset, [int]$maxBytes) {
    if (-not (Test-Path $LogFile) -or $offset -le 0) { return "" }
    $fs = [IO.File]::Open($LogFile, 'Open', 'Read', 'ReadWrite')
    try {
        $n = [int][Math]::Min([long]$maxBytes, $offset)
        $fs.Seek($offset - $n, 'Begin') | Out-Null
        $buf = New-Object byte[] $n
        $read = $fs.Read($buf, 0, $n)
        return [Text.Encoding]::UTF8.GetString($buf, 0, $read)
    } finally { $fs.Close() }
}

$runOpen = $false
if ($logOwn) {
    $before = Read-LogBefore $logOffset 4000000
    $lastStart = -1; $lastFinish = -1
    foreach ($m in [regex]::Matches($before, $reRunStarted)) { $lastStart = $m.Index }
    foreach ($m in [regex]::Matches($before, $reRunFinished)) { $lastFinish = $m.Index }
    $runOpen = ($lastStart -gt $lastFinish)
    $before = $null
}
$lineCarry = ""

# The pipeline's async runs (unity cmd test run --async-tests true) delete the status file and write
# the request file when they start, then write the status file and delete the request file when they
# end. Sync runs touch neither. Once an async run is seen, only the status file can end the wait, so a
# "Run finished" of an earlier sync run in the same log cannot.
$statusFile = Join-Path $wtNorm "Temp\pipeline_test_status.json"
$requestFile = Join-Path $wtNorm "Temp\pipeline_test_request.json"
$statusAtStart = Test-Path $statusFile
$statusStart = if ($statusAtStart) { (Get-Item $statusFile).LastWriteTimeUtc } else { [DateTime]::MinValue }
$asyncSeen = (Test-Path $requestFile)

$failures = @(
    @{ Re = 'error CS\d{4}';                                         Reason = 'COMPILE ERROR'; Code = 4 },
    @{ Re = 'Scripts have compiler errors';                          Reason = 'COMPILE ERROR'; Code = 4 },
    @{ Re = 'Safe Mode';                                         Reason = 'SAFE MODE';     Code = 5 },
    @{ Re = 'Crash!!!|Unity has stopped working|Native Crash Reporting|Received signal SIG'; Reason = 'CRASH'; Code = 6 },
    @{ Re = 'DomainUnloadAutoFree';                                  Reason = 'CRASH';         Code = 6 },
    @{ Re = 'IPCStream \(hubIPCService\).*Timed out';                Reason = 'HUB';           Code = 7 },
    @{ Re = 'Burst error BC\d+|Burst internal compiler error';       Reason = 'BURST ERROR';   Code = 8 }
)

function Get-CpuSeconds {
    $t = 0.0
    $p = Get-Process -Id $script:EditorPid -ErrorAction SilentlyContinue
    if ($p) { $t += $p.TotalProcessorTime.TotalSeconds }
    foreach ($w in @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($script:EditorPid)")) {
        $q = Get-Process -Id $w.ProcessId -ErrorAction SilentlyContinue
        if ($q) { $t += $q.TotalProcessorTime.TotalSeconds }
    }
    return $t
}

$respNote = if ($Mode -eq "run") { "hung $HungSeconds s" } else { "not responding $NotRespondingSeconds s" }
Write-Output ("WATCH START: {0} pid {1}, mode {2}, stall {3} s, {4}, {5}" -f $wtName, $EditorPid, $Mode, $StallSeconds, $respNote, $logNote)

$start = Get-Date
$lastActive = Get-Date
$lastLogGrowth = Get-Date
$notRespSince = $null
$busyTitleSince = $null
$cpuPrev = Get-CpuSeconds
$tail = ""

while ($true) {
    Start-Sleep -Seconds $IntervalSeconds
    $now = Get-Date

    $p = Get-Process -Id $EditorPid -ErrorAction SilentlyContinue
    if (-not $p) { Out-Trip "DEAD" "the Editor process is gone; read the crash log (unity-cli, Crash and hang checklist)" 2 }

    if (-not (Get-Process "Unity Hub" -ErrorAction SilentlyContinue)) {
        Out-Trip "HUB" "Unity Hub is not running; start it (unity-cli step 1) before the next domain reload hangs" 7
    }

    # A window that does not answer is only a verdict in health mode. In run mode it is checked below,
    # together with CPU and log: a long EditMode test blocks the main thread for minutes while it works.
    if (-not $p.Responding) {
        if (-not $notRespSince) { $notRespSince = $now }
        if ($Mode -eq "health" -and ($now - $notRespSince).TotalSeconds -ge $NotRespondingSeconds) {
            Out-Trip "NOT RESPONDING" ("window not responding for {0:N0} s" -f ($now - $notRespSince).TotalSeconds) 3
        }
    } else { $notRespSince = $null }

    if ($p.MainWindowTitle -match '\(busy') {
        if (-not $busyTitleSince) { $busyTitleSince = $now }
        if (($now - $busyTitleSince).TotalSeconds -ge $StallSeconds) {
            Out-Trip "BUSY TITLE" "window title says busy for over $StallSeconds s (Hub IPC hang? see the hang table)" 11
        }
    } else { $busyTitleSince = $null }

    $cpu = Get-CpuSeconds
    $cpuDelta = $cpu - $cpuPrev
    $cpuPrev = $cpu

    # status file first: it is the source unity cmd test status reads
    if ((Test-Path $requestFile) -or ($statusAtStart -and -not (Test-Path $statusFile))) { $asyncSeen = $true }
    if (Test-Path $statusFile) {
        $st = Get-Item $statusFile
        if ($st.LastWriteTimeUtc -gt $statusStart) {
            $json = Get-Content $statusFile -Raw
            if ($json -match '"status"\s*:\s*"error"') { Out-Trip "TEST ERROR" "test status reports an error; run unity cmd test status --detail failures" 10 }
            if ($json -match '"status"\s*:\s*"cancelled"') { Out-Trip "TEST ERROR" "test status reports the run as cancelled (pipeline timeout?); run unity cmd test status" 10 }
            if ($json -match '"status"\s*:\s*"completed"') {
                Write-Output ("WATCH DONE: test status completed; read Temp\TestResults.xml, live counts with unity cmd test status ({0})" -f (Get-Date -Format "HH:mm:ss"))
                exit 0
            }
        }
    }

    $logDelta = 0
    if ($logOwn) {
        $r = Read-LogFrom $logOffset 4000000
        $newLen = [long]$r[0]
        if ($newLen -lt $logOffset) {
            Out-Trip "CRASH" "the log got shorter: the Editor restarted or the log was replaced" 6
        }
        $logDelta = $newLen - $logOffset
        $logOffset = $newLen
        if ($logDelta -gt 0) {
            $lastLogGrowth = $now
            $text = $tail + $r[1]
            foreach ($f in $failures) {
                $m = [regex]::Match($text, "[^\n]*(" + $f.Re + ")[^\n]*")
                if ($m.Success) { Out-Trip $f.Reason (Get-SafeLine $m.Value) $f.Code }
            }
            # run markers, complete lines only, each line read once and in order
            $lines = ($lineCarry + $r[1]) -split "`n"
            $lineCarry = $lines[$lines.Length - 1]
            for ($i = 0; $i -lt $lines.Length - 1; $i++) {
                if ($lines[$i] -match $reRunStarted) { $runOpen = $true }
                elseif ($lines[$i] -match $reRunFinished) {
                    if ($Mode -eq "run" -and $runOpen -and -not $asyncSeen -and -not (Test-Path $requestFile)) {
                        Write-Output ("WATCH DONE: 'Run finished' in the log after the watchdog started; read Temp\TestResults.xml ({0})" -f (Get-Date -Format "HH:mm:ss"))
                        exit 0
                    }
                    $runOpen = $false
                }
            }
            $tail = if ($text.Length -gt 400) { $text.Substring($text.Length - 400) } else { $text }
        }
    }

    # The log also counts as moving when its write time advances (only our own log: a shared Editor.log
    # written by another Editor must not keep this one alive).
    $logWrote = $false
    if ($logOwn -and (Test-Path $LogFile)) {
        $wt = (Get-Item $LogFile).LastWriteTimeUtc
        if ($wt -gt $logWritePrev) { $logWrote = $true; $logWritePrev = $wt }
    }

    $active = ($logDelta -gt 0) -or $logWrote -or ($cpuDelta -ge $MinCpuSeconds)
    if ($active) { $lastActive = $now }

    if ($Heartbeat) {
        Write-Output ("{0} ok cpu+{1:N1}s log+{2}KB resp={3} flat={4:N0}s" -f (Get-Date -Format "HH:mm:ss"), $cpuDelta, [int]($logDelta / 1024), $p.Responding, ($now - $lastActive).TotalSeconds)
    }

    if ($Mode -eq "run") {
        $idle = ($now - $lastActive).TotalSeconds
        # Hung = the window does not answer AND CPU and log have both been flat for -HungSeconds.
        # Not answering while CPU or log move is a busy main thread (a long test), never a trip.
        if ($notRespSince -and $idle -ge $HungSeconds) {
            Out-Trip "NOT RESPONDING" ("window not responding for {0:N0} s and no CPU or log growth for {1:N0} s: hung, not busy" -f ($now - $notRespSince).TotalSeconds, $idle) 3
        }
        if ($idle -ge $StallSeconds) {
            Out-Trip "STALL" ("no log growth and CPU under {0} s per {1} s for {2:N0} s; nothing is happening" -f $MinCpuSeconds, $IntervalSeconds, $idle) 1
        }
        if ($logOwn) {
            $silent = ($now - $lastLogGrowth).TotalSeconds
            if ($silent -ge $SilentSeconds) {
                Out-Trip "SILENT" ("CPU busy but no log line for {0:N0} s (eval_file-style hang?); check with unity cmd test status or recompile_status" -f $silent) 9
            }
        }
    }

    if ($MaxMinutes -gt 0 -and ($now - $start).TotalMinutes -ge $MaxMinutes) {
        Write-Output ("WATCH DONE: -MaxMinutes {0} reached, nothing tripped ({1})" -f $MaxMinutes, (Get-Date -Format "HH:mm:ss"))
        exit 0
    }
}

# Brings a window to the front and checks that it is there; only a focused Editor or player gives true times.
#   focus.ps1 -Id <process id>                       bring it to the front (exit 0 = it is there)
#   focus.ps1 -Id <process id> -CheckOnly            only look
#   focus.ps1 -Match <text>                          instead of -Id: the one Unity or game window with this in its title
#                                                    (an Editor's title has the folder's name, the game's is Infinitile)
#   focus.ps1 -Id <process id> -Watch <file>         look every 5 s until <file>.stop exists, write one line per look that
#                                                    found another window in front, and keep the screen on. A look
#                                                    counts only when the process still runs at the next one: a window
#                                                    that closes loses the focus before its process ends. <file>.looks
#                                                    counts the looks, <file>.gone says that the process ended
param([int]$Id, [string]$Match, [switch]$CheckOnly, [string]$Watch)

Add-Type @'
using System; using System.Runtime.InteropServices;
public static class PerfFocus {
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
  [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
  [DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint flags);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
}
'@

if (-not $Id) {
  if (-not $Match) { Write-Output "FOCUS FAIL: neither -Id nor -Match"; exit 1 }
  $found = @(Get-Process Unity, Infinitile -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 -and $_.MainWindowTitle -like "*$Match*" })
  if ($found.Count -ne 1) { Write-Output "FOCUS FAIL: $($found.Count) windows have '$Match' in their title"; exit 1 }
  $Id = $found[0].Id
}

function Get-FrontId { $p = [uint32]0; [void][PerfFocus]::GetWindowThreadProcessId([PerfFocus]::GetForegroundWindow(), [ref]$p); return [int]$p }
function Get-FrontName { return (Get-Process -Id (Get-FrontId) -ErrorAction SilentlyContinue).ProcessName }

if ($Watch) {
  [void][PerfFocus]::SetThreadExecutionState([uint32]"0x80000003")   # screen and system stay on while this runs
  New-Item -ItemType File -Force $Watch | Out-Null
  $looks = 0; $lost = $null
  while (-not (Test-Path "$Watch.stop")) {
    if (-not (Get-Process -Id $Id -ErrorAction SilentlyContinue)) { New-Item -ItemType File -Force "$Watch.gone" | Out-Null; break }
    if ($lost) { Add-Content -Encoding ascii $Watch $lost; $lost = $null }
    if ((Get-FrontId) -ne $Id) { $lost = "{0:HH:mm:ss} {1}" -f (Get-Date), (Get-FrontName) }
    $looks++; Set-Content -Encoding ascii "$Watch.looks" $looks
    Start-Sleep -Seconds 5
  }
  if ($lost -and (Get-Process -Id $Id -ErrorAction SilentlyContinue)) { Add-Content -Encoding ascii $Watch $lost }
  exit 0
}

$process = Get-Process -Id $Id -ErrorAction SilentlyContinue
if (-not $process -or $process.MainWindowHandle -eq 0) { Write-Output "FOCUS FAIL: process $Id has no window"; exit 1 }
$h = $process.MainWindowHandle
if (-not $CheckOnly -and (Get-FrontId) -ne $Id) {
  if ([PerfFocus]::IsIconic($h)) { [void][PerfFocus]::ShowWindow($h, 9) }
  $front = [PerfFocus]::GetWindowThreadProcessId([PerfFocus]::GetForegroundWindow(), [ref]([uint32]0))
  $me = [PerfFocus]::GetCurrentThreadId()
  [void][PerfFocus]::AttachThreadInput($me, $front, $true)
  # A tap on Alt: Windows lets a program change the front window only after an input of its own.
  [PerfFocus]::keybd_event(0x12, 0, 0, [UIntPtr]::Zero); [PerfFocus]::keybd_event(0x12, 0, 2, [UIntPtr]::Zero)
  [void][PerfFocus]::BringWindowToTop($h); [void][PerfFocus]::SetForegroundWindow($h)
  [void][PerfFocus]::AttachThreadInput($me, $front, $false)
  Start-Sleep -Milliseconds 700
}
if ((Get-FrontId) -eq $Id) { Write-Output "FOCUS OK"; exit 0 }
Write-Output "FOCUS FAIL: $(Get-FrontName) is in front"; exit 1

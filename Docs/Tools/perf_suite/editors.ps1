# Which Unity Editors are open. Prints "<how many>;<open or closed>;<process ids>": the state of the project, and the
# Editors whose command line has the mark, by which run.sh knows the one it started. Only looks.
#   editors.ps1 -Project <path> [-Mark <text>]
param([Parameter(Mandatory=$true)][string]$Project, [string]$Mark)

$ErrorActionPreference = 'Stop'
# An Editor starts further Unity.exe for its imports, and the unity command keeps one for its sign-in: those are not Editors.
$editors = @(Get-CimInstance Win32_Process -Filter "Name='Unity.exe'" | Where-Object { $_.CommandLine -notmatch 'AssetImportWorker|--internal-auth-broker' })
$path = [regex]::Escape($Project.Replace('/', '\').TrimEnd('\'))
$here = @($editors | Where-Object { "$($_.CommandLine)".Replace('/', '\') -match "-projectpath\s+`"?$path\\?(`"|\s|$)" }).Count -gt 0
$lock = Join-Path $Project 'Temp\UnityLockfile'
if (-not $here -and (Test-Path $lock)) { # an open Editor holds this file; one that crashed left it behind
  try { [IO.File]::Open($lock, 'Open', 'ReadWrite', 'None').Close() } catch { $here = $true }
}
# Both sides with one kind of slash: run.sh writes the mark with /, the command line has it with \.
$mine = @($editors | Where-Object { $Mark -and "$($_.CommandLine)".Replace('/', '\').Contains($Mark.Replace('/', '\')) } | ForEach-Object { $_.ProcessId })
Write-Output ("{0};{1};{2}" -f $editors.Count, $(if ($here) { 'open' } else { 'closed' }), ($mine -join ' '))

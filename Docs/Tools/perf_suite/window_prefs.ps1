# Keeps the window a game is started with from reaching the next start: Unity writes size, mode and monitor into the
# registry when a player ends, also those of a measurement.
#   window_prefs.ps1 -Game <folder of the game> -Save <file>       writes down what stands there now; a file that is there stays
#   window_prefs.ps1 -Game <folder of the game> -Restore <file>    puts exactly that back and deletes the file
param([Parameter(Mandatory)][string]$Game, [string]$Save, [string]$Restore)
$ErrorActionPreference = "Stop"
$data = @(Get-ChildItem $Game -Directory -Filter "*_Data")[0].FullName
$company, $product = Get-Content "$data\app.info" -Encoding utf8 | Select-Object -First 2
$key = "HKCU:\Software\$company\$product"

function Get-Kept {
  if (-not (Test-Path $key)) { return @() }
  $item = Get-Item $key
  return @($item.Property | Where-Object { $_ -match "^(Screenmanager |UnitySelectMonitor)" } | ForEach-Object {
    [pscustomobject]@{ name = $_; kind = "$($item.GetValueKind($_))"; value = $item.GetValue($_) } })
}

if ($Save) {
  if (Test-Path $Save) { exit 0 } # of a run that was cut off: it knows what stood there before
  ConvertTo-Json -InputObject @(Get-Kept) | Out-File $Save -Encoding utf8
  exit 0
}
if (-not (Test-Path $Restore)) { exit 0 }
$before = @(Get-Content $Restore -Raw -Encoding utf8 | ConvertFrom-Json | ForEach-Object { $_ })
foreach ($now in Get-Kept) { if ($before.name -notcontains $now.name) { Remove-ItemProperty $key -Name $now.name } }
foreach ($old in $before) { New-ItemProperty $key -Name $old.name -PropertyType $old.kind -Value $old.value -Force | Out-Null }
Remove-Item $Restore

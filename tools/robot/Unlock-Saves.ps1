<# Safety net of Run-Robot.ps1: when a run is cut off, its locked save files become writable again.
   A read-only save makes the game freeze when the player saves (happened on 2026-12-25).
   Waits for the runner to end and for the game to be closed, then unlocks the files in the note.
   Does nothing when the runner cleaned up itself or a newer run has taken over the note. #>
param([Parameter(Mandatory)][int]$RunnerId, [Parameter(Mandatory)][string]$Note, [string]$Game = 'SO2R')
function Test-Mine { (Test-Path -LiteralPath $Note) -and (Get-Content -LiteralPath $Note -TotalCount 1) -eq "$RunnerId" }
$runner = Get-Process -Id $RunnerId -ErrorAction SilentlyContinue
if ($runner) { $runner.WaitForExit() }
while ((Test-Mine) -and (Get-Process $Game -ErrorAction SilentlyContinue)) { Start-Sleep -Seconds 1 }
if (-not (Test-Mine)) { exit }
Get-Content -LiteralPath $Note -Encoding UTF8 | Select-Object -Skip 1 | Where-Object { Test-Path -LiteralPath $_ } |
    ForEach-Object { (Get-Item -LiteralPath $_).IsReadOnly = $false }
Remove-Item -LiteralPath $Note

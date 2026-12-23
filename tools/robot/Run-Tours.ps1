<# Runs several tours one after the other (only one game can be open) and prints one line for each.
   .\tools\robot\Run-Tours.ps1 -Label check1 [-Tours camp-books,town]   default: all tours
   Exit code: the worst one. Stops at once when player data changed (code 5) or nothing can be started (4). #>
param([string]$Label = 'run', [string[]]$Tours, [int]$TimeoutSec = 300)
$folder = Join-Path (Split-Path (Split-Path $PSScriptRoot)) 'tests\tours'
if (-not $Tours) { $Tours = Get-ChildItem $folder -Filter *.txt | Sort-Object Name | ForEach-Object BaseName }
$worst = 0
foreach ($tour in $Tours) {
    & (Join-Path $PSScriptRoot 'Run-Robot.ps1') -Tour $tour -Label $Label -TimeoutSec $TimeoutSec
    if ($LASTEXITCODE -gt $worst) { $worst = $LASTEXITCODE }
    if ($LASTEXITCODE -ge 4) { break }
}
exit $worst

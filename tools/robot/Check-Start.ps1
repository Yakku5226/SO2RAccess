<# Everything that must be true before the user leaves the PC alone. Prints one line per check, exit code 0 = all good.
   Lines starting with NOTE do not stop the work. #>
$repo = Split-Path (Split-Path $PSScriptRoot)
$game = 'E:\Program Files\Steam\steamapps\common\STAR OCEAN THE SECOND STORY R'
$script:bad = 0
function Check($ok, $good, $problem) { if ($ok) { "ok    $good" } else { $script:bad++; "STOP  $problem" } }

Check ((git -C $repo branch --show-current) -eq 'refactor-1.0') 'branch refactor-1.0' 'not on branch refactor-1.0'
Check (-not (git -C $repo status --porcelain)) 'no uncommitted files' 'there are uncommitted files'
Check (-not (Get-Process SO2R -ErrorAction SilentlyContinue)) 'game is closed' 'the game is open: ask the user to close it'
Check ([bool](Get-Process steam -ErrorAction SilentlyContinue)) 'Steam is running' 'Steam is not running'
Check ([bool](Get-ChildItem 'E:\Mod projects\StarOcean-backups' -Recurse -Filter savedata_09.sav)) 'save backup exists' 'no save backup'
$locked = @(Get-ChildItem (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'My Games\STAR OCEAN THE SECOND STORY R') -Recurse -Filter *.sav | Where-Object IsReadOnly)
Check ($locked.Count -eq 0) 'save files are writable' "$($locked.Count) save files are still read-only: a run was cut off; remove the attribute"
Check ((Get-PSDrive E).Free -gt 5GB -and (Get-PSDrive C).Free -gt 3GB) 'enough disk space' 'too little disk space on C or E'
Check (Test-Path "$game\MelonLoader\Il2CppAssemblies\Assembly-CSharp.dll") 'game files found' 'game files not found'
Check (-not (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired')) 'no restart pending' 'Windows wants to restart: ask the user to restart first'
$pause = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\WindowsUpdate\UX\Settings').PauseUpdatesExpiryTime
if ($pause -and [datetime]$pause -gt (Get-Date).AddHours(12)) { "ok    Windows updates paused until $pause" }
else { 'NOTE  Windows updates are not paused: a restart between midnight and 6:00 is possible. Ask the user to pause them.' }
exit [int]($script:bad -gt 0)

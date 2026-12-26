<#
Runs one test tour in the real game without a player and reports what happened.
  .\tools\robot\Run-Robot.ps1 -Tour menus [-Label base1] [-TimeoutSec 600]
The mod must be a Debug build. Result line and exit code:
  0 passed, 1 failed, 2 crashed, 3 frozen or timed out, 4 not started, 5 PLAYER DATA CHANGED (stop everything!)
Safety: refuses to run while a game is open, locks the save files, checks saves and mod data
before and after, closes only the game process it started.
#>
param(
    [Parameter(Mandatory)][string]$Tour,
    [string]$Label = 'run',
    [int]$TimeoutSec = 600,
    [int]$FreezeSec = 45
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot)
$game = 'E:\Program Files\Steam\steamapps\common\STAR OCEAN THE SECOND STORY R'
$saves = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'My Games\STAR OCEAN THE SECOND STORY R'
$modData = Join-Path $game 'UserData\SO2RAccess'
$request = Join-Path $modData 'test_robot.txt'
$latest = Join-Path $game 'MelonLoader\Latest.log'
$backups = 'E:\Mod projects\StarOcean-backups'
$tourFile = Join-Path $repo "tests\tours\$Tour.txt"
if (-not (Test-Path -LiteralPath $tourFile)) { $tourFile = Join-Path $repo "tests\selftest\$Tour.txt" }
$outDir = Join-Path $repo 'logs\robot'
$lockNote = Join-Path $outDir 'saves_locked_by.txt'

function Get-SaveState {
    $state = @{}
    Get-ChildItem -LiteralPath $saves -Recurse -File -Filter *.sav | ForEach-Object {
        $state[$_.FullName] = (Get-FileHash -LiteralPath $_.FullName).Hash }
    $state
}
function Get-ModState {
    $state = @{}
    Get-ChildItem -LiteralPath $modData -Recurse -File | Where-Object {
        $_.FullName -notmatch '\\movie_capture\\|\\lang\\|test_robot\.txt$' } | ForEach-Object {
        $state[$_.FullName] = "$($_.Length) $($_.LastWriteTimeUtc.Ticks)" }
    $state
}
function Compare-State($before, $after) {
    foreach ($key in (@($before.Keys) + @($after.Keys) | Sort-Object -Unique)) {
        if ($before[$key] -ne $after[$key]) { $key }
    }
}
function Read-Log {
    if (-not (Test-Path -LiteralPath $latest)) { return '' }
    $stream = [IO.File]::Open($latest, 'Open', 'Read', 'ReadWrite,Delete')
    try { (New-Object IO.StreamReader($stream, [Text.Encoding]::UTF8)).ReadToEnd() } finally { $stream.Dispose() }
}
function Stop-Run($code, $text) { Write-Output "ROBOT $Tour ${Label}: $text"; exit $code }

if (-not (Test-Path -LiteralPath $tourFile)) { Stop-Run 4 "no tour file $tourFile" }
if (Get-Process SO2R -ErrorAction SilentlyContinue) { Stop-Run 4 'a game is already open, nothing was started' }
if (-not (Get-Process steam -ErrorAction SilentlyContinue)) { Stop-Run 4 'Steam is not running' }
New-Item -ItemType Directory -Force $outDir | Out-Null

# The saves must exist in a backup exactly as they are now; otherwise make one.
$savesBefore = Get-SaveState
$known = @{}
Get-ChildItem $backups -Recurse -File -Filter *.sav | ForEach-Object { $known[(Get-FileHash -LiteralPath $_.FullName).Hash] = 1 }
if (@($savesBefore.Values | Where-Object { -not $known[$_] }).Count) {
    $target = Join-Path $backups ('saves_' + (Get-Date -Format 'yyyy-MM-dd_HHmmss'))
    Copy-Item -LiteralPath $saves -Destination $target -Recurse
    Write-Output "new save backup: $target"
}
$modBefore = Get-ModState

$process = $null
$code = 3; $text = 'timed out'
$locked = @()
$started = Get-Date
try {
    # A run that was cut off leaves its note behind: then its locked files are ours to unlock as well.
    $cutOff = Test-Path -LiteralPath $lockNote
    $locked = @(Get-ChildItem -LiteralPath $saves -Recurse -File -Filter *.sav | Where-Object { $cutOff -or -not $_.IsReadOnly })
    # If this script is killed, 'finally' never runs. The helper then unlocks the saves once the game is closed.
    # Started through Windows itself, so that it survives when this process is stopped with its children.
    [IO.File]::WriteAllLines($lockNote, @("$PID") + @($locked | ForEach-Object FullName))
    $helper = 'powershell -NoProfile -ExecutionPolicy Bypass -File "{0}" -RunnerId {1} -Note "{2}"' -f (Join-Path $PSScriptRoot 'Unlock-Saves.ps1'), $PID, $lockNote
    $hidden = New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{ ShowWindow = [uint16]0 }
    $made = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $helper; ProcessStartupInformation = $hidden }
    if ($made.ReturnValue -ne 0) { throw "the helper that unlocks the saves did not start ($($made.ReturnValue))" }
    $locked | ForEach-Object { $_.IsReadOnly = $true }
    Copy-Item -LiteralPath $tourFile -Destination $request
    # MelonLoader overwrites this log and often keeps no copy: save the user's own sessions.
    if (Test-Path -LiteralPath $latest) {
        if ((Read-Log) -notmatch '\[ROBOT\]') {
            $stamp = (Get-Item -LiteralPath $latest).LastWriteTime.ToString('yyyy-MM-dd_HHmmss')
            Copy-Item -LiteralPath $latest -Destination (Join-Path $outDir "user-session_$stamp.log")
        }
        Remove-Item -LiteralPath $latest -Force
    }
    # Without these the game quits and lets Steam start it again as another process.
    $env:SteamAppId = '2238900'; $env:SteamGameId = '2238900'
    # Offline: MelonLoader's question to its web server at every start sometimes never returns (froze 2 of 33 runs).
    $process = Start-Process -FilePath (Join-Path $game 'SO2R.exe') -ArgumentList '--melonloader.agfoffline' -WorkingDirectory $game -PassThru
    $size = 0; $grew = Get-Date
    while (((Get-Date) - $started).TotalSeconds -lt $TimeoutSec) {
        Start-Sleep -Milliseconds 500
        if ($process.HasExited) {
            $again = Get-Process SO2R -ErrorAction SilentlyContinue | Where-Object { $_.StartTime -ge $started } | Select-Object -First 1
            if ($again) { $process = $again; continue }
            if (((Get-Date) - $started).TotalSeconds -lt 20 -and -not (Test-Path -LiteralPath $latest)) { continue }
        }
        $log = Read-Log
        if ($log -match '\[ROBOT\] RESULT (passed|failed.*)') {
            $text = $Matches[1].Trim()
            $code = if ($text -eq 'passed') { 0 } else { 1 }
            break
        }
        if ($process.HasExited) { $code = 2; $text = 'crashed'; break }
        if ($log.Length -ne $size) { $size = $log.Length; $grew = Get-Date }
        elseif (((Get-Date) - $grew).TotalSeconds -gt $FreezeSec) { $text = "frozen, no log line for $FreezeSec s"; break }
    }
    if (-not $process.HasExited -and -not $process.WaitForExit($(if ($code -le 1) { 20000 } else { 1 }))) {
        if ($code -le 1) { $text += ' (the game did not close by itself)' }
        $process.Kill(); [void]$process.WaitForExit(10000)
    }
    # A crash while closing counts too.
    elseif ($code -eq 0 -and $process.ExitCode -and $process.ExitCode -ne 0) { $text += " (exit code $($process.ExitCode))" }
}
finally {
    if ($process -and -not $process.HasExited) { $process.Kill(); [void]$process.WaitForExit(10000) }
    if (Test-Path -LiteralPath $request) { Remove-Item -LiteralPath $request }
    foreach ($file in $locked) { $file.Refresh(); if ($file.Exists) { $file.IsReadOnly = $false } }
    if (Test-Path -LiteralPath $lockNote) { Remove-Item -LiteralPath $lockNote }
}

$logText = Read-Log
$logFile = Join-Path $outDir "$Tour.$Label.log"
[IO.File]::WriteAllText($logFile, $logText, (New-Object Text.UTF8Encoding($false)))
$stillLocked = @(Get-ChildItem -LiteralPath $saves -Recurse -File -Filter *.sav | Where-Object IsReadOnly)
if ($stillLocked.Count) { Stop-Run 5 "$($stillLocked.Count) SAVE FILES ARE STILL READ-ONLY: the game would freeze when the user saves. Remove the attribute" }
$changed = @(Compare-State $savesBefore (Get-SaveState))
$changedMod = @(Compare-State $modBefore (Get-ModState))
if ($changed.Count -or $changedMod.Count) {
    $changed + $changedMod | ForEach-Object { Write-Output "CHANGED: $_" }
    Stop-Run 5 "PLAYER DATA CHANGED ($text). Do not run again; restore from $backups"
}
$last = [regex]::Matches($logText, '\[ROBOT\] STEP (.*)') | Select-Object -Last 1
$seconds = [int]((Get-Date) - $started).TotalSeconds
if ($code -ne 0 -and $last) { $text += "; last step: $($last.Groups[1].Value.Trim())" }
Stop-Run $code "$text; $seconds s; saves and mod data unchanged; log $logFile"

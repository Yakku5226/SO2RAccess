<# Keeps the PC awake while this script runs; changes no Windows setting. Start it in the background and
   stop it with its task when the work is done. It ends by itself after -Hours. #>
param([double]$Hours = 12)
Add-Type -Namespace Robot -Name Power -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint flags);'
$end = (Get-Date).AddHours($Hours)
# 0x80000000 = until changed, 1 = system, 2 = display (a locked or dark screen could slow the game down)
while ((Get-Date) -lt $end) {
    if ([Robot.Power]::SetThreadExecutionState([uint32]2147483651) -eq 0) { Write-Output 'Windows refused to stay awake'; exit 1 }
    Start-Sleep -Seconds 30
}
[void][Robot.Power]::SetThreadExecutionState([uint32]2147483648)
Write-Output "kept awake until $end"

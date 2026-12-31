param(
    [string]$TaskName = "Atlasum Backup Worker",
    [string]$ShutdownTaskName = "Atlasum Backup At Logoff"
)

$ErrorActionPreference = "Stop"
foreach ($name in @($TaskName, $ShutdownTaskName)) {
    $task = Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
    if ($null -ne $task) {
        Stop-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
        Unregister-ScheduledTask -TaskName $name -Confirm:$false
    }
}

param(
    [Parameter(Mandatory)][string]$WorkerPath,
    [Parameter(Mandatory)][string]$ConfigurationPath,
    [string]$TaskName = "Atlasum Backup Worker",
    [string]$ShutdownTaskName = "Atlasum Backup At Logoff"
)

$ErrorActionPreference = "Stop"
$workerPath = (Resolve-Path $WorkerPath).Path
$configurationPath = (Resolve-Path $ConfigurationPath).Path
& $workerPath --validate-config $configurationPath
if ($LASTEXITCODE -ne 0) {
    throw "The backup worker configuration is invalid."
}

$quotedConfiguration = '"' + $configurationPath.Replace('"', '\"') + '"'
$continuousAction = New-ScheduledTaskAction `
    -Execute $workerPath `
    -Argument "--config $quotedConfiguration" `
    -WorkingDirectory (Split-Path $workerPath -Parent)
$logonTrigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
$continuousSettings = New-ScheduledTaskSettingsSet `
    -Hidden `
    -MultipleInstances IgnoreNew `
    -ExecutionTimeLimit ([TimeSpan]::Zero)
Register-ScheduledTask `
    -TaskName $TaskName `
    -Action $continuousAction `
    -Trigger $logonTrigger `
    -Settings $continuousSettings `
    -Description "Atlasum local restic backup worker for the current user." `
    -Force

$shutdownCommand = "`"$workerPath`" --config `"$configurationPath`" --trigger Shutdown"
$logoffModifier = @(
    "*[System[Provider[@Name='Microsoft-Windows-Winlogon'] and EventID=7002]]"
) -join ""
& schtasks.exe /Create /F /TN $ShutdownTaskName /TR $shutdownCommand `
    /RU $env:USERNAME /RL LIMITED `
    /SC ONEVENT /EC "Microsoft-Windows-Winlogon/Operational" `
    /MO $logoffModifier
if ($LASTEXITCODE -ne 0) {
    throw "schtasks failed to create '$ShutdownTaskName'."
}

Start-ScheduledTask -TaskName $TaskName
Write-Host "Installed '$TaskName' and '$ShutdownTaskName'."

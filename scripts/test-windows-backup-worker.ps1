param(
    [Parameter(Mandatory)][string]$WorkerPath
)

$ErrorActionPreference = "Stop"
$workerPath = (Resolve-Path $WorkerPath).Path
$smokeRoot = Join-Path ([System.IO.Path]::GetTempPath()) (
    "atlasum-worker-smoke-" + [Guid]::NewGuid().ToString("N"))
$configurationPath = Join-Path $smokeRoot "worker.json"
$suffix = [Guid]::NewGuid().ToString("N").Substring(0, 8)
$taskName = "Atlasum Backup Worker Smoke $suffix"
$shutdownTaskName = "Atlasum Backup At Logoff Smoke $suffix"
New-Item -ItemType Directory -Force -Path $smokeRoot | Out-Null
try {
    $configuration = @'
{
  "version": 1,
  "executablePath": "restic",
  "repositories": {
    "synthetic": "C:\\Atlasum\\SyntheticRepository"
  },
  "jobs": [{
    "jobId": "11111111-2222-3333-4444-555555555555",
    "repositoryId": "synthetic",
    "sourcePath": "C:\\Atlasum\\SyntheticSource",
    "displayName": "Synthetic smoke",
    "triggers": {
      "runOnStartup": false,
      "runOnShutdown": false,
      "runOnNetworkConnection": false,
      "runOnDeviceConnection": false,
      "dailyLocalTimes": [],
      "allowedNetworkNames": [],
      "allowedDeviceIds": [],
      "allowMeteredNetwork": false
    },
    "exclusionPatterns": []
  }]
}
'@
    Set-Content -LiteralPath $configurationPath -Value $configuration -Encoding utf8

    & "$PSScriptRoot/install-windows-backup-worker.ps1" `
        -WorkerPath $workerPath `
        -ConfigurationPath $configurationPath `
        -TaskName $taskName `
        -ShutdownTaskName $shutdownTaskName
    if ($LASTEXITCODE -ne 0) {
        throw "Worker task installation failed."
    }

    $continuousTask = Get-ScheduledTask -TaskName $taskName
    $shutdownTask = Get-ScheduledTask -TaskName $shutdownTaskName
    if ($null -eq $continuousTask -or $null -eq $shutdownTask) {
        throw "One or both scheduled tasks were not registered."
    }

    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $continuousTask = Get-ScheduledTask -TaskName $taskName
        if ($continuousTask.State -eq "Running") {
            break
        }

        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)

    if ($continuousTask.State -ne "Running") {
        throw "The hidden backup worker task did not reach Running state."
    }

    Write-Host "Windows backup worker Task Scheduler smoke PASS"
}
finally {
    & "$PSScriptRoot/uninstall-windows-backup-worker.ps1" `
        -TaskName $taskName `
        -ShutdownTaskName $shutdownTaskName
    Remove-Item -LiteralPath $smokeRoot -Recurse -Force -ErrorAction SilentlyContinue
}

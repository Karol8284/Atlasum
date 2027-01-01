# Windows backup worker

The Windows background worker runs a configured restic job without an open Web
or MAUI window. It is registered per user so that it can use that user's
Credential Manager entries.

## Configuration

Create a private JSON file outside the repository. Repository locations and
source paths stay in this host-owned file:

```json
{
  "version": 1,
  "executablePath": "C:\\tools\\restic\\restic.exe",
  "repositories": {
    "projects": "D:\\AtlasumBackup\\projects"
  },
  "cacheDirectory": "D:\\AtlasumBackup\\cache",
  "jobs": [
    {
      "jobId": "11111111-2222-3333-4444-555555555555",
      "repositoryId": "projects",
      "sourcePath": "C:\\Projects",
      "displayName": "Projekty",
      "protectionSetId": "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
      "classification": "B",
      "sourceMedium": "InternalDisk",
      "repositoryMedium": "RemovableDisk",
      "isRepositoryOffsite": false,
      "repositoryDisplayLocation": "Dysk przenośny",
      "triggers": {
        "runOnStartup": true,
        "runOnShutdown": true,
        "runOnNetworkConnection": true,
        "runOnDeviceConnection": true,
        "interval": "06:00:00",
        "dailyLocalTimes": ["02:00", "14:30"],
        "allowedNetworkNames": ["HomeNetwork"],
        "allowedDeviceIds": ["backup-disk-id", "bluetooth-device-id"],
        "allowMeteredNetwork": false
      },
      "exclusionPatterns": ["*.tmp", ".git/index.lock"]
    }
  ]
}
```

`protectionSetId` joins copies of the same source. Add another job for a
different repository and mark its medium/offsite flag. Atlasum counts the
original plus unique repositories, distinct media, one offsite copy and
successful restore verification. It reports `PROTECTED` only when all
conditions are met; missing metadata remains `NOT READY`.

`runOnNetworkConnection` and `runOnDeviceConnection` are policy flags. Their
events must be enqueueed by the host with the current network/device context;
the worker does not invent provider state.

## Validate and install

Publish the worker and then run:

```powershell
dotnet publish src/Atlasum.BackupWorker/Atlasum.BackupWorker.csproj `
  -c Release -r win-x64 --self-contained false

$worker = Resolve-Path "src\Atlasum.BackupWorker\bin\Release\net10.0-windows10.0.19041.0\win-x64\publish\Atlasum.BackupWorker.exe"
.\scripts\install-windows-backup-worker.ps1 `
  -WorkerPath $worker `
  -ConfigurationPath "C:\Users\<user>\AppData\Local\Atlasum\backup-worker.json"
```

Store the repository password in the same Windows user profile:

```powershell
.\scripts\set-windows-restic-password.ps1 -RepositoryId projects
```

The prompt uses `Read-Host -AsSecureString`. The password is not accepted as a
command-line argument and the script is not a reusable secret reader. To remove
it:

```powershell
.\scripts\set-windows-restic-password.ps1 -RepositoryId projects -Remove
```

## Persistent status history

The worker writes an append-only status log next to its configuration:

```text
<configuration-path>.status-history.jsonl
```

Each line records one worker status transition, including backup completion and
restore verification result. No password or recovery token is written to this
file. Treat the log as host-local diagnostic data because operation errors may
contain file names. The `/backups` screen shows the latest 20 transitions per
job and continues to show them after the worker restarts.

When the worker restarts with a persisted `Running` job, it does not claim that
the operation completed. It creates a new `Failed` transition explaining that
the previous result is unknown. This keeps 14-day protection evidence honest.

The installer registers:

- a hidden task at the current user's logon,
- a best-effort Winlogon 7002 event task for a shutdown-time backup.

The continuous worker can start a backup only when one trigger policy allows
it. It blocks metered networks unless enabled, supports network/device allow
lists, and prevents concurrent backup jobs.

## Remove

```powershell
.\scripts\uninstall-windows-backup-worker.ps1
```

Credential values are not in this JSON. They come from the Windows Credential
Manager through `WindowsCredentialManagerResticPasswordSource`.

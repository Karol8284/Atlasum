param(
    [string]$CryptomatorCliPath
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$timestamp = Get-Date -Format "yyyyMMdd-HHmmss"
$outputRoot = Join-Path $repositoryRoot ".validation/cryptomator-winfsp-$timestamp"
New-Item -ItemType Directory -Force -Path $outputRoot | Out-Null

$report = [ordered]@{
    TimestampUtc = (Get-Date).ToUniversalTime().ToString("o")
    OS = [System.Runtime.InteropServices.RuntimeInformation]::OSDescription
    Machine = $env:COMPUTERNAME
    Status = "BLOCKED"
    VaultCreated = $false
    MountCreated = $false
    FileWritten = $false
    FileVerified = $false
    VaultLocked = $false
}

function Resolve-CliPath {
    if (-not [string]::IsNullOrWhiteSpace($CryptomatorCliPath)) {
        if (Test-Path $CryptomatorCliPath -PathType Leaf) {
            return (Resolve-Path $CryptomatorCliPath).Path
        }
        throw "Configured Cryptomator CLI path does not exist."
    }

    $configuredPath = $env:Atlasum__Cryptomator__ExecutablePath
    if (-not [string]::IsNullOrWhiteSpace($configuredPath) -and
        (Test-Path $configuredPath -PathType Leaf)) {
        return (Resolve-Path $configuredPath).Path
    }

    $candidates = @(
        (Join-Path $env:LOCALAPPDATA "Atlasum/Tools/cryptomator-cli-0.7.1/cryptomator-cli/cryptomator-cli.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs/Cryptomator/cryptomator-cli.exe"),
        (Join-Path $env:LOCALAPPDATA "Cryptomator/cryptomator-cli.exe"),
        (Join-Path $env:ProgramFiles "Cryptomator/cryptomator-cli.exe")
    )
    foreach ($candidate in $candidates) {
        if (Test-Path $candidate -PathType Leaf) {
            return (Resolve-Path $candidate).Path
        }
    }

    $command = Get-Command "cryptomator-cli.exe" -CommandType Application -ErrorAction SilentlyContinue
    if ($null -ne $command) {
        return $command.Source
    }

    return $null
}

function Test-WinFspInstalled {
    foreach ($registryPath in @(
        "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*",
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*"
    )) {
        $product = Get-ItemProperty $registryPath -ErrorAction SilentlyContinue |
            Where-Object DisplayName -Match "WinFsp"
        if ($null -ne $product) {
            return $true
        }
    }
    return $false
}

function Invoke-CliCreate {
    param(
        [Parameter(Mandatory)][string]$CliPath,
        [Parameter(Mandatory)][string]$VaultPath,
        [Parameter(Mandatory)][string]$Password
    )

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo.FileName = $CliPath
    $process.StartInfo.Arguments = "create --password:stdin `"$VaultPath`""
    $process.StartInfo.UseShellExecute = $false
    $process.StartInfo.CreateNoWindow = $true
    $process.StartInfo.RedirectStandardInput = $true
    $process.StartInfo.RedirectStandardOutput = $true
    $process.StartInfo.RedirectStandardError = $true
    $process.Start() | Out-Null
    $process.StandardInput.WriteLine($Password)
    $process.StandardInput.Close()
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    if (-not $process.WaitForExit(30000)) {
        $process.Kill()
        throw "Cryptomator CLI create timed out."
    }
    $output = ($stdout.GetAwaiter().GetResult()) + $stderr.GetAwaiter().GetResult()
    if ($process.ExitCode -ne 0) {
        throw "Cryptomator CLI create failed: $($output.Trim())"
    }
}

$cliPath = $null
$unlockProcess = $null
$workingRoot = $null
$vaultPath = $null
$mountPoint = $null

try {
    if ($env:OS -ne "Windows_NT") {
        $report.Status = "BLOCKED"
        $report.Error = "Native WinFsp smoke requires Windows."
        throw "BLOCKED"
    }
    if (-not (Test-WinFspInstalled)) {
        $report.Status = "BLOCKED"
        $report.Error = "WinFsp is not installed."
        throw "BLOCKED"
    }

    $cliPath = Resolve-CliPath
    if ([string]::IsNullOrWhiteSpace($cliPath)) {
        $report.Status = "BLOCKED"
        $report.Error = "Cryptomator CLI was not found."
        throw "BLOCKED"
    }

    $workingRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("atlasum-cryptomator-smoke-" + [Guid]::NewGuid().ToString("N"))
    $vaultPath = Join-Path $workingRoot "synthetic-vault"
    New-Item -ItemType Directory -Force -Path $workingRoot | Out-Null

    $password = "AtlasumSyntheticOnly-2027!"
    Invoke-CliCreate -CliPath $cliPath -VaultPath $vaultPath -Password $password
    $report.VaultCreated = Test-Path (Join-Path $vaultPath "masterkey.cryptomator")

    $usedLetters = Get-PSDrive -PSProvider FileSystem |
        Select-Object -ExpandProperty Name
    $mountLetter = $null
    foreach ($letter in @("Z","Y","X","W","V","U","T","S","R","Q","P","O","N","M","L","K","J")) {
        if ($usedLetters -notcontains $letter) {
            $mountLetter = $letter
            break
        }
    }
    if ($null -eq $mountLetter) {
        throw "No free drive letter was available for the synthetic WinFsp mount."
    }
    $mountPoint = "${mountLetter}:"

    $unlockProcess = New-Object System.Diagnostics.Process
    $unlockProcess.StartInfo.FileName = $cliPath
    $unlockProcess.StartInfo.Arguments = "unlock --password:stdin --mounter=org.cryptomator.frontend.fuse.mount.WinFspMountProvider --mountPoint=$mountPoint --volumeName=AtlasumSmoke $vaultPath"
    $unlockProcess.StartInfo.UseShellExecute = $false
    $unlockProcess.StartInfo.CreateNoWindow = $true
    $unlockProcess.StartInfo.RedirectStandardInput = $true
    $unlockProcess.StartInfo.RedirectStandardOutput = $true
    $unlockProcess.StartInfo.RedirectStandardError = $true
    $unlockProcess.Start() | Out-Null
    $unlockProcess.StandardInput.WriteLine($password)
    $unlockProcess.StandardInput.Close()

    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        if ($unlockProcess.HasExited) {
            $stdout = $unlockProcess.StandardOutput.ReadToEnd()
            $stderr = $unlockProcess.StandardError.ReadToEnd()
            throw "Cryptomator unlock exited early: $stdout $stderr"
        }
        $mountDrive = Get-PSDrive -Name $mountLetter -PSProvider FileSystem -ErrorAction SilentlyContinue
        if ($null -ne $mountDrive) {
            $report.MountCreated = $true
            break
        }
        Start-Sleep -Milliseconds 250
    }
    if (-not $report.MountCreated) {
        throw "WinFsp mount did not appear within 15 seconds."
    }

    $mountPath = "$mountLetter" + ":\\"
    $smokeFile = Join-Path $mountPath "atlasum-smoke.txt"
    [System.IO.File]::WriteAllText($smokeFile, "Atlasum synthetic WinFsp smoke")
    $report.FileWritten = Test-Path $smokeFile
    $report.FileVerified = [System.IO.File]::ReadAllText($smokeFile) -eq
        "Atlasum synthetic WinFsp smoke"

    $unlockProcess.Kill()
    $unlockProcess.WaitForExit(5000)
    $report.VaultLocked = $null -eq (
        Get-PSDrive -Name $mountLetter -PSProvider FileSystem -ErrorAction SilentlyContinue)
    if ($report.FileWritten -and $report.FileVerified -and $report.VaultLocked) {
        $report.Status = "PASS"
    }
    else {
        $report.Status = "FAIL"
    }
}
catch {
    if ($_ -eq "BLOCKED") {
        $report.Status = "BLOCKED"
    }
    elseif ([string]::IsNullOrWhiteSpace($report.Error)) {
        $report.Status = "FAIL"
        $report.Error = $_.Exception.Message
    }
}
finally {
    if ($null -ne $unlockProcess -and -not $unlockProcess.HasExited) {
        try {
            $unlockProcess.Kill()
            $unlockProcess.WaitForExit(5000)
        }
        catch {
        }
    }

    if (Test-Path $workingRoot) {
        Remove-Item -Path $workingRoot -Recurse -Force -ErrorAction SilentlyContinue
    }

    $reportPath = Join-Path $outputRoot "cryptomator-winfsp-smoke-report.json"
    $report | ConvertTo-Json -Depth 6 | Set-Content -Path $reportPath -Encoding utf8
    Write-Host "Report: $reportPath"
    switch ($report.Status) {
        "PASS" { exit 0 }
        "BLOCKED" { exit 3 }
        default { exit 1 }
    }
}

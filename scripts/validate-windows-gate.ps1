param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$timestamp = Get-Date -Format "yyyyMMdd-HHmmss"
$outputRoot = Join-Path $repositoryRoot ".validation/windows-$timestamp"
$logsRoot = Join-Path $outputRoot "logs"
$packageRoot = Join-Path $outputRoot "packages"
$consumerRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("package-consumer-" + [Guid]::NewGuid().ToString("N"))
$consumerProjectRoot = Join-Path $consumerRoot "consumer"
$consumerCacheRoot = Join-Path $consumerRoot "nuget-packages"
New-Item -ItemType Directory -Force -Path $logsRoot, $packageRoot | Out-Null

$results = [System.Collections.Generic.List[object]]::new()
$testCounts = [System.Collections.Generic.List[object]]::new()

function Get-MissingMauiWorkloads {
    param([string]$Workloads)

    foreach ($workload in @("maui-windows", "maui-android")) {
        if ($Workloads -notmatch "(?m)^$workload\s") {
            $workload
        }
    }
}

function Test-MauiWorkloadInstalled {
    param(
        [string]$Workloads,
        [Parameter(Mandatory)][string]$Workload
    )

    return $Workloads -match "(?m)^$Workload\s"
}

function Resolve-CryptomatorCli {
    $configuredPath = $env:Atlasum__Cryptomator__ExecutablePath
    if ([string]::IsNullOrWhiteSpace($configuredPath)) {
        foreach ($settingsFile in @(
            (Join-Path $repositoryRoot "src/Atlasum.Web/appsettings.json"),
            (Join-Path $repositoryRoot "src/Atlasum.Web/appsettings.Development.json")
        )) {
            if (Test-Path $settingsFile) {
                try {
                    $settings = Get-Content -Path $settingsFile -Raw | ConvertFrom-Json
                    $configuredPath = $settings.Atlasum.Cryptomator.ExecutablePath
                    if (-not [string]::IsNullOrWhiteSpace($configuredPath)) {
                        break
                    }
                }
                catch {
                }
            }
        }
    }

    $candidates = [System.Collections.Generic.List[string]]::new()
    if (-not [string]::IsNullOrWhiteSpace($configuredPath)) {
        $candidates.Add([Environment]::ExpandEnvironmentVariables($configuredPath))
    }

    $candidates.Add((Join-Path $env:LOCALAPPDATA "Programs/Cryptomator/cryptomator-cli.exe"))
    $candidates.Add((Join-Path $env:LOCALAPPDATA "Cryptomator/cryptomator-cli.exe"))
    $candidates.Add((Join-Path $env:ProgramFiles "Cryptomator/cryptomator-cli.exe"))
    $candidates.Add((Join-Path $env:LOCALAPPDATA "Atlasum/Tools/cryptomator-cli-0.7.1/cryptomator-cli/cryptomator-cli.exe"))

    foreach ($candidate in $candidates) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path $candidate -PathType Leaf)) {
            return (Resolve-Path $candidate).Path
        }
    }

    $command = Get-Command "cryptomator-cli.exe" -CommandType Application -ErrorAction SilentlyContinue
    if ($null -ne $command) {
        return $command.Source
    }

    return $null
}

function Test-CryptomatorDesktopInstalled {
    $registryPaths = @(
        "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*",
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*"
    )
    foreach ($registryPath in $registryPaths) {
        $product = Get-ItemProperty $registryPath -ErrorAction SilentlyContinue |
            Where-Object DisplayName -Match "Cryptomator"
        if ($null -ne $product) {
            return $true
        }
    }

    $candidates = @(
        (Join-Path $env:LOCALAPPDATA "Programs/Cryptomator/Cryptomator.exe"),
        (Join-Path $env:LOCALAPPDATA "Cryptomator/Cryptomator.exe"),
        (Join-Path $env:ProgramFiles "Cryptomator/Cryptomator.exe")
    )
    foreach ($candidate in $candidates) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path $candidate -PathType Leaf)) {
            return $true
        }
    }

    return $false
}

function Test-WinFspInstalled {
    $registryPaths = @(
        "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*",
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*"
    )
    foreach ($registryPath in $registryPaths) {
        $product = Get-ItemProperty $registryPath -ErrorAction SilentlyContinue |
            Where-Object DisplayName -Match "WinFsp"
        if ($null -ne $product) {
            return $true
        }
    }

    return Test-Path "C:\Windows\System32\winfsp-x64.dll" -PathType Leaf
}

function Invoke-GateStep {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][scriptblock]$Command,
        [switch]$CountWarnings
    )

    $logPath = Join-Path $logsRoot (($Name -replace "[^A-Za-z0-9_.-]", "_") + ".log")
    $startedAt = Get-Date
    $result = [ordered]@{
        Name = $Name
        StartedAtUtc = $startedAt.ToUniversalTime().ToString("o")
        Log = $logPath
    }
    try {
        & $Command *>&1 | Tee-Object -FilePath $logPath
        $result.Status = "PASS"
    }
    catch {
        $_ | Out-String | Tee-Object -FilePath $logPath -Append
        $result.Status = "FAIL"
        $result.Error = $_.Exception.Message
    }
    if ($CountWarnings) {
        $warningSummary = Select-String -Path $logPath -Pattern '^\s*(\d+)\s+Warning\(s\)\s*$' |
            Select-Object -Last 1
        if ($null -ne $warningSummary) {
            $result.WarningCount = [int]$warningSummary.Matches[0].Groups[1].Value
        }
        else {
            $result.WarningCount = @(Select-String -Path $logPath -Pattern '\bwarning\s+[A-Z]+\d+\s*:').Count
        }
    }

    $results.Add([pscustomobject]$result)
}

function Invoke-NativeDotnet {
    param([Parameter(Mandatory)][string[]]$Arguments)

    $dotnet = Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1
    $ErrorActionPreference = "Continue"
    $global:LASTEXITCODE = $null
    & $dotnet.Source @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet exited with code ${LASTEXITCODE}: $($Arguments -join ' ')"
    }
}

function Invoke-Dotnet {
    param([Parameter(Mandatory)][string[]]$Arguments)

    Push-Location $repositoryRoot
    try {
        Invoke-NativeDotnet -Arguments $Arguments
    }
    finally {
        Pop-Location
    }
}

function Invoke-TestStep {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$Project
    )

    Invoke-GateStep $Name {
        $resultsDirectory = Join-Path $outputRoot "test-results/$($Name -replace '[^A-Za-z0-9_.-]', '_')"
        $trxName = "$($Name -replace '[^A-Za-z0-9_.-]', '_').trx"
        Invoke-Dotnet -Arguments @(
            "test",
            $Project,
            "-c",
            $Configuration,
            "--nologo",
            "--results-directory",
            $resultsDirectory,
            "--logger",
            "trx;LogFileName=$trxName"
        )

        $trxPath = Join-Path $resultsDirectory $trxName
        [xml]$trx = Get-Content -Path $trxPath -Raw
        $counters = $trx.GetElementsByTagName("Counters")[0]
        $total = [int]$counters.total
        $executed = [int]$counters.executed
        $passed = [int]$counters.passed
        $failed = [int]$counters.failed
        $testCounts.Add([pscustomobject]@{
            Name = $Name
            Total = $total
            Executed = $executed
            Passed = $passed
            Failed = $failed
        })
        if ($total -le 0 -or $executed -ne $total -or $failed -ne 0) {
            throw "TRX reports total=$total, executed=$executed, passed=$passed, failed=$failed; expected total > 0, executed == total, failed == 0."
        }
    }
}

if ($env:OS -ne "Windows_NT") {
    $blockedSummary = [pscustomobject]@{
        Gate = "Atlasum Windows validation"
        OS = [System.Runtime.InteropServices.RuntimeInformation]::OSDescription
        TimestampUtc = (Get-Date).ToUniversalTime().ToString("o")
        Configuration = $Configuration
        OverallStatus = "BLOCKED"
        TestCounts = @()
        Results = @([pscustomobject]@{
            Name = "Native Windows requirement"
            Status = "BLOCKED"
            Error = "Windows XAML/MAUI validation requires a native Windows host."
        })
    }

    $blockedReport = Join-Path $outputRoot "windows-validation-report.json"
    $blockedSummary | ConvertTo-Json -Depth 6 |
        Set-Content -Path $blockedReport -Encoding utf8
    Write-Host "Report: $blockedReport"
    exit 3
}

$workloads = (& dotnet workload list) -join "`n"
$missingWindowsWorkload = -not (Test-MauiWorkloadInstalled -Workloads $workloads -Workload "maui-windows")
$missingAndroidWorkload = -not (Test-MauiWorkloadInstalled -Workloads $workloads -Workload "maui-android")
if ($missingWindowsWorkload) {
    $results.Add([pscustomobject]@{
        Name = "maui-windows workload"
        Status = "BLOCKED"
        Error = "Run 'dotnet workload install maui-windows' before the native Windows gate."
    })
}
if ($missingAndroidWorkload) {
    $results.Add([pscustomobject]@{
        Name = "maui-android workload"
        Status = "BLOCKED"
        Error = "Run 'dotnet workload install maui-android' before the Android native gate."
    })
}

Invoke-TestStep "Core tests" "tests/Atlasum.Core.Tests/Atlasum.Core.Tests.csproj"
Invoke-TestStep "Integration tests" "tests/Atlasum.IntegrationTests/Atlasum.IntegrationTests.csproj"
Invoke-TestStep "Vault tests" "tests/Atlasum.Vault.Tests/Atlasum.Vault.Tests.csproj"
Invoke-TestStep "SecureSync tests" "tests/Atlasum.SecureSync.Tests/Atlasum.SecureSync.Tests.csproj"
Invoke-TestStep "Web tests" "tests/Atlasum.Web.Tests/Atlasum.Web.Tests.csproj"

Invoke-GateStep -Name "Web Release build" -CountWarnings -Command {
    Invoke-Dotnet -Arguments @("build", "src/Atlasum.Web/Atlasum.Web.csproj", "-c", $Configuration, "--nologo")
}
Invoke-GateStep -Name "Console Release build" -CountWarnings -Command {
    Invoke-Dotnet -Arguments @("build", "src/Atlasum.Console/Atlasum.Console.csproj", "-c", $Configuration, "--nologo")
}

if (-not $missingWindowsWorkload) {
    Invoke-GateStep -Name "Windows MAUI Release build" -CountWarnings -Command {
        Invoke-Dotnet -Arguments @(
            "build",
            "src/Atlasum.Maui/Atlasum.Maui.csproj",
            "-f",
            "net10.0-windows10.0.19041.0",
            "-c",
            $Configuration,
            "--nologo"
        )
    }
}

$cryptomatorExecutable = Resolve-CryptomatorCli
$winFspInstalled = Test-WinFspInstalled
$cryptomatorDesktopInstalled = Test-CryptomatorDesktopInstalled
if ([string]::IsNullOrWhiteSpace($cryptomatorExecutable) -or -not $winFspInstalled) {
    $missingNativeTools = [System.Collections.Generic.List[string]]::new()
    if ([string]::IsNullOrWhiteSpace($cryptomatorExecutable)) {
        $missingNativeTools.Add("Cryptomator CLI")
    }
    if (-not $winFspInstalled) {
        $missingNativeTools.Add("WinFsp")
    }

    $results.Add([pscustomobject]@{
        Name = "Cryptomator and WinFsp native detection"
        Status = "BLOCKED"
        Error = "Missing native tools: $($missingNativeTools -join ', ')."
    })
}
else {
    Invoke-GateStep -Name "Cryptomator and WinFsp native detection" -Command {
        & $cryptomatorExecutable list-mounters 2>&1
        if ($LASTEXITCODE -ne 0) {
            throw "Cryptomator CLI list-mounters failed."
        }
    }
    Invoke-GateStep -Name "Cryptomator and WinFsp synthetic smoke" -Command {
        & (Join-Path $repositoryRoot "scripts/smoke-cryptomator-winfsp.ps1") `
            -CryptomatorCliPath $cryptomatorExecutable
        if ($LASTEXITCODE -ne 0) {
            throw "Cryptomator CLI/WinFsp synthetic smoke failed or was blocked."
        }
    }
}

Invoke-GateStep -Name "Windows backup worker Release build" -CountWarnings -Command {
    Invoke-Dotnet -Arguments @(
        "build",
        "src/Atlasum.BackupWorker/Atlasum.BackupWorker.csproj",
        "-c",
        $Configuration,
        "--nologo"
    )
}

$workerPath = Get-ChildItem `
    (Join-Path $repositoryRoot "src/Atlasum.BackupWorker/bin/Release") `
    -Filter "Atlasum.BackupWorker.exe" `
    -Recurse |
    Select-Object -First 1 -ExpandProperty FullName
Invoke-GateStep "Windows backup worker Task Scheduler smoke" {
    if ([string]::IsNullOrWhiteSpace($workerPath)) {
        throw "The Windows backup worker executable was not produced."
    }

    & (Join-Path $repositoryRoot "scripts/test-windows-backup-worker.ps1") `
        -WorkerPath $workerPath
    if ($LASTEXITCODE -ne 0) {
        throw "Windows backup worker Task Scheduler smoke failed."
    }
}

Invoke-GateStep "Vault NuGet pack" {
    Invoke-Dotnet -Arguments @(
        "pack",
        "src/Atlasum.Vault/Atlasum.Vault.csproj",
        "-c",
        $Configuration,
        "-p:PackageVersion=4.0.0-technical-preview.1",
        "-o",
        $packageRoot,
        "--nologo"
    )
}
Invoke-GateStep "SecureSync NuGet pack" {
    Invoke-Dotnet -Arguments @(
        "pack",
        "src/Atlasum.SecureSync/Atlasum.SecureSync.csproj",
        "-c",
        $Configuration,
        "-p:PackageVersion=6.0.0-design-preview.1",
        "-o",
        $packageRoot,
        "--nologo"
    )
}

if ((Get-ChildItem $packageRoot -Filter "Atlasum.Vault.*.nupkg").Count -eq 1 -and
    (Get-ChildItem $packageRoot -Filter "Atlasum.SecureSync.*.nupkg").Count -eq 1) {
    Invoke-GateStep "Fresh package consumer" {
        $previousNugetPackages = $env:NUGET_PACKAGES
        $previousRestoreLockedMode = $env:RestoreLockedMode
        try {
            New-Item -ItemType Directory -Force -Path $consumerRoot, $consumerCacheRoot | Out-Null
            $env:NUGET_PACKAGES = $consumerCacheRoot
            $env:RestoreLockedMode = "false"

            Invoke-NativeDotnet -Arguments @("new", "console", "--framework", "net10.0", "--output", $consumerProjectRoot, "--no-restore")

            $escapedPackageRoot = [System.Security.SecurityElement]::Escape($packageRoot)
            $nugetConfig = @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$escapedPackageRoot" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
"@
            Set-Content -Path (Join-Path $consumerProjectRoot "nuget.config") -Value $nugetConfig -Encoding utf8

            Push-Location $consumerProjectRoot
            try {
                Invoke-NativeDotnet -Arguments @("add", "package", "Atlasum.Vault", "--version", "4.0.0-technical-preview.1", "--no-restore")
                Invoke-NativeDotnet -Arguments @("add", "package", "Atlasum.SecureSync", "--version", "6.0.0-design-preview.1", "--no-restore")
                Invoke-NativeDotnet -Arguments @("restore")

                $program = @'
using Atlasum.SecureSync;
using Atlasum.Vault;

const string password = "windows-consumer-password-1234567890!";
var root = Path.Combine(Path.GetTempPath(), "AtlasumWindowsGate", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var vaultPath = Path.Combine(root, "synthetic.vault");
using var alpha = DeviceIdentity.Create();
using var beta = DeviceIdentity.Create();
try
{
    using var offer = PairingProtocol.CreateOffer(alpha);
    using var code = PairingCode.FromHex(offer.Code.ToHex());
    var invitationIdentity = offer.Invitation.Identity;
    var invitation = PairingInvitation.FromWire(
        offer.Invitation.InvitationId,
        new DevicePublicIdentity(
            invitationIdentity.DeviceId,
            invitationIdentity.GetSigningPublicKey(),
            invitationIdentity.GetAgreementPublicKey()),
        offer.Invitation.GetCodeHash(),
        offer.Invitation.GetCodeProof(),
        offer.Invitation.GetSignature());
    var acceptance = PairingProtocol.Accept(beta, invitation, code);
    var responseIdentity = acceptance.Response.Identity;
    var response = PairingResponse.FromWire(
        acceptance.Response.InvitationId,
        acceptance.Response.GetInvitationHash(),
        acceptance.Response.GetCodeHash(),
        acceptance.Response.GetCodeProof(),
        new DevicePublicIdentity(
            responseIdentity.DeviceId,
            responseIdentity.GetSigningPublicKey(),
            responseIdentity.GetAgreementPublicKey()),
        acceptance.Response.GetSignature());
    var peer = PairingProtocol.Complete(alpha, offer, response);
    if (peer.DeviceId != beta.DeviceId) throw new Exception("Pairing mismatch.");

    using var creation = VaultStore.Create(vaultPath, password.AsMemory());
    using var session = VaultStore.Open(vaultPath, password.AsMemory());
    session.Write("synthetic-entry", "windows gate"u8.ToArray());
    if (!session.VerifyIntegrity().IsValid) throw new Exception("Vault verification failed.");
    Console.WriteLine("Windows package consumer PASS");
}
finally
{
    Directory.Delete(root, recursive: true);
}
'@
                Set-Content -Path (Join-Path $consumerProjectRoot "Program.cs") -Value $program -Encoding utf8

                Invoke-NativeDotnet -Arguments @("run", "--project", $consumerProjectRoot, "-c", "Release", "--no-restore")
            }
            finally {
                Pop-Location
            }
        }
        finally {
            if ($null -eq $previousNugetPackages) {
                Remove-Item Env:NUGET_PACKAGES -ErrorAction SilentlyContinue
            }
            else {
                $env:NUGET_PACKAGES = $previousNugetPackages
            }
            if ($null -eq $previousRestoreLockedMode) {
                Remove-Item Env:RestoreLockedMode -ErrorAction SilentlyContinue
            }
            else {
                $env:RestoreLockedMode = $previousRestoreLockedMode
            }

            if (Test-Path $consumerRoot) {
                Remove-Item -Path $consumerRoot -Recurse -Force
            }
        }
    }
}
else {
    $results.Add([pscustomobject]@{
        Name = "Fresh package consumer"
        Status = "BLOCKED"
        Error = "One or both NuGet package pack steps did not produce exactly one artifact."
    })
}

$summary = [pscustomobject]@{
    Gate = "Atlasum Windows validation"
    Machine = $env:COMPUTERNAME
    OS = (Get-CimInstance Win32_OperatingSystem).Caption
    Dotnet = (& dotnet --version)
    TimestampUtc = (Get-Date).ToUniversalTime().ToString("o")
    Configuration = $Configuration
    TestCounts = $testCounts
    Results = $results
    OverallStatus = if ($results | Where-Object Status -eq "FAIL") {
        "FAIL"
    }
    elseif ($results | Where-Object Status -eq "BLOCKED") {
        "BLOCKED"
    }
    else {
        "PASS"
    }
}

$reportPath = Join-Path $outputRoot "windows-validation-report.json"
$summary | ConvertTo-Json -Depth 6 | Set-Content -Path $reportPath -Encoding utf8
$summary | Format-List
Write-Host "Report: $reportPath"

switch ($summary.OverallStatus) {
    "PASS" { exit 0 }
    "FAIL" { exit 1 }
    "BLOCKED" { exit 3 }
}

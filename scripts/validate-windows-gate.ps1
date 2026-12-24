param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$timestamp = Get-Date -Format "yyyyMMdd-HHmmss"
$outputRoot = Join-Path $repositoryRoot ".validation/windows-$timestamp"
$logsRoot = Join-Path $outputRoot "logs"
$packageRoot = Join-Path $outputRoot "packages"
$consumerRoot = Join-Path $outputRoot "package-consumer"
New-Item -ItemType Directory -Force -Path $logsRoot, $packageRoot | Out-Null

$results = [System.Collections.Generic.List[object]]::new()

function Invoke-GateStep {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][scriptblock]$Command
    )

    $logPath = Join-Path $logsRoot (($Name -replace "[^A-Za-z0-9_.-]", "_") + ".log")
    $startedAt = Get-Date
    try {
        & $Command *>&1 | Tee-Object -FilePath $logPath
        $results.Add([pscustomobject]@{
            Name = $Name
            Status = "PASS"
            StartedAtUtc = $startedAt.ToUniversalTime().ToString("o")
            Log = $logPath
        })
    }
    catch {
        $_ | Out-String | Tee-Object -FilePath $logPath -Append
        $results.Add([pscustomobject]@{
            Name = $Name
            Status = "FAIL"
            StartedAtUtc = $startedAt.ToUniversalTime().ToString("o")
            Log = $logPath
            Error = $_.Exception.Message
        })
    }
}

function Invoke-Dotnet {
    param([Parameter(ValueFromRemainingArguments)][string[]]$Arguments)

    Push-Location $repositoryRoot
    try {
        & dotnet @Arguments
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet exited with code $LASTEXITCODE: $($Arguments -join ' ')"
        }
    }
    finally {
        Pop-Location
    }
}

function Invoke-TestStep {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$Project,
        [Parameter(Mandatory)][int]$ExpectedTotal
    )

    Invoke-GateStep $Name {
        $resultsDirectory = Join-Path $outputRoot "test-results/$($Name -replace '[^A-Za-z0-9_.-]', '_')"
        $trxName = "$($Name -replace '[^A-Za-z0-9_.-]', '_').trx"
        Invoke-Dotnet @(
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
        if ($total -ne $ExpectedTotal -or $executed -ne $ExpectedTotal -or
            $passed -ne $ExpectedTotal -or $failed -ne 0) {
            throw "Expected $ExpectedTotal/$ExpectedTotal tests; TRX reports total=$total, executed=$executed, passed=$passed, failed=$failed."
        }
    }
}

if (-not $IsWindows) {
    $blockedSummary = [pscustomobject]@{
        Gate = "Atlasum Windows validation"
        OS = [System.Runtime.InteropServices.RuntimeInformation]::OSDescription
        TimestampUtc = (Get-Date).ToUniversalTime().ToString("o")
        Configuration = $Configuration
        OverallStatus = "BLOCKED"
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
if ($workloads -notmatch "(?m)^maui-windows\s") {
    $results.Add([pscustomobject]@{
        Name = "MAUI Windows workload"
        Status = "BLOCKED"
        Error = "Run 'dotnet workload install maui-windows' before the native Windows gate."
    })
}

Invoke-TestStep "Core tests" "tests/Atlasum.Core.Tests/Atlasum.Core.Tests.csproj" 22
Invoke-TestStep "Integration tests" "tests/Atlasum.IntegrationTests/Atlasum.IntegrationTests.csproj" 64
Invoke-TestStep "Vault tests" "tests/Atlasum.Vault.Tests/Atlasum.Vault.Tests.csproj" 14
Invoke-TestStep "SecureSync tests" "tests/Atlasum.SecureSync.Tests/Atlasum.SecureSync.Tests.csproj" 15

Invoke-GateStep "Web Release build" {
    Invoke-Dotnet @("build", "src/Atlasum.Web/Atlasum.Web.csproj", "-c", $Configuration, "--nologo", "-warnaserror")
}
Invoke-GateStep "Console Release build" {
    Invoke-Dotnet @("build", "src/Atlasum.Console/Atlasum.Console.csproj", "-c", $Configuration, "--nologo", "-warnaserror")
}

if ($workloads -match "(?m)^maui-windows\s") {
    Invoke-GateStep "Windows MAUI Release build" {
        Invoke-Dotnet @(
            "build",
            "src/Atlasum.Maui/Atlasum.Maui.csproj",
            "-f",
            "net10.0-windows10.0.19041.0",
            "-c",
            $Configuration,
            "-p:TargetFrameworks=net10.0-windows10.0.19041.0",
            "--nologo",
            "-warnaserror"
        )
    }
}

Invoke-GateStep "Vault NuGet pack" {
    Invoke-Dotnet @(
        "pack",
        "src/Atlasum.Vault/Atlasum.Vault.csproj",
        "-c",
        $Configuration,
        "-p:PackageVersion=4.0.0-technical-preview.1",
        "-o",
        $packageRoot,
        "--nologo",
        "-warnaserror"
    )
}
Invoke-GateStep "SecureSync NuGet pack" {
    Invoke-Dotnet @(
        "pack",
        "src/Atlasum.SecureSync/Atlasum.SecureSync.csproj",
        "-c",
        $Configuration,
        "-p:PackageVersion=6.0.0-design-preview.1",
        "-o",
        $packageRoot,
        "--nologo",
        "-warnaserror"
    )
}

if ((Get-ChildItem $packageRoot -Filter "Atlasum.Vault.*.nupkg").Count -eq 1 -and
    (Get-ChildItem $packageRoot -Filter "Atlasum.SecureSync.*.nupkg").Count -eq 1) {
    Invoke-GateStep "Fresh package consumer" {
        & dotnet new console --framework net10.0 --output $consumerRoot --no-restore
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet new exited with code $LASTEXITCODE"
        }

        & dotnet add $consumerRoot package Atlasum.Vault `
            --version "4.0.0-technical-preview.1" `
            --source $packageRoot `
            --no-restore
        if ($LASTEXITCODE -ne 0) {
            throw "Adding Atlasum.Vault package failed."
        }

        & dotnet add $consumerRoot package Atlasum.SecureSync `
            --version "6.0.0-design-preview.1" `
            --source $packageRoot `
            --no-restore
        if ($LASTEXITCODE -ne 0) {
            throw "Adding Atlasum.SecureSync package failed."
        }

        & dotnet restore $consumerRoot `
            --source $packageRoot `
            --source "https://api.nuget.org/v3/index.json"
        if ($LASTEXITCODE -ne 0) {
            throw "Package consumer restore failed."
        }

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
        Set-Content -Path (Join-Path $consumerRoot "Program.cs") -Value $program -Encoding utf8

        & dotnet run --project $consumerRoot -c Release --no-restore
        if ($LASTEXITCODE -ne 0) {
            throw "Package consumer smoke failed."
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

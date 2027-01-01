$ErrorActionPreference = "Stop"
$gatePath = Join-Path $PSScriptRoot "../scripts/validate-windows-gate.ps1"
$tokens = $null
$parseErrors = $null
$gateAst = [System.Management.Automation.Language.Parser]::ParseFile($gatePath, [ref]$tokens, [ref]$parseErrors)
if ($parseErrors.Count -ne 0) {
    throw "Windows gate contains PowerShell syntax errors: $parseErrors"
}

foreach ($scriptPath in @(
    (Join-Path $PSScriptRoot "../scripts/install-windows-backup-worker.ps1"),
    (Join-Path $PSScriptRoot "../scripts/uninstall-windows-backup-worker.ps1"),
    (Join-Path $PSScriptRoot "../scripts/test-windows-backup-worker.ps1"),
    (Join-Path $PSScriptRoot "../scripts/set-windows-restic-password.ps1")
)) {
    $scriptTokens = $null
    $scriptErrors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile(
        $scriptPath,
        [ref]$scriptTokens,
        [ref]$scriptErrors)
    if ($scriptErrors.Count -ne 0) {
        throw "PowerShell syntax error in '$scriptPath': $scriptErrors"
    }
}

foreach ($name in @("Invoke-GateStep", "Invoke-NativeDotnet", "Get-MissingMauiWorkloads")) {
    $definition = $gateAst.Find({
        param($node)
        $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $true)
    if ($null -eq $definition) {
        throw "Windows gate is missing $name."
    }
    Invoke-Expression $definition.Extent.Text
}

$both = "maui-windows 10.0`nmaui-android 10.0"
if (@(Get-MissingMauiWorkloads $both).Count -ne 0) {
    throw "Both MAUI workloads should satisfy the gate."
}
foreach ($workload in @("maui-windows", "maui-android")) {
    $missing = @(Get-MissingMauiWorkloads "$workload 10.0")
    if ($missing.Count -ne 1 -or $missing[0] -eq $workload) {
        throw "The gate did not identify the missing MAUI workload."
    }
}
if (@(Get-MissingMauiWorkloads "").Count -ne 2) {
    throw "The gate did not identify both missing MAUI workloads."
}

$logsRoot = Join-Path ([System.IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString("N"))
$results = [System.Collections.Generic.List[object]]::new()
New-Item -ItemType Directory -Path $logsRoot | Out-Null
try {
    Invoke-GateStep "PowerShell error" {
        Get-Item -LiteralPath (Join-Path $logsRoot "missing")
        throw "The step continued after a PowerShell error."
    }
    if ($results[0].Status -ne "FAIL" -or $results[0].Error -eq "The step continued after a PowerShell error.") {
        throw "A PowerShell error did not stop the gate step."
    }

    if (@(Invoke-NativeDotnet -Arguments @("--version")).Count -eq 0) {
        throw "The dotnet version command produced no output."
    }

    $nativeExecutable = (Get-Process -Id $PID).Path
    function Get-Command {
        param($Name, $CommandType, $ErrorAction)
        [pscustomobject]@{ Source = $nativeExecutable }
    }
    Invoke-GateStep "Native stderr success" {
        $command = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes('[Console]::Error.WriteLine("native stderr"); exit 0'))
        Invoke-NativeDotnet -Arguments @("-NoProfile", "-EncodedCommand", $command)
    }
    $nativeLog = Get-Content -Path (Join-Path $logsRoot "Native_stderr_success.log") -Raw
    if ($results[1].Status -ne "PASS" -or $nativeLog -notmatch "native stderr") {
        throw "Successful native stderr was not retained."
    }

    Invoke-GateStep "Native error exit" {
        $command = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes('[Console]::Error.WriteLine("native failure"); exit 9'))
        Invoke-NativeDotnet -Arguments @("-NoProfile", "-EncodedCommand", $command)
    }
    if ($results[2].Status -ne "FAIL" -or $results[2].Error -notmatch "code 9") {
        throw "A nonzero native exit did not fail the gate step."
    }
    if ($ErrorActionPreference -ne "Stop") {
        throw "The caller's error preference changed."
    }
}
finally {
    Remove-Item -LiteralPath $logsRoot -Recurse -Force
}

Write-Host "Windows gate error handling tests passed."
$global:LASTEXITCODE = 0

param(
    [string]$CryptomatorCliPath,
    [string]$VaultPath,
    [string]$MountRoot,
    [int]$Trials = 5
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$timestamp = Get-Date -Format "yyyyMMdd-HHmmss"
$outputRoot = Join-Path $repositoryRoot ".validation/winfsp-$timestamp"
$benchmarkRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("atlasum-winfsp-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $outputRoot, $benchmarkRoot | Out-Null

$measurement = [ordered]@{
    TimestampUtc = (Get-Date).ToUniversalTime().ToString("o")
    OS = [System.Runtime.InteropServices.RuntimeInformation]::OSDescription
    Machine = $env:COMPUTERNAME
    Trials = $Trials
    Status = "BLOCKED"
    VaultPath = $VaultPath
    MountRoot = $MountRoot
    Operations = [System.Collections.Generic.List[object]]::new()
}

function Measure-MedianMilliseconds {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][scriptblock]$Operation
    )

    $samples = [System.Collections.Generic.List[double]]::new()
    for ($trial = 0; $trial -lt $Trials; $trial++) {
        $watch = [System.Diagnostics.Stopwatch]::StartNew()
        & $Operation
        $watch.Stop()
        $samples.Add([double]$watch.Elapsed.TotalMilliseconds)
    }

    $sorted = @($samples | Sort-Object)
    $median = $sorted[[Math]::Floor(($sorted.Count - 1) / 2)]
    $measurement.Operations.Add([pscustomobject]@{
        Name = $Name
        MedianMilliseconds = [Math]::Round($median, 2)
        SamplesMilliseconds = $sorted
    })
}

try {
    if ($env:OS -ne "Windows_NT") {
        $measurement.Status = "BLOCKED"
        $measurement.Error = "WinFsp benchmark requires native Windows."
        throw "BLOCKED"
    }
    if ($Trials -lt 1 -or $Trials -gt 20) {
        throw "Trials must be between 1 and 20."
    }

    if ([string]::IsNullOrWhiteSpace($CryptomatorCliPath)) {
        $CryptomatorCliPath = Get-Command "cryptomator-cli.exe" -CommandType Application -ErrorAction SilentlyContinue |
            Select-Object -First 1 -ExpandProperty Source
    }

    $winFspInstalled = $false
    foreach ($registryPath in @(
        "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*",
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*"
    )) {
        $product = Get-ItemProperty $registryPath -ErrorAction SilentlyContinue |
            Where-Object DisplayName -Match "WinFsp"
        if ($null -ne $product) {
            $winFspInstalled = $true
            break
        }
    }

    if ([string]::IsNullOrWhiteSpace($CryptomatorCliPath) -or -not (Test-Path $CryptomatorCliPath -PathType Leaf)) {
        $measurement.Status = "BLOCKED"
        $measurement.Error = "Cryptomator CLI was not found."
        throw "BLOCKED"
    }
    if (-not $winFspInstalled) {
        $measurement.Status = "BLOCKED"
        $measurement.Error = "WinFsp was not found."
        throw "BLOCKED"
    }

    $baselineRoot = Join-Path $benchmarkRoot "baseline"
    New-Item -ItemType Directory -Force -Path $baselineRoot | Out-Null

    $gitStatusOperation = {
        Push-Location $baselineRoot
        try {
            git init --quiet
            git status --porcelain
        }
        finally {
            Pop-Location
        }
    }
    Measure-MedianMilliseconds "git-status-cold-or-warm" $gitStatusOperation

    $createDeleteOperation = {
        $filesRoot = Join-Path $baselineRoot ("small-files-" + [Guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Force -Path $filesRoot | Out-Null
        for ($index = 0; $index -lt 20000; $index++) {
            [System.IO.File]::WriteAllText(
                (Join-Path $filesRoot ("file-$($index.ToString('D5')).txt")),
                "synthetic")
        }
        [System.IO.Directory]::Delete($filesRoot, $true)
    }
    Measure-MedianMilliseconds "create-and-delete-20000-files" $createDeleteOperation

    $fileWriteOperation = {
        $writeRoot = Join-Path $baselineRoot ("writes-" + [Guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Force -Path $writeRoot | Out-Null
        for ($index = 0; $index -lt 1000; $index++) {
            [System.IO.File]::WriteAllText(
                (Join-Path $writeRoot ("write-$($index.ToString('D4')).txt")),
                ("x" * 4096))
        }
        [System.IO.Directory]::Delete($writeRoot, $true)
    }
    Measure-MedianMilliseconds "write-and-delete-1000x4KiB" $fileWriteOperation

    if ([string]::IsNullOrWhiteSpace($VaultPath) -or [string]::IsNullOrWhiteSpace($MountRoot)) {
        $measurement.Status = "PARTIAL"
        $measurement.Error = "NTFS synthetic operations completed; Cryptomator mount parameters were not supplied."
    }
    else {
        $measurement.Status = "BLOCKED"
        $measurement.Error = "Cryptomator mount and WinFsp measurement requires a live vault and explicit manual unlock; not executed in this automated run."
    }
}
catch {
    if ($_ -ne "BLOCKED" -and [string]::IsNullOrWhiteSpace($measurement.Error)) {
        $measurement.Status = "FAIL"
        $measurement.Error = $_.Exception.Message
    }
}
finally {
    $reportPath = Join-Path $outputRoot "winfsp-benchmark-report.json"
    $measurement | ConvertTo-Json -Depth 8 | Set-Content -Path $reportPath -Encoding utf8
    if (Test-Path $benchmarkRoot) {
        Remove-Item -Path $benchmarkRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
    Write-Host "Report: $reportPath"
    if ($measurement.Status -eq "FAIL") {
        exit 1
    }
    if ($measurement.Status -eq "BLOCKED") {
        exit 3
    }
    exit 0
}

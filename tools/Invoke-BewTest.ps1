<#
.SYNOPSIS
    In-game test run for Better Exception Window (tests/README.md), after WarbandDateTime's Invoke-DateTest.ps1.

.DESCRIPTION
    Builds and installs BEW (build.ps1 -Task Build,Install), builds the test module, deploys it to
    <game>\Modules\BewTests, launches Bannerlord unattended with Harmony, BEW, the official sandbox modules and the test
    module, waits for the done marker, collects the results and the launch's rgl_log, and cleans up.

    Exit code: 0 = all tests passed, 1 = test failures, 2 = incomplete (crash, timeout, no results, preflight error),
    3 = build failure.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\Invoke-BewTest.ps1
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\Invoke-BewTest.ps1 -Tests engine_caches -SkipBuild
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\Invoke-BewTest.ps1 -DryRun
#>
[CmdletBinding()]
param(
    [string] $Tests = 'engine_caches,facegen_voice',
    [int] $TimeoutMinutes = 10,
    [string] $GameDir = 'D:\Steam\steamapps\common\Mount & Blade II Bannerlord',
    [string[]] $Modules = @('Bannerlord.Harmony', 'BetterExceptionWindow', 'Native', 'SandBoxCore', 'Sandbox'),
    [switch] $SkipBuild,
    [switch] $KeepTestModule,
    [switch] $DryRun
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$gameBin = Join-Path $GameDir 'bin\Win64_Shipping_Client'
$gameExe = Join-Path $gameBin 'Bannerlord.exe'
$testSource = Join-Path $root 'tests\BewTests\Module'
$testTarget = Join-Path $GameDir 'Modules\BewTests'
$logDir = 'C:\ProgramData\Mount and Blade II Bannerlord\logs'
$engineConfig = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Mount and Blade II Bannerlord\Configs\engine_config.txt'
$runDir = Join-Path $root ('out\test-runs\' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
$jobFile = Join-Path $runDir 'job.txt'
$resultFile = Join-Path $runDir 'results.jsonl'
$doneFile = Join-Path $runDir 'done.txt'
$engineBackup = Join-Path $runDir 'engine_config.txt.bak'
$argsLine = '/singleplayer _MODULES_*' + (($Modules + 'BewTests') -join '*') + '*_MODULES_'

function Write-Step([string]$Text, [string]$Color = 'Gray') { Write-Host "[bew-test] $Text" -ForegroundColor $Color }
function Get-Game { @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like 'Bannerlord*' -or $_.ProcessName -like 'TaleWorlds.MountAndBlade*' }) }

# --- preflight ---
if (-not (Test-Path -LiteralPath $gameExe)) { Write-Step "Bannerlord.exe not found: $gameExe (pass -GameDir)" 'Red'; exit 2 }
if ((Get-Game).Count -gt 0) { Write-Step 'Bannerlord is running; close it first.' 'Red'; exit 2 }
if (-not (Get-Process -Name steam -ErrorAction SilentlyContinue)) { Write-Step 'Steam is not running: Harmony and BEW are workshop modules and are only found through Steam.' 'Yellow' }
if (Test-Path -LiteralPath $testTarget) {
    $item = Get-Item -LiteralPath $testTarget -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { Write-Step "$testTarget is a junction or symlink; refusing to touch it." 'Red'; exit 2 }
}

if ($DryRun) {
    Write-Step "DRY RUN: build.ps1 -Task Build,Install; dotnet build tests\BewTests -c Release" 'Yellow'
    Write-Step "DRY RUN: copy $testSource -> $testTarget" 'Yellow'
    Write-Step "DRY RUN: job $jobFile (tests=$Tests), engine_config safely_exited = 1 (backed up, restored)" 'Yellow'
    Write-Step "DRY RUN: launch $gameExe $argsLine with BEW_TEST_JOB=$jobFile; wait for $doneFile or $TimeoutMinutes min" 'Yellow'
    exit 0
}

# --- build ---
if (-not $SkipBuild) {
    Write-Step 'building and installing BEW'
    try { & (Join-Path $root 'build.ps1') -Task Build, Install *> (Join-Path $env:TEMP 'bew-test-build.log') }
    catch { Write-Step "BEW build failed: $($_.Exception.Message) (log: $env:TEMP\bew-test-build.log)" 'Red'; exit 3 }
    Write-Step 'building the test module'
    & dotnet build (Join-Path $root 'tests\BewTests\BewTests.vbproj') -c Release -nologo -v q
    if ($LASTEXITCODE -ne 0) { Write-Step 'test module build failed' 'Red'; exit 3 }
}

New-Item -ItemType Directory -Path $runDir -Force | Out-Null
$exitCode = 2
$process = $null
try {
    # --- deploy ---
    if (Test-Path -LiteralPath $testTarget) { Remove-Item -LiteralPath $testTarget -Recurse -Force }
    New-Item -ItemType Directory -Path (Join-Path $testTarget 'bin\Win64_Shipping_Client') -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $testSource 'SubModule.xml') -Destination $testTarget
    Copy-Item -Path (Join-Path $testSource 'bin\Win64_Shipping_Client\BewTests.*') -Destination (Join-Path $testTarget 'bin\Win64_Shipping_Client')

    # --- job and configs ---
    [IO.File]::WriteAllLines($jobFile, [string[]]@("result_file=$resultFile", "done_file=$doneFile", "tests=$Tests"), (New-Object Text.UTF8Encoding($false)))
    Copy-Item -LiteralPath $engineConfig -Destination $engineBackup -Force
    # A session that did not exit cleanly makes the engine ask about safe mode, which would block the run.
    $text = [IO.File]::ReadAllText($engineConfig)
    [IO.File]::WriteAllText($engineConfig, ($text -replace '(?m)^(safely_exited\s*=\s*)\d+', '${1}1'), (New-Object Text.UTF8Encoding($false)))

    # --- launch ---
    $psi = New-Object Diagnostics.ProcessStartInfo($gameExe, $argsLine)
    $psi.WorkingDirectory = $gameBin
    $psi.UseShellExecute = $false
    $psi.EnvironmentVariables['BEW_TEST_JOB'] = $jobFile
    $started = Get-Date
    $process = [Diagnostics.Process]::Start($psi)
    Write-Step "launched pid $($process.Id): $argsLine" 'Cyan'

    # --- wait ---
    $deadline = $started.AddMinutes($TimeoutMinutes)
    while (-not $process.HasExited -and -not (Test-Path -LiteralPath $doneFile) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 2 }
    if (Test-Path -LiteralPath $doneFile) {
        if (-not $process.WaitForExit(60000)) { Write-Step 'no exit 60 s after the done marker; stopping the game' 'Yellow'; Get-Game | Stop-Process -Force }
    }
    elseif (-not $process.HasExited) {
        Write-Step "timeout after $TimeoutMinutes min; stopping the game" 'Red'
        Get-Game | Stop-Process -Force
    }
    $process.WaitForExit(15000) | Out-Null
    Start-Sleep -Seconds 3
    Get-Game | Where-Object { $_.StartTime -ge $started } | Stop-Process -Force -ErrorAction SilentlyContinue
    Write-Step ('game ended after {0:N0} s' -f ((Get-Date) - $started).TotalSeconds)

    # --- collect ---
    foreach ($name in @("rgl_log_$($process.Id).txt", "rgl_log_errors_$($process.Id).txt")) {
        $log = Join-Path $logDir $name
        if (Test-Path -LiteralPath $log) { Copy-Item -LiteralPath $log -Destination $runDir }
    }
    $rows = @()
    if (Test-Path -LiteralPath $resultFile) { $rows = @(Get-Content -LiteralPath $resultFile | ForEach-Object { $_ | ConvertFrom-Json }) }
    foreach ($row in $rows | Where-Object { $_.event -eq 'pass' -or $_.event -eq 'fail' }) {
        $color = if ($row.event -eq 'pass') { 'Green' } else { 'Red' }
        Write-Step ("{0,-5} {1} / {2}: {3}" -f $row.event.ToUpper(), $row.test, $row.check, $row.detail) $color
    }
    if (Test-Path -LiteralPath $doneFile) {
        $verdict = (Get-Content -LiteralPath $doneFile -Raw).Trim()
        $exitCode = if ($verdict -eq 'PASS') { 0 } else { 1 }
        Write-Step "verdict: $verdict" $(if ($exitCode -eq 0) { 'Green' } else { 'Red' })
    }
    else {
        $last = $rows | Where-Object { $_.event -eq 'stage' } | Select-Object -Last 1
        Write-Step "INCOMPLETE: no done marker (game crashed or timed out); last stage: $($last.name)" 'Red'
        $exitCode = 2
    }
}
finally {
    if (Test-Path -LiteralPath $engineBackup) { Copy-Item -LiteralPath $engineBackup -Destination $engineConfig -Force; Write-Step 'restored engine_config.txt' }
    if (-not $KeepTestModule -and (Test-Path -LiteralPath $testTarget) -and (Get-Game).Count -eq 0) {
        Remove-Item -LiteralPath $testTarget -Recurse -Force -ErrorAction SilentlyContinue
        Write-Step "removed $testTarget"
    }
    Write-Step "results: $runDir"
}
exit $exitCode

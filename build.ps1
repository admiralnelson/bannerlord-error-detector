<#
.SYNOPSIS
    Build / install / publish pipeline for BetterExceptionWindow.

.DESCRIPTION
    Build   : NuGet restore + compile all projects (Release) and stage a clean module folder in _build\module\BetterExceptionWindow
    Install : copy the staged module into $(ModuleInstallDir) (default: the Steam Workshop content folder of item 2875478172)
    Package : zip the staged module as Modules\BetterExceptionWindow\... for a manual Nexus Mods upload (_build\BetterExceptionWindow-<version>.zip)
    Publish : upload the staged module to Steam Workshop item 2875478172 using TaleWorlds.MountAndBlade.SteamWorkshop.exe
              (Steam must be running and logged in with the account that owns the item)

    Paths come from Directory.Build.props (override with env vars or Directory.Build.user.props).

.EXAMPLE
    .\build.ps1                                   # Build + Install
    .\build.ps1 -Task Build
    .\build.ps1 -Task Publish -ChangeNotes "Fix crash on startup"
    .\build.ps1 -Task All -ChangeNotes "v8.0.1"   # Build + Install + Publish
#>
[CmdletBinding()]
param(
    [ValidateSet('Build', 'Install', 'Package', 'Publish', 'All')]
    [string[]] $Task = @('Build', 'Install'),

    [ValidateSet('Release', 'Debug')]
    [string] $Configuration = 'Release',

    # Steam Workshop change notes. Defaults to "<SubModule version> (<git commit>)".
    [string] $ChangeNotes,

    # Workshop tags; must be sent on every update or Steam may drop them.
    [string[]] $Tags = @('Utility', 'Medieval', 'Singleplayer', 'Multiplayer', 'v1.5.7'),

    # C++ toolset for the native crash-test DLL. Auto-detected (newest installed) when empty.
    [string] $PlatformToolset,

    # Skip the "really publish?" prompt.
    [switch] $Yes
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$Root       = $PSScriptRoot
$BuildDir   = Join-Path $Root '_build'
$BinOut     = Join-Path $BuildDir "bin\$Configuration"
$ModuleName = 'BetterExceptionWindow'
$StageDir   = Join-Path $BuildDir "module\$ModuleName"
$MainProj   = Join-Path $Root 'BetterExceptionWindow.vbproj'
$UiProj     = Join-Path $Root 'supporting modules\BetterExceptionWindowUI\BetterExceptionWindowUI.vbproj'
$NativeProj = Join-Path $Root 'supporting modules\BetterExceptionWindowUnsafeExceptionTester\BewNativeCodeCrashTest\BewNativeCodeCrashTest.vcxproj'

if ($Task -contains 'All') { $Task = @('Build', 'Install', 'Publish') }

function Write-Step($msg) { Write-Host "`n==> $msg" -ForegroundColor Cyan }

function Get-VsInstallPath {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path $vswhere)) { throw "vswhere.exe not found; install Visual Studio (with MSBuild)." }
    $path = & $vswhere -latest -prerelease -products * -requires Microsoft.Component.MSBuild -property installationPath
    if (-not $path) { throw 'No Visual Studio installation with MSBuild found.' }
    return ($path | Select-Object -First 1)
}

$VsPath  = Get-VsInstallPath
$MSBuild = Join-Path $VsPath 'MSBuild\Current\Bin\MSBuild.exe'
if (-not (Test-Path $MSBuild)) { throw "MSBuild not found at $MSBuild" }

function Invoke-MSBuild {
    & $MSBuild @args '-nologo' '-verbosity:minimal'
    if ($LASTEXITCODE -ne 0) { throw "MSBuild failed (exit $LASTEXITCODE): $args" }
}

# Read the path properties from Directory.Build.props so the script and the projects agree.
function Get-BuildPaths {
    $names = 'BannerlordDir', 'ModuleInstallDir', 'WorkshopItemId', 'HarmonyModuleDir', 'McmModuleDir'
    $json = & $MSBuild $MainProj '-nologo' ($names | ForEach-Object { "-getProperty:$_" })
    if ($LASTEXITCODE -ne 0) { throw 'Could not evaluate MSBuild properties.' }
    return ($json | Out-String | ConvertFrom-Json).Properties
}
$Paths = Get-BuildPaths

function Get-ModuleVersion {
    [xml]$sub = Get-Content (Join-Path $Root "$ModuleName\SubModule.xml") -Raw
    return $sub.Module.Version.value
}

function Get-GitCommit {
    $c = & git -c safe.directory=* -C $Root rev-parse --short HEAD 2>$null
    if ($LASTEXITCODE -eq 0 -and $c) { return $c.Trim() } else { return 'unknown' }
}

# ---------------------------------------------------------------------------
function Invoke-Build {
    Write-Step "Checking dependencies"
    foreach ($p in @(
            @{ Name = 'Bannerlord';         Path = Join-Path $Paths.BannerlordDir 'bin\Win64_Shipping_Client\TaleWorlds.Core.dll' },
            @{ Name = 'Harmony (workshop)'; Path = Join-Path $Paths.HarmonyModuleDir 'bin\Win64_Shipping_Client\0Harmony.dll' },
            @{ Name = 'MCM (workshop)';     Path = Join-Path $Paths.McmModuleDir 'bin\Win64_Shipping_Client\MCMv5.dll' })) {
        if (-not (Test-Path -LiteralPath $p.Path)) { throw "$($p.Name) not found: $($p.Path). Fix paths in Directory.Build.props / Directory.Build.user.props." }
        Write-Host "  ok  $($p.Name)"
    }

    if (Test-Path $BinOut) { Remove-Item $BinOut -Recurse -Force }
    $outDir = "$BinOut\\"   # doubled: PS 5.1 quotes args with spaces, a single trailing \ would escape the quote

    Write-Step "Restoring NuGet packages"
    Invoke-MSBuild (Join-Path $Root 'BetterExceptionWindow.sln') '-t:Restore' '-p:RestorePackagesConfig=true'

    Write-Step "Building native crash-test DLL (x64)"
    if (-not $PlatformToolset) {
        $PlatformToolset = Get-ChildItem (Join-Path $VsPath 'MSBuild\Microsoft\VC\*\Platforms\x64\PlatformToolsets\*') -Directory -ErrorAction SilentlyContinue |
            Where-Object Name -Match '^v\d+$' | Sort-Object { [int]$_.Name.Substring(1) } | Select-Object -Last 1 -ExpandProperty Name
        if (-not $PlatformToolset) { throw 'No C++ platform toolset found. Install the "Desktop development with C++" workload.' }
    }
    Write-Host "  toolset: $PlatformToolset"
    Invoke-MSBuild $NativeProj "-p:Configuration=$Configuration" '-p:Platform=x64' "-p:PlatformToolset=$PlatformToolset" "-p:OutDir=$outDir"

    Write-Step "Building managed projects ($Configuration)"
    # UI project references BetterExceptionWindow + BewUnsafeExceptionTester, so this builds all three.
    Invoke-MSBuild $UiProj "-p:Configuration=$Configuration" "-p:SolutionDir=$Root\\" "-p:OutDir=$outDir"

    Write-Step "Staging module -> $StageDir"
    if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
    Copy-Item (Join-Path $Root $ModuleName) $StageDir -Recurse
    $stageBin = Join-Path $StageDir 'bin\Win64_Shipping_Client'
    New-Item -ItemType Directory -Force $stageBin, (Join-Path $stageBin 'dnspy'), (Join-Path $StageDir 'Temp') | Out-Null
    Set-Content (Join-Path $stageBin 'dnspy\keep me.txt') '' -Encoding ascii
    Set-Content (Join-Path $StageDir 'Temp\keep me.txt') '' -Encoding ascii
    # Not needed by players: the crash-test DLL's symbols and Newtonsoft's IntelliSense docs (~1.6 MB together).
    $skip = 'BewNativeCodeCrashTest.pdb', 'Newtonsoft.Json.xml'
    Get-ChildItem $BinOut -File | Where-Object { $_.Extension -in '.dll', '.pdb', '.xml' -and $skip -notcontains $_.Name } |
        Copy-Item -Destination $stageBin

    foreach ($required in 'BetterExceptionWindow.dll', 'BetterExceptionWindowConfigUI.dll', 'BewUnsafeExceptionTester.dll', 'BewNativeCodeCrashTest.dll') {
        if (-not (Test-Path (Join-Path $stageBin $required))) { throw "Missing build output: $required" }
    }
    Write-Host "  version $(Get-ModuleVersion), commit $(Get-GitCommit)"
    Get-ChildItem $stageBin -File | ForEach-Object { Write-Host ("  {0,-40} {1,10:N0} bytes" -f $_.Name, $_.Length) }
}

function Assert-Staged {
    if (-not (Test-Path (Join-Path $StageDir 'bin\Win64_Shipping_Client\BetterExceptionWindow.dll'))) {
        throw "No staged module at $StageDir. Run '.\build.ps1 -Task Build' first."
    }
}

# ---------------------------------------------------------------------------
function Invoke-Install {
    Assert-Staged
    $dest = $Paths.ModuleInstallDir
    Write-Step "Installing -> $dest"
    if (Get-Process -Name 'Bannerlord*', 'TaleWorlds.MountAndBlade.Launcher*' -ErrorAction SilentlyContinue) {
        throw 'Bannerlord is running; close it first (the DLLs are locked).'
    }
    New-Item -ItemType Directory -Force $dest | Out-Null
    # Overwrite, but never delete: dnspy\ and Temp\ in the install dir hold runtime data.
    # config.json holds the user's settings (written by the MCM menu), so only copy it on a fresh install.
    $userConfig = Join-Path $dest 'config.json'
    $keepConfig = Test-Path -LiteralPath $userConfig
    Get-ChildItem $StageDir | Where-Object { -not ($keepConfig -and $_.Name -eq 'config.json') } |
        Copy-Item -Destination $dest -Recurse -Force
    if ($keepConfig) { Write-Host '  kept existing config.json (user settings)' }
    # Files that older versions shipped but the current build no longer produces.
    foreach ($obsolete in 'bin\Win64_Shipping_Client\DotNetZip.dll', 'bin\Win64_Shipping_Client\DotNetZip.pdb',
                          'bin\Win64_Shipping_Client\DotNetZip.xml', 'dnSpyManifest.json') {
        $f = Join-Path $dest $obsolete
        if (Test-Path -LiteralPath $f) { Remove-Item -LiteralPath $f -Force; Write-Host "  removed obsolete $obsolete" }
    }
    Write-Host '  done'
}

# ---------------------------------------------------------------------------
function Invoke-Publish {
    Assert-Staged
    # Never upload a locally installed dnSpy (tens of MB): only the placeholder may be in the staged dnspy folder.
    $stagedDnspy = Join-Path $StageDir 'bin\Win64_Shipping_Client\dnspy'
    $extra = @(Get-ChildItem $stagedDnspy -Recurse -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -ne 'keep me.txt' })
    if ($extra.Count -gt 0) { throw "Refusing to publish: $stagedDnspy contains $($extra.Count) file(s) besides 'keep me.txt'." }
    $uploader = Join-Path $Paths.BannerlordDir 'bin\Win64_Shipping_Client\TaleWorlds.MountAndBlade.SteamWorkshop.exe'
    if (-not (Test-Path -LiteralPath $uploader)) { throw "Workshop uploader not found: $uploader" }
    if (-not (Get-Process -Name 'steam' -ErrorAction SilentlyContinue)) { throw 'Steam is not running. Start Steam and log in as the item owner.' }

    if (-not $ChangeNotes) { $ChangeNotes = "$(Get-ModuleVersion) ($(Get-GitCommit))" }
    $itemId = $Paths.WorkshopItemId

    # Config format of TaleWorlds.MountAndBlade.SteamWorkshop.exe
    $xmlPath = Join-Path $BuildDir 'WorkshopUpdate.xml'
    $settings = New-Object System.Xml.XmlWriterSettings
    $settings.Indent = $true
    # The uploader reads its tasks from XmlDocument.FirstChild: an <?xml ...?> declaration would be that first child
    # and it would silently find zero tasks and upload nothing.
    $settings.OmitXmlDeclaration = $true
    $w = [System.Xml.XmlWriter]::Create($xmlPath, $settings)
    $w.WriteStartElement('Tasks')
    $w.WriteStartElement('GetItem')
    $w.WriteStartElement('ItemId'); $w.WriteAttributeString('Value', $itemId); $w.WriteEndElement()
    $w.WriteEndElement()
    $w.WriteStartElement('UpdateItem')
    $w.WriteStartElement('ModuleFolder'); $w.WriteAttributeString('Value', $StageDir); $w.WriteEndElement()
    $w.WriteStartElement('ChangeNotes'); $w.WriteAttributeString('Value', $ChangeNotes); $w.WriteEndElement()
    $w.WriteStartElement('Tags')
    foreach ($t in $Tags) { $w.WriteStartElement('Tag'); $w.WriteAttributeString('Value', $t); $w.WriteEndElement() }
    $w.WriteEndElement()
    $w.WriteEndElement()
    $w.WriteEndElement()
    $w.Close()

    Write-Step "Publishing to Steam Workshop item $itemId"
    Write-Host "  folder : $StageDir"
    Write-Host "  notes  : $ChangeNotes"
    Write-Host "  tags   : $($Tags -join ', ')"
    if (-not $Yes) {
        $answer = Read-Host "  Upload to https://steamcommunity.com/sharedfiles/filedetails/?id=$itemId ? [y/N]"
        if ($answer -notmatch '^(y|yes)$') { Write-Host '  cancelled'; return }
    }

    Push-Location (Split-Path $uploader)
    # The uploader writes informational lines to stderr; with ErrorActionPreference=Stop, PowerShell 5.1 would
    # turn the first one into a terminating error and abort the upload. Collect stderr as plain text instead.
    $prevPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $log = @(& $uploader $xmlPath 2>&1 | ForEach-Object { "$_" })
        $code = $LASTEXITCODE
    } finally { $ErrorActionPreference = $prevPreference; Pop-Location }
    $log | ForEach-Object { Write-Host "  | $_" }
    # The uploader always ends with Console.ReadKey(), which crashes without an interactive console (non-zero exit code)
    # AFTER the upload has finished, so judge the result by its log, not by the exit code.
    if (-not ($log -match 'Uploading done!') -or ($log -match 'Uploading item failed|timeout|not logged in|Could not initialize|Cloud is not enabled')) {
        throw "Workshop upload failed (exit $code), see the uploader output above."
    }
    Write-Host "  published: https://steamcommunity.com/sharedfiles/filedetails/?id=$itemId" -ForegroundColor Green
}

# ---------------------------------------------------------------------------
function Invoke-Package {
    Assert-Staged
    $version = Get-ModuleVersion
    $zip = Join-Path $BuildDir "$ModuleName-$version.zip"
    Write-Step "Packaging for Nexus Mods -> $zip"
    # Same layout as the game folder, so Vortex or "extract into the Bannerlord folder" both work.
    $root = Join-Path $BuildDir 'package'
    if (Test-Path $root) { Remove-Item $root -Recurse -Force }
    $dest = Join-Path $root "Modules\$ModuleName"
    New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
    Copy-Item $StageDir $dest -Recurse
    $extra = @(Get-ChildItem (Join-Path $dest 'bin\Win64_Shipping_Client\dnspy') -Recurse -Force | Where-Object { $_.Name -ne 'keep me.txt' })
    if ($extra.Count -gt 0) { throw "Refusing to package: the dnspy folder contains files besides 'keep me.txt'." }
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    # Not ZipFile.CreateFromDirectory: on .NET Framework it writes '\' separators, which the zip spec does not allow
    # and some extractors turn into file names containing backslashes.
    $archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $rootFull = (Resolve-Path $root).Path.TrimEnd('\') + '\'
        foreach ($file in Get-ChildItem $root -Recurse -File -Force) {
            $entryName = $file.FullName.Substring($rootFull.Length).Replace('\', '/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $entryName, [IO.Compression.CompressionLevel]::Optimal)
        }
    } finally { $archive.Dispose() }
    Remove-Item $root -Recurse -Force
    Write-Host ("  {0} ({1:N2} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
}
# ---------------------------------------------------------------------------
if ($Task -contains 'Build')   { Invoke-Build }
if ($Task -contains 'Install') { Invoke-Install }
if ($Task -contains 'Package') { Invoke-Package }
if ($Task -contains 'Publish') { Invoke-Publish }
Write-Host "`nAll done." -ForegroundColor Green

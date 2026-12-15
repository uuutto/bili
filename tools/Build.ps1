# Builds a self-contained Windows x64 folder. All caches stay in the checkout.
[CmdletBinding()]
param(
    [switch]$UiTest,
    [switch]$Online,
    [switch]$Archive,
    [ValidateLength(0,1500)][string]$ReleaseNotes = '',
    [string]$Destination
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$base = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path
if ($UiTest -and $Archive) { throw 'Test builds may not be archived for distribution.' }
if (!$Destination) { $Destination = Join-Path $base ('artifacts/' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff')) }
$directory = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $directory) { throw "Select a new output folder. The requested folder already exists at $directory" }
$dotnetExe = Join-Path $base '.build/dotnet/dotnet.exe'
if (!(Test-Path -LiteralPath $dotnetExe)) {
    $dotnetExe = (Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source
}
function Invoke-BiliDotnet {
    & $dotnetExe @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet command failed with exit code $LASTEXITCODE." }
}
$set = @{
    DOTNET_ROOT = (Split-Path -Parent $dotnetExe)
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
    DOTNET_CLI_HOME = (Join-Path $base '.build/dotnet-cli')
    DOTNET_NOLOGO = '1'
    NUGET_PACKAGES = (Join-Path $base '.build/packages')
    NUGET_HTTP_CACHE_PATH = (Join-Path $base '.build/nuget-http')
}
$previous = @{}
Push-Location -LiteralPath $base
try {
    foreach ($pair in $set.GetEnumerator()) {
        $previous[$pair.Key] = [Environment]::GetEnvironmentVariable($pair.Key,'Process')
        [Environment]::SetEnvironmentVariable($pair.Key,$pair.Value,'Process')
    }
    $version = ([xml](Get-Content -LiteralPath 'Directory.Build.props' -Raw)).Project.PropertyGroup.Version
    $dist = Join-Path $directory 'bili'
    Invoke-BiliDotnet restore bili.slnx '-p:Platform=x64' --locked-mode
    $testArgs = @('run','--project','tests/Bili.Tests','--no-restore','-c','Release','-p:Platform=x64')
    if ($Online) { $testArgs += @('--','--online') }
    Invoke-BiliDotnet @testArgs
    $testBuild = $UiTest.IsPresent.ToString().ToLowerInvariant()
    Invoke-BiliDotnet publish src/Bili.App -c Release -r win-x64 '-p:Platform=x64' '-p:RestoreLockedMode=true' --self-contained true "-p:UiTest=$testBuild" '-p:DebugSymbols=false' '-p:DebugType=None' -o $dist
    foreach ($piece in @('bili.exe','bili.dll','bili.pri','App.xbf','coreclr.dll','Microsoft.ui.xaml.dll','WebView2Loader.dll','Assets/Host/player.js','Assets/Player/controls.js','Assets/Morning.mp4','Assets/bili.ico')) {
        if (!(Test-Path -LiteralPath (Join-Path $dist $piece) -PathType Leaf)) { throw "Incomplete build, missing $piece" }
    }
    $notices = Join-Path $dist 'Licenses'
    [void](New-Item -ItemType Directory -Path $notices)
    Copy-Item -LiteralPath 'README.md','docs/THIRD-PARTY.md' -Destination $dist
    Get-ChildItem -LiteralPath 'docs/licenses' -Filter '*.txt' -File | Copy-Item -Destination $notices
    $runtime = (Get-Content -LiteralPath (Join-Path $dist 'bili.runtimeconfig.json') -Raw|ConvertFrom-Json).runtimeOptions.includedFrameworks[0].version
    $lockData = Get-Content -LiteralPath 'src/Bili.App/packages.lock.json' -Raw | ConvertFrom-Json
    $packages = $lockData.dependencies.PSObject.Properties | Where-Object Name -NotMatch '/' | Select-Object -First 1
    $ships = @('Microsoft.NETCore.App.Runtime.win-x64','Microsoft.WindowsAppSDK.WinUI','Microsoft.WindowsAppSDK.Runtime',
        'Microsoft.WindowsAppSDK.Base','Microsoft.WindowsAppSDK.Foundation','Microsoft.WindowsAppSDK.InteractiveExperiences','Microsoft.Web.WebView2')
    foreach ($id in $ships) {
        $number = if ($id -like 'Microsoft.NETCore*') { $runtime } else { $packages.Value.PSObject.Properties[$id].Value.resolved }
        $location = Join-Path $env:NUGET_PACKAGES ($id.ToLowerInvariant() + '/' + $number)
        $terms = @(Get-ChildItem -LiteralPath $location -File | Where-Object Name -Match '^(LICENSE|NOTICE|THIRD-PARTY-NOTICES)\.TXT$')
        if (!$terms.Count) { throw "No license found for $id $number" }
        foreach ($f in $terms) {
            Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $notices ($id + '-' + $f.Name))
        }
    }
    if ($Archive) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = Join-Path $directory "bili-$version-win-x64.zip"
        [IO.Compression.ZipFile]::CreateFromDirectory($dist,$zip,[IO.Compression.CompressionLevel]::Optimal,$true)
        $digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        [IO.File]::WriteAllText("$zip.sha256",$digest + '  ' + [IO.Path]::GetFileName($zip) + [Environment]::NewLine,[Text.Encoding]::ASCII)
        $manifest = [ordered]@{ Version = [string]$version; Sha256 = $digest; Notes = $ReleaseNotes } | ConvertTo-Json
        [IO.File]::WriteAllText((Join-Path $directory 'release.json'),$manifest,[Text.UTF8Encoding]::new($false))
        Write-Output "Archive $zip"
    }
    Write-Output ("Executable " + (Join-Path $dist 'bili.exe'))
}
finally {
    foreach ($pair in $previous.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($pair.Key,$pair.Value,'Process')
    }
    Pop-Location
}

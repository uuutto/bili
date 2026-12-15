[CmdletBinding()]
param([Parameter(Mandatory)][string]$Archive)
$ErrorActionPreference='Stop'
$base=Split-Path -Parent $PSScriptRoot
$zip=(Resolve-Path -LiteralPath $Archive).Path
$sha=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
$expected=((Get-Content -LiteralPath "$zip.sha256" -Encoding ASCII -Raw).Trim() -split '\s+')[0]
if ($sha -ne $expected) { throw 'Archive SHA-256 does not match.' }
$manifest=Join-Path (Split-Path -LiteralPath $zip) 'release.json'
if (Test-Path -LiteralPath $manifest) {
    $info=Get-Content -LiteralPath $manifest -Encoding UTF8 -Raw | ConvertFrom-Json
    if ($info.Sha256 -ne $sha -or $info.Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$' -or
        $info.Notes -isnot [string] -or $info.Notes.Length -gt 1500 -or
        [IO.Path]::GetFileName($zip) -cne "bili-$($info.Version)-win-x64.zip") { throw 'Update manifest mismatch.' }
    Write-Output "Verified update manifest $($info.Version)"
}
$original=Join-Path (Split-Path -LiteralPath $zip) 'bili'
$folder=Join-Path $base ('.build/checks/unpacked-' + [guid]::NewGuid().ToString('N'))
$unpack=Join-Path $folder ('bili ' + [char]0x89C6 + [char]0x9891 + ' app')
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($zip,$unpack)
$destination=Join-Path $unpack 'bili'
$files=@(Get-ChildItem -LiteralPath $destination -Recurse -File -Force)
if ($files.Count -ne @(Get-ChildItem -LiteralPath $original -Recurse -File -Force).Count) { throw 'Unexpected file count.' }
foreach ($file in $files) {
    $relative=$file.FullName.Substring($destination.Length+1)
    $reference=Join-Path $original $relative
    if ($relative -match '(^Data[\\/]|\.db$|\.pdb$|\.log$|\.part$|^portable\.flag$)') { throw "Unwanted release file $relative" }
    if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $reference).Hash) {
        throw "File check failed $relative"
    }
}
$binary = [IO.File]::ReadAllBytes((Join-Path $destination 'bili.dll'))
$ascii = [Text.Encoding]::ASCII.GetString($binary)
$strings = [Text.Encoding]::Unicode.GetString($binary) + [Text.Encoding]::Unicode.GetString($binary,1,$binary.Length-1)
foreach ($marker in 'BILI_QA','BILI_TEST_CASE','BILI_HD_BENCHMARK','MeasureNativePlayback','BILI_RESTART_STEP','FinishForTest','TriggerReturnForTest','bili_ui_test','test-session.invalid','AccountIntegrationTest','PassportTest','RestartAccountTest','WindowChecks','CheckScanSurface','PrintWindow','login-scan__qrcode',
    'CoverMemoryChecks','MaintenanceChecks','CustomLayoutChecks','FavoritesChecks','ChapterChecks','LaterAutoChecks','LaterRailChecks','MiniSizeChecks','CacheLibraryChecks','FilterChecks','ResumeChecks','VersionChecks','FixtureStart','ReopenChecks','ReplacementChecks','DialogEndChecks','WarmChecks','SpeedChecks','ActionChecks','ControllerForTest','PreparedView','StandbySnapshot','__testGeneration','BarChecks','WakeChecks','SampleCursor','QueueChecks','UsingOfflinePlayer','ModeChecks','FixtureVideo',
    'LibraryFixture','AttachLibraryFixture','PointerChecks','__testMove','TestPlaybackPage','PlayerChecks','StartupChecks','TimelineIn','DoublePicture','FirstPaintChecks','ObserveStartup','InsidePlayerWindow','PointerTest','ProbePlayer','SectionChecks','RankTestProcesses','SocialChecks','Input.dispatchMouseEvent','SimulatePlayerStall','StationChecks','CloudChecks','StalledPlayerCheck','ChannelChecks','__qualityLog','__qualityTimes','__testLater') {
    if ($ascii.Contains($marker) -or $strings.Contains($marker)) { throw "Test code found in release ($marker)." }
}
Write-Output ("Verified {0} extracted files and archive SHA-256 {1}" -f $files.Count,$sha)
[IO.File]::WriteAllText((Join-Path $destination 'portable.flag'),'')
& (Join-Path $PSScriptRoot 'Test-Desktop.ps1') -Binary (Join-Path $destination 'bili.exe') -Scenario 'release' -Results (Join-Path $folder 'run')

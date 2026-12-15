[CmdletBinding()]
param([Parameter(Mandatory)][string]$Binary,
    [ValidateSet('smoke','pages','matrix','local','web','integrated','live','vod','bench','bench-eco','release','stability','endurance','lists','playback','library','passport','account','restart','loginclose','channels','station','cloud','sound','stall','pointer','mouse-live','startup','startup-warm','native-hd','discussion','discussion-online','native-social','native-online','native-handoff','web-online','native-fallback','opening-sample','cold-open','warm-open','press-open','timeline','full-video','full-live','full-local','full-sample','timeline-sample','state-bridge','quality-memory','continuity','queue','cover-memory','maintenance','layout-custom','favorites','chapter','later-auto','watch-list','mini-size','cache-library','filters','watch-resume','autonext','hotkeys','actions','action-site','barlayout','fastfeed','append','budget','adaptive','precheck','smart','thumb','thumb-budget','shot','warm','bar','wake-sample','wake-video','wake-live','gestures','modes','reopen','during-dialog','focus-loss','positions','replay','guard','replace','live-mode','firstpaint','firstpaint-sample','sections','social')]
    [string]$Scenario='smoke',[string]$Results = '')
$ErrorActionPreference = 'Stop'
$base = Split-Path -Parent $PSScriptRoot
if (!$Results) { $Results=Join-Path $base ('.build/checks/' + $Scenario + '-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff')) }
if (Test-Path -LiteralPath $Results) { throw 'Choose a new directory for test output.' }
$work = (New-Item -ItemType Directory -Path $Results).FullName
$hostExe = Join-Path $work 'Isolate.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
& $compiler /nologo /target:winexe /platform:x64 /codepage:65001 /optimize+ /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$hostExe" (Join-Path $base 'tests/DesktopProbe/Isolate.cs')
if ($LASTEXITCODE -ne 0) { throw 'Desktop test harness build failed.' }
$exe=(Resolve-Path -LiteralPath $Binary).Path
if ([IO.Path]::GetFileName($exe) -ne 'bili.exe') { throw 'Select a project build of bili.exe.' }
if ($Scenario -eq 'release') {
    $package=Split-Path -LiteralPath $exe
    if (!(Test-Path -LiteralPath (Join-Path $package 'portable.flag')) -or (Test-Path -LiteralPath (Join-Path $package 'Data'))) {
        throw 'Use an isolated new test copy containing portable.flag and no Data folder.'
    }
} else {
    $dll = [IO.File]::ReadAllBytes((Join-Path (Split-Path -LiteralPath $exe) 'bili.dll'))
    $strings = [Text.Encoding]::Unicode.GetString($dll) + [Text.Encoding]::Unicode.GetString($dll,1,$dll.Length-1)
    if (!$strings.Contains('BILI_QA') -or !$strings.Contains('BILI_TEST_CASE')) { throw 'This test needs a dedicated -UiTest build.' }
}
Write-Output $work
if ($Scenario -eq 'native-hd') {
    # Explicit HD test only. An existing WebView2 profile must be opened on
    # its own desktop. Use a non-activating offscreen QA window and separate DB.
    $priorQA=$env:BILI_QA
    $priorTest=$env:BILI_TEST_CASE
    try {
        $env:BILI_QA=$work
        $env:BILI_TEST_CASE=$Scenario
        $proc=Start-Process -FilePath $exe -WorkingDirectory $work -PassThru -WindowStyle Hidden
    } finally {
        $env:BILI_QA=$priorQA
        $env:BILI_TEST_CASE=$priorTest
    }
} else {
    $proc=Start-Process -FilePath $hostExe -ArgumentList ('"' + $exe + '" ' + $Scenario) -WorkingDirectory $work -PassThru -WindowStyle Hidden
}
if (!$proc.WaitForExit(368000)) { throw 'The desktop test did not complete.' }
Get-ChildItem -LiteralPath $work -Filter '*.log' | ForEach-Object {Get-Content -LiteralPath $_.FullName -Encoding UTF8 -Tail 24}
if ($proc.ExitCode -ne 0) {throw "Desktop integration test exited $($proc.ExitCode)"}
if (Test-Path -LiteralPath (Join-Path $work 'error.log')) {throw 'Desktop test logged an application error.'}
if (!(Test-Path -LiteralPath (Join-Path $work 'passed'))) {throw 'Desktop test did not finish.'}
if ($Scenario -eq 'loginclose') {
    if (Test-Path -LiteralPath (Join-Path $work 'Data/WebAccounts/session')) {throw 'Application shutdown left a pending sign-in.'}
    [IO.File]::AppendAllText((Join-Path $work 'result.log'), "PASS clean process exit with an open sign-in window and no remaining profile marker" + [Environment]::NewLine)
}

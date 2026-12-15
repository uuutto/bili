# Build a per-user MSI from the already verified, self-contained release.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Release,[string]$Wix='wix')
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $Release).Path
$dist=Join-Path $root 'bili'
$v=([xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot '../Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if((Get-Item -LiteralPath "$dist/bili.exe").VersionInfo.ProductVersion -ne $v){throw 'Version mismatch'}
$output=Join-Path $root "bili-$v-win-x64.msi"
if(Test-Path -LiteralPath $output){throw 'Select a fresh release folder.'}
$work=New-Item -ItemType Directory -Path (Join-Path $root ('installer-'+[guid]::NewGuid().ToString('N')))
$xml=New-Object Text.StringBuilder
$sha=[Security.Cryptography.SHA256]::Create()
function Get-BiliId([string]$relative){
    $hash=$sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($relative.ToLowerInvariant()))
    return [BitConverter]::ToString($hash,0,16).Replace('-','')
}
function Write-BiliTree([string]$dir,[string]$id){
    $entries=@(Get-ChildItem -LiteralPath $dir -Force | Sort-Object Name)
    foreach($entry in $entries){
        if(($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $entry.Name -match '^(Data|portable\.flag|.*\.(db|log|pdb|part))$'){throw 'Non-release entry'}
        $relative=$entry.FullName.Substring($dist.Length+1)
        $uid=Get-BiliId $relative
        $name=[Security.SecurityElement]::Escape($entry.Name)
        if($entry.PSIsContainer){
            [void]$xml.AppendLine("<Directory Id='D$uid' Name='$name'>")
            Write-BiliTree $entry.FullName "D$uid"
            [void]$xml.AppendLine('</Directory>')
        } else {
            $source=[Security.SecurityElement]::Escape($relative)
            $guid=([guid]::ParseExact($uid,'N')).ToString('B')
            [void]$xml.AppendLine("<Component Id='C$uid' Guid='$guid'><File Id='F$uid' Source='$source' Name='$name'/>")
            [void]$xml.AppendLine("<RegistryValue Root='HKCU' Key='Software\uuutto\bili\Components' Name='$uid' Type='integer' Value='1' KeyPath='yes'/>")
            if($relative -eq 'bili.exe'){
                [void]$xml.AppendLine("<Shortcut Id='StartBili' Name='bili' Directory='ProgramMenuFolder' Target='[INSTALLDIR]bili.exe' WorkingDirectory='INSTALLDIR'/>")
            }
            [void]$xml.AppendLine('</Component>')
        }
    }
    [void]$xml.AppendLine("<Component Id='Cleanup$id' Guid='$(Get-BiliGuid $id)'><RemoveFolder Id='Remove$id' On='uninstall'/><RegistryValue Root='HKCU' Key='Software\uuutto\bili\Components' Name='$id' Type='integer' Value='1' KeyPath='yes'/></Component>")
}
function Get-BiliGuid([string]$id){return ([guid]::ParseExact((Get-BiliId "dir/$id"),'N')).ToString('B')}
[void]$xml.AppendLine(@"
<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">
<Package Name="bili" Manufacturer="uuutto" Version="$v" UpgradeCode="75FCB967-58F6-4FC4-9595-D93F75D43C2F" Scope="perUser" InstallerVersion="500">
<MajorUpgrade DowngradeErrorMessage="Uninstall the newer version of bili before installing an older version."/>
<MediaTemplate EmbedCab="yes" CompressionLevel="medium"/>
<StandardDirectory Id="ProgramMenuFolder"/>
<StandardDirectory Id="LocalAppDataFolder"><Directory Id="UserPrograms" Name="Programs"><Directory Id="INSTALLDIR" Name="bili">
"@)
Write-BiliTree $dist 'INSTALLDIR'
[void]$xml.AppendLine('</Directory></Directory></StandardDirectory><Feature Id="Product" Title="bili" Level="1"><ComponentGroupRef Id="AppFiles"/></Feature></Package><Fragment><ComponentGroup Id="AppFiles">')
foreach($match in [regex]::Matches($xml.ToString(),"<Component Id='([^']+)'")){
    [void]$xml.AppendLine("<ComponentRef Id='$($match.Groups[1].Value)'/>")
}
[void]$xml.AppendLine('</ComponentGroup></Fragment></Wix>')
$inputFile=Join-Path $work.FullName 'Product.wxs'
[IO.File]::WriteAllText($inputFile,$xml.ToString())
& $Wix build $inputFile -arch x64 -bindpath $dist -intermediateFolder $work.FullName -pdbtype none -o $output
if($LASTEXITCODE -ne 0){throw 'Installer build failed.'}
$digest=(Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$output.sha256",$digest+'  '+[IO.Path]::GetFileName($output)+[Environment]::NewLine,[Text.Encoding]::ASCII)
Write-Output $output

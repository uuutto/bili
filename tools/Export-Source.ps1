# A source-only archive, with no builds, NuGet caches, test profiles or user data.
[CmdletBinding()]
param([string]$Destination)
$ErrorActionPreference = 'Stop'
$base = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path
$version = ([xml](Get-Content -LiteralPath (Join-Path $base 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if (!$Destination) { $Destination = Join-Path $base "artifacts/bili-$version-source.zip" }
$archive = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $archive) { throw "Choose a new destination. File already exists at $archive" }
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($archive))
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$files = @('.gitignore','.editorconfig','README.md','Directory.Build.props','global.json','bili.slnx') | ForEach-Object {
    Get-Item -LiteralPath (Join-Path $base $_) -Force
}
foreach ($dir in @('src','tests','tools','docs')) {
    $files += @(Get-ChildItem -LiteralPath (Join-Path $base $dir) -Recurse -Force -File | Where-Object {
        $_.FullName -notmatch '[\\/](bin|obj|node_modules|\.vs|\.git)[\\/]' -and
        $_.Name -match '\.(cs|csproj|xaml|manifest|json|ico|html|js|css|cjs|txt|ps1|md|csv)$|^Morning\.(mp4|jpg)$'
    })
}
$zip=[IO.Compression.ZipFile]::Open($archive,[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($f in ($files | Sort-Object FullName)) {
        $entry='bili/'+$f.FullName.Substring($base.Length+1).Replace('\','/')
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$f.FullName,$entry,[IO.Compression.CompressionLevel]::Optimal)
    }
}
finally { $zip.Dispose() }
$hash=(Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$archive.sha256",$hash+'  '+[IO.Path]::GetFileName($archive)+[Environment]::NewLine,[Text.Encoding]::ASCII)
Write-Output ("Archived {0} source files in {1}" -f $files.Count,$archive)

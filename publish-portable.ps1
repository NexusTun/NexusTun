param([string]$Tag, [switch]$PortableOnly, [string]$OutputRoot = (Join-Path $PSScriptRoot 'Release'))
$ErrorActionPreference = 'Stop'
$dotnet = if (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe") { "$env:USERPROFILE\.dotnet\dotnet.exe" } else { 'dotnet' }
$proj = Join-Path $PSScriptRoot 'src\NexusTun.Desktop\NexusTun.Desktop.csproj'
$projectVersion = ([xml](Get-Content -Raw -LiteralPath $proj)).SelectSingleNode('//Version').InnerText
if (!$Tag) { $Tag = "v$projectVersion" }
if ($Tag -cne "v$projectVersion" -or $Tag -notmatch '^v\d+\.\d+\.\d+$') { throw 'Release tag must match the project version.' }

$outDir = Join-Path $OutputRoot 'NexusTun-Portable'
$updatePath = Join-Path $OutputRoot "NexusTun-$Tag-AutoUpdater-Only-win-x64.zip"
$zipPath = Join-Path $OutputRoot "NexusTun-$Tag-Portable-win-x64.zip"
if (Test-Path -LiteralPath $outDir) {
    $old = Get-Item -LiteralPath $outDir
    if ($old.LinkType -or (Get-ChildItem -LiteralPath $outDir -Force | Where-Object { $_.Name -notin @('bin','NexusTun.exe','LICENSE.txt') })) {
        throw 'Unexpected files or runtime data in the output directory. Choose a clean -OutputRoot.'
    }
    # Keep any existing output intact, including custom files under bin.
    Rename-Item -LiteralPath $outDir -NewName ("NexusTun-previous-" + [guid]::NewGuid().ToString('N'))
}
New-Item -ItemType Directory -Path $outDir -Force | Out-Null
& $dotnet publish $proj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugSymbols=false -p:DebugType=None -o $outDir --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$exe = Join-Path $outDir 'NexusTun.exe'
$license = Join-Path $outDir 'LICENSE.txt'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $license
Get-ChildItem -LiteralPath $outDir -Filter '*.pdb' -Recurse -File | Remove-Item -Force
$version = (Get-Item -LiteralPath $exe).VersionInfo
if ("v$($version.FileMajorPart).$($version.FileMinorPart).$($version.FileBuildPart)" -cne $Tag) { throw 'Executable version mismatch.' }

[string[]]$names = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'src\NexusTun.Core\RequiredBin.txt')
[Array]::Sort($names, [StringComparer]::Ordinal)
$manifest = ''
$bin = Join-Path $outDir 'bin'
if (@(Get-ChildItem -LiteralPath $bin -Recurse -File).Count -ne $names.Count) { throw 'Update RequiredBin.txt before publishing.' }
foreach ($req in $names) {
    $full = Join-Path $outDir $req
    if ((Get-Item -LiteralPath $full).Length -le 0) { throw "Invalid portable asset $req" }
    $manifest += "$req $((Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash)`n"
}
$sha = [Security.Cryptography.SHA256]::Create()
try { $revision = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($manifest))).Replace('-', '') }
finally { $sha.Dispose() }

$packages = @($zipPath)
Compress-Archive -LiteralPath @($exe, $license, $bin) -DestinationPath $zipPath -CompressionLevel Optimal -Force
if (!$PortableOnly) {
    Compress-Archive -LiteralPath @($exe, $license) -DestinationPath $updatePath -CompressionLevel Optimal -Force
    $packages += $updatePath
} elseif (Test-Path -LiteralPath $updatePath) { Remove-Item -LiteralPath $updatePath -Force }

$notes = @("NexusTun-Bin-v1: $revision")
foreach ($package in $packages) {
    $notes += ("{0}  {1}" -f (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash, (Split-Path $package -Leaf))
}
$notes | Set-Content -LiteralPath (Join-Path $OutputRoot 'release-checksums.txt') -Encoding ascii
Write-Output "Include these lines in the GitHub release body for $Tag to enable small updates"
Write-Output $notes

$ErrorActionPreference = "Stop"
$dotnet = if (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe") { "$env:USERPROFILE\.dotnet\dotnet.exe" } else { "dotnet" }
$proj = Join-Path $PSScriptRoot "src\NexusTun.Desktop\NexusTun.Desktop.csproj"
$outDir = Join-Path $PSScriptRoot "Release\NexusTun-Portable"
$zipPath = Join-Path $PSScriptRoot "Release\NexusTun-Portable-win-x64.zip"

if (Test-Path $outDir) { Remove-Item $outDir -Recurse -Force }
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

& $dotnet publish $proj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugSymbols=false `
    -p:DebugType=None `
    -o $outDir --nologo

if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Include GPL-3.0 LICENSE for upstream v2rayN compliance
$licenseSrc = Join-Path $PSScriptRoot "LICENSE"
if (Test-Path $licenseSrc) { Copy-Item $licenseSrc (Join-Path $outDir "LICENSE.txt") -Force }

# Remove any dev/pdb files if present
Get-ChildItem -Path $outDir -Filter "*.pdb" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

# Verify all required portable core binaries exist on disk outside single-file bundle
foreach ($req in @("bin\xray\xray.exe", "bin\xray\wintun.dll", "bin\xray\geoip.dat", "bin\xray\geosite.dat", "bin\sing_box\sing-box.exe", "bin\sing_box\wintun.dll", "bin\srss\geoip-private.srs", "bin\srss\geoip-ir.srs", "bin\srss\geosite-ir.srs", "bin\geoip.dat", "bin\geosite.dat")) {
    $full = Join-Path $outDir $req
    if (!(Test-Path $full)) { throw "Missing required portable asset: $req" }
}

# Package portable archive for release distribution
Compress-Archive -Path "$outDir\*" -DestinationPath $zipPath -CompressionLevel Optimal
$sizeMb = [Math]::Round((Get-Item $zipPath).Length / 1MB, 2)
Write-Output "PORTABLE_READY | Folder=$outDir | Zip=$zipPath ($sizeMb MB)"

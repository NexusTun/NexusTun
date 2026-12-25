$ErrorActionPreference = "Stop"

$assetsRoot = Join-Path $PSScriptRoot "..\src\NexusTun.Desktop\bin_assets"
$xrayDir    = Join-Path $assetsRoot "xray"
$sbDir      = Join-Path $assetsRoot "sing_box"
$srssDir    = Join-Path $assetsRoot "srss"
$tmpDir     = Join-Path $env:TEMP ("nexustun-assets-" + [Guid]::NewGuid().ToString("N"))

New-Item -ItemType Directory -Force -Path $xrayDir, $sbDir, $srssDir, $tmpDir | Out-Null

function Download-File($url, $dest) {
    Write-Host "Downloading $url ..."
    Invoke-WebRequest -Uri $url -OutFile $dest -UseBasicParsing
}

try {
    # 1. Xray-core (Windows x64)
    $xrayRelease = Invoke-RestMethod "https://api.github.com/repos/XTLS/Xray-core/releases/latest" -Headers @{"User-Agent"="NexusTun"}
    $xrayAsset = $xrayRelease.assets | Where-Object { $_.name -eq "Xray-windows-64.zip" } | Select-Object -First 1
    $xrayZip = Join-Path $tmpDir "xray.zip"
    Download-File $xrayAsset.browser_download_url $xrayZip
    Expand-Archive -Path $xrayZip -DestinationPath (Join-Path $tmpDir "xray") -Force
    Copy-Item (Join-Path $tmpDir "xray\xray.exe") (Join-Path $xrayDir "xray.exe") -Force

    # 2. sing-box (Windows amd64)
    $sbRelease = Invoke-RestMethod "https://api.github.com/repos/SagerNet/sing-box/releases/latest" -Headers @{"User-Agent"="NexusTun"}
    $sbAsset = $sbRelease.assets | Where-Object { $_.name -match "windows-amd64\.zip$" } | Select-Object -First 1
    $sbZip = Join-Path $tmpDir "sing-box.zip"
    Download-File $sbAsset.browser_download_url $sbZip
    Expand-Archive -Path $sbZip -DestinationPath (Join-Path $tmpDir "sb") -Force
    $sbExe = Get-ChildItem -Path (Join-Path $tmpDir "sb") -Recurse -Filter "sing-box.exe" | Select-Object -First 1
    Copy-Item $sbExe.FullName (Join-Path $sbDir "sing-box.exe") -Force

    # 3. Wintun driver (amd64)
    $wintunZip = Join-Path $tmpDir "wintun.zip"
    Download-File "https://www.wintun.net/builds/wintun-0.14.1.zip" $wintunZip
    Expand-Archive -Path $wintunZip -DestinationPath (Join-Path $tmpDir "wintun") -Force
    $wintunDll = Join-Path $tmpDir "wintun\wintun\bin\amd64\wintun.dll"
    Copy-Item $wintunDll (Join-Path $xrayDir "wintun.dll") -Force
    Copy-Item $wintunDll (Join-Path $sbDir "wintun.dll") -Force

    # 4. GeoIP & GeoSite (Iran-friendly ruleset)
    Download-File "https://github.com/chocolate4u/Iran-v2ray-rules/releases/latest/download/geoip.dat" (Join-Path $assetsRoot "geoip.dat")
    Download-File "https://github.com/chocolate4u/Iran-v2ray-rules/releases/latest/download/geosite.dat" (Join-Path $assetsRoot "geosite.dat")
    Copy-Item (Join-Path $assetsRoot "geoip.dat") (Join-Path $xrayDir "geoip.dat") -Force
    Copy-Item (Join-Path $assetsRoot "geosite.dat") (Join-Path $xrayDir "geosite.dat") -Force

    # 5. sing-box SRS rule sets
    $srsBase = "https://raw.githubusercontent.com/SagerNet/sing-geoip/rule-set"
    $srsSiteBase = "https://raw.githubusercontent.com/SagerNet/sing-geosite/rule-set"
    foreach ($name in @("geoip-ir.srs","geoip-private.srs","geoip-cn.srs","geoip-google.srs","geoip-telegram.srs","geoip-twitter.srs","geoip-facebook.srs","geoip-netflix.srs","geoip-fastly.srs")) {
        Download-File "$srsBase/$name" (Join-Path $srssDir $name)
    }
    foreach ($name in @("geosite-ir.srs","geosite-private.srs","geosite-cn.srs","geosite-google.srs","geosite-gfw.srs","geosite-greatfire.srs","geosite-geolocation-cn.srs","geosite-category-ads-all.srs")) {
        Download-File "$srsSiteBase/$name" (Join-Path $srssDir $name)
    }

    Write-Host "Assets fetched successfully into $assetsRoot"
}
finally {
    Remove-Item -Path $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
}

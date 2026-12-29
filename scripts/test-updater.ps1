$ErrorActionPreference = 'Stop'
$env:DOTNET_ROOT = Join-Path $env:USERPROFILE '.dotnet'
$dotnet = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = 'dotnet' }
$dir = Join-Path $PSScriptRoot '..\src\NexusTun.Updater.Tests'
foreach ($version in @('0.4.1','0.5.0')) {
    & $dotnet publish "$dir\NexusTun.Updater.Tests.csproj" -c Release -r win-x64 --self-contained true "-p:Version=$version" -o "$dir\bin\fixture-$version" -v:q
    if ($LASTEXITCODE -ne 0) { throw 'Fixture build failed.' }
}
& "$dir\bin\fixture-0.4.1\NexusTun.exe" suite "$dir\bin\fixture-0.5.0\NexusTun.exe"
if ($LASTEXITCODE -ne 0) { throw 'Updater integration test failed.' }

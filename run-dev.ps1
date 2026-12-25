$dotnet = if (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe") { "$env:USERPROFILE\.dotnet\dotnet.exe" } else { "dotnet" }
$exe = Join-Path $PSScriptRoot "src\NexusTun.Desktop\bin\Debug\net10.0-windows10.0.19041.0\NexusTun.exe"
if (!(Test-Path $exe)) {
    & $dotnet build (Join-Path $PSScriptRoot "src\NexusTun.sln") -c Debug
}
Start-Process -FilePath $exe

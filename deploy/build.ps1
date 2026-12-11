# Builds Autsheet for every supported AutoCAD and copies the DLLs to dist\:
#   dist\2021-2024\Autsheet.dll   (AutoCAD 2021-2024, .NET Framework 4.8)
#   dist\2025-2026\Autsheet.dll   (AutoCAD 2025-2026, .NET 8)
#   powershell -ExecutionPolicy Bypass -File deploy\build.ps1

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dotnet = 'C:\Program Files\dotnet\dotnet.exe'

& $dotnet build (Join-Path $root 'src\Autsheet') -c Release -nologo -v minimal -m:1 -p:UseSharedCompilation=false
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

$targets = @{ '2021-2024' = 'net48'; '2025-2026' = 'net8.0-windows' }
foreach ($name in $targets.Keys) {
    $out = Join-Path $root "dist\$name"
    New-Item -ItemType Directory -Force $out | Out-Null
    Copy-Item (Join-Path $root "src\Autsheet\bin\Release\$($targets[$name])\Autsheet.dll") $out -Force
    Copy-Item (Join-Path $root "template\OPC67-A3.dwg") (Join-Path $out 'OPC67-A3.dwt') -Force
    Copy-Item (Join-Path $root "template\CP009-archive.dwg") $out -Force
}
Write-Host "Built: dist\2021-2024 and dist\2025-2026."

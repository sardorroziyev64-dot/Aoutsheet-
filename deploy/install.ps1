# Installs (or updates) Autsheet as an AutoCAD auto-load bundle for the current Windows user.
# One bundle serves AutoCAD 2021-2026: AutoCAD loads the DLL that matches its version.
# Each release gets its own directory so an open AutoCAD session can finish on its loaded version.
#   powershell -ExecutionPolicy Bypass -File deploy\install.ps1
# To uninstall, delete %APPDATA%\Autodesk\ApplicationPlugins\Autsheet.bundle.

$ErrorActionPreference = 'Stop'
$root   = Split-Path -Parent $PSScriptRoot
$bundle = Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\Autsheet.bundle'
$builds = '2021-2024', '2025-2026'
$manifest = Join-Path $PSScriptRoot 'Autsheet.bundle\PackageContents.xml'
$version = ([xml](Get-Content -Raw -LiteralPath $manifest)).ApplicationPackage.AppVersion
$payload = 'Autsheet.dll', 'OPC67-A3.dwt', 'CP009-archive.dwg'

foreach ($b in $builds) {
    foreach ($file in $payload) {
        if (-not (Test-Path -LiteralPath (Join-Path $root "dist\$b\$file"))) { throw "Build first: dist\$b\$file is missing." }
    }
}

foreach ($b in $builds) {
    $dest = New-Item -ItemType Directory -Force (Join-Path $bundle "Contents\$version\$b")
    foreach ($file in $payload) {
        $sourceFile = Join-Path $root "dist\$b\$file"
        $installedFile = Join-Path $dest.FullName $file
        if ((Test-Path -LiteralPath $installedFile) -and
            (Get-FileHash -LiteralPath $installedFile).Hash -eq (Get-FileHash -LiteralPath $sourceFile).Hash) { continue }
        Copy-Item -LiteralPath $sourceFile -Destination $installedFile -Force
    }
}
Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $bundle -Force
$tempManifest = Join-Path $bundle ([guid]::NewGuid().ToString() + '.tmp')
$activeManifest = Join-Path $bundle 'PackageContents.xml'
Copy-Item -LiteralPath $manifest -Destination $tempManifest
if ([IO.File]::Exists($activeManifest)) { [IO.File]::Replace($tempManifest, $activeManifest, $tempManifest + '.previous') }
else { [IO.File]::Move($tempManifest, $activeManifest) }
if ([IO.File]::Exists($tempManifest + '.previous')) { [IO.File]::Delete($tempManifest + '.previous') }
Write-Host "Autsheet installed to $bundle (AutoCAD 2021-2026). It loads the next time AutoCAD starts."

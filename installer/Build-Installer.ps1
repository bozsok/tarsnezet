$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$csproj = Join-Path $root 'src\Tarsnezet.Preview\Tarsnezet.Preview.csproj'
$buildDir = Join-Path $root 'src\Tarsnezet.Preview\bin\Release\net481'
$issFile = Join-Path $PSScriptRoot 'Tarsnezet.iss'

# Verziószám kiolvasása a .csproj fájlból
[xml]$projectXml = Get-Content $csproj -Encoding UTF8
$version = ($projectXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1).Trim()
if (-not $version) { throw 'Nem található a <Version> elem a .csproj fájlban.' }

Write-Host "1/3 Projekt fordítása (v$version)..." -ForegroundColor Cyan
dotnet build $csproj -c Release
if ($LASTEXITCODE -ne 0) { throw 'A projekt fordítása sikertelen.' }

$gstreamerDll = Join-Path $buildDir 'gstreamer\bin\gstreamer-1.0-0.dll'
if (-not (Test-Path $gstreamerDll)) {
    throw "Hiányzik a GStreamer futtatókörnyezet innen: $buildDir\gstreamer"
}

Write-Host "2/3 Inno Setup keresése..." -ForegroundColor Cyan
$candidates = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
)
$iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    throw 'Az Inno Setup 6 (ISCC.exe) nem található. Telepítés: winget install JRSoftware.InnoSetup'
}

Write-Host "3/3 Telepítő fordítása..." -ForegroundColor Cyan
& $iscc "/DAppVersion=$version" $issFile
if ($LASTEXITCODE -ne 0) { throw 'Az Inno Setup fordítás sikertelen.' }

$output = Join-Path $root "artifacts\Tarsnezet-Telepito-$version-x64.exe"
$hash = (Get-FileHash -Path $output -Algorithm SHA256).Hash.ToLowerInvariant()
$manifestPath = Join-Path $root 'artifacts\latest.json'
$manifest = @{
    version = $version
    file = [System.IO.Path]::GetFileName($output)
    sha256 = $hash
} | ConvertTo-Json
[System.IO.File]::WriteAllText($manifestPath, $manifest, [System.Text.UTF8Encoding]::new($false))

Write-Host "Kész: $output" -ForegroundColor Green
Write-Host "Frissítési jegyzék: $manifestPath" -ForegroundColor Green

# Publica ClamAV Sentinel (autocontenido, win-x64) y compila el instalador en dist\.
# Uso: pwsh -NoProfile scripts/build-installer.ps1 [-Iscc <ruta a ISCC.exe>]
# Inno Setup 6: winget install JRSoftware.InnoSetup
param([string]$Iscc)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Iscc) {
    $Iscc = @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Iscc -or -not (Test-Path $Iscc)) { throw "No se encontró ISCC.exe (Inno Setup 6). Pásalo con -Iscc." }

$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$csproj = Join-Path $root 'src\ClamAVSentinel.App\ClamAVSentinel.App.csproj'
$out = Join-Path $root 'publish\win-x64'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

# ClamAV portátil oficial (verificado por SHA-256) que el instalador copia a {app}\clamav.
& (Join-Path $PSScriptRoot 'fetch-clamav.ps1')

dotnet publish $csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o $out
if ($LASTEXITCODE) { throw "dotnet publish falló" }

& $Iscc "/DAppVersion=$version" "/DSourceDir=$out" (Join-Path $root 'installer\ClamAVSentinel.iss')
if ($LASTEXITCODE) { throw "ISCC falló" }
Get-ChildItem (Join-Path $root 'dist') -Filter "ClamAVSentinel-$version-*.exe"

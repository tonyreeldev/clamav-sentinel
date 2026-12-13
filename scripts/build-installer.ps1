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

# Se compila en una carpeta temporal: en dist\ el antivirus suele bloquear el .exe mientras ISCC le escribe el ícono
# ("EndUpdateResource failed (110)"). Después se copia a dist\.
$tmpOut = Join-Path ([IO.Path]::GetTempPath()) 'clamavsentinel-installer'
New-Item -ItemType Directory -Force $tmpOut | Out-Null
& $Iscc "/DAppVersion=$version" "/DSourceDir=$out" "/O$tmpOut" (Join-Path $root 'installer\ClamAVSentinel.iss')
if ($LASTEXITCODE) { throw "ISCC falló" }
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
Copy-Item (Join-Path $tmpOut "ClamAVSentinel-$version-setup-x64.exe") $dist -Force
# Suma SHA-256 junto al instalador: la actualización automática solo instala si coincide (subirla a la publicación).
$setup = Join-Path $dist "ClamAVSentinel-$version-setup-x64.exe"
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path "$setup.sha256" -Value "$hash  $(Split-Path $setup -Leaf)" -Encoding ascii -NoNewline
Get-ChildItem $dist -Filter "ClamAVSentinel-$version-*"

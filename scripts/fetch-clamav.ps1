# Descarga ClamAV portátil oficial para Windows x64 y deja solo lo que la app necesita en third_party\clamav-win-x64.
# El instalador lo copia a {app}\clamav, donde la app lo busca primero (no depende de que ClamAV esté instalado).
# La huella SHA-256 se fijó tras verificar la firma GPG de Talos (clave 5BAD CA26 65EF 59DC F8A2 3D8B 707F 0DB4 8083 6771).
param(
    [string]$Version = '1.5.5',
    [string]$Sha256 = '90169f5e551010bfbd0208b50d9b2fa8988ef396cccbd46b0cc8cae03e22a4a4'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $root 'third_party\clamav-win-x64'
$stamp = Join-Path $dest 'VERSION.txt'
if ((Test-Path $stamp) -and ((Get-Content $stamp -Raw).Trim() -eq $Version)) { Write-Host "ClamAV $Version ya está en $dest"; return }

$work = Join-Path ([IO.Path]::GetTempPath()) ("clamav-fetch-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
try {
    $zip = Join-Path $work 'clamav.zip'
    $url = "https://github.com/Cisco-Talos/clamav/releases/download/clamav-$Version/clamav-$Version.win.x64.zip"
    Write-Host "Descargando $url"
    Invoke-WebRequest $url -OutFile $zip -UseBasicParsing
    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $Sha256.ToLowerInvariant()) { throw "SHA-256 distinto: $hash (esperado $Sha256). No se usa." }

    Expand-Archive $zip -DestinationPath $work
    $src = Join-Path $work "clamav-$Version.win.x64"
    if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
    New-Item -ItemType Directory $dest | Out-Null
    # Motor, actualizador y utilidades de diagnóstico; sin depuración (.pdb), bibliotecas de enlace (.lib) ni manual.
    $exes = 'clamd.exe', 'clamscan.exe', 'freshclam.exe', 'clamdscan.exe', 'clamconf.exe'
    foreach ($f in $exes) { Copy-Item (Join-Path $src $f) $dest }
    Get-ChildItem $src -Filter *.dll | Copy-Item -Destination $dest
    foreach ($f in 'COPYING.txt', 'README.md', 'NEWS.md') { Copy-Item (Join-Path $src $f) $dest }
    foreach ($d in 'certs', 'COPYING') { Copy-Item (Join-Path $src $d) (Join-Path $dest $d) -Recurse }
    Set-Content $stamp $Version -NoNewline
    $size = (Get-ChildItem $dest -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
    Write-Host ("ClamAV {0} listo en {1} ({2:N1} MB)" -f $Version, $dest, $size)
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}

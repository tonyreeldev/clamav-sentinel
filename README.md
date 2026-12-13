# ClamAV Sentinel

Antivirus libre de escritorio para **Windows y macOS** con el motor de [ClamAV](https://www.clamav.net/), hecho con
[Avalonia UI](https://avaloniaui.net/) y .NET 10. Sucesor multiplataforma de
[ClamAV GUI](https://github.com/tonyreeldev/clamav-gui). Linux llegará en una etapa futura.

> **En desarrollo.** Ver `docs/specs` (diseño) y `docs/plans` (plan por etapas).

ClamAV® es una marca registrada de Cisco Systems, Inc. ClamAV Sentinel es un proyecto independiente y **no** es un
producto oficial de Cisco ni del proyecto ClamAV.

## Compilar

```
dotnet build ClamAVSentinel.slnx
dotnet test ClamAVSentinel.slnx
dotnet run --project src/ClamAVSentinel.App
```

## Instalador de Windows

```
pwsh -NoProfile scripts/build-installer.ps1
```

Descarga ClamAV portátil oficial (`scripts/fetch-clamav.ps1`, verificado por SHA-256), publica la app (autocontenida,
win-x64) y deja `dist/ClamAVSentinel-<versión>-setup-x64.exe` (Inno Setup 6). Se
instala por usuario, sin permisos de administrador, e incluye ClamAV en `{app}\clamav` (GPL-2.0, de Cisco Talos; su
licencia va en `clamav\COPYING.txt`). Las firmas las descarga la app la primera vez. Al desinstalar se quitan el inicio con el sistema y los análisis
programados; la cuarentena, el historial y los ajustes se conservan.

## Actualizaciones

- **Firmas:** la app las busca sola cada 4 horas (ajustable de 1 a 24 en `settings.json`, `signatureUpdateHours`), también
  en la bandeja, y aplica las nuevas sin cortar el tiempo real. Avisa si fallan tres intentos seguidos.
- **App:** una vez al día consulta la última publicación de `github.com/tonyreeldev/clamav-sentinel`. En Windows,
  «Instalar ahora» descarga el instalador, comprueba su SHA-256 con el archivo `.sha256` de la misma publicación y lo
  ejecuta en silencio; la app se cierra y vuelve a abrirse sola. Al publicar una versión hay que subir los dos
  archivos que deja `scripts/build-installer.ps1` en `dist\` (el instalador y su `.sha256`); sin la suma la app solo
  abre la página de descarga.

## Apoyar el proyecto

Si te sirve, puedes invitarme un café en [Ko-fi](https://ko-fi.com/tonyreel).

## Licencia

GPL-3.0-or-later. Ver [LICENSE](LICENSE).

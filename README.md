# ClamAV Sentinel

Antivirus libre de escritorio para **Windows y macOS** con el motor de [ClamAV](https://www.clamav.net/), hecho con
[Avalonia UI](https://avaloniaui.net/) y .NET 10. Sucesor multiplataforma de
[ClamAV GUI](https://github.com/tonyreeldev/clamav-gui). Linux llegará en una etapa futura.

![Panel general (tema oscuro)](docs/capturas/panel-oscuro.png)

## Estado

| Plataforma | Estado |
|---|---|
| **Windows 10/11 (x64)** | Probado: instalador en [Releases](https://github.com/tonyreeldev/clamav-sentinel/releases) |
| **macOS** | En camino (el código ya es multiplataforma; falta probarlo y empaquetarlo) |
| Linux | Etapa futura |

El trabajo actual vive en la rama `etapa-2`; `main` recibe cada etapa cuando está probada en Windows y macOS. Diseño en
`docs/specs`, plan por etapas en `docs/plans` y estado al día en `docs/ESTADO.md`.

## Qué hace

- **Se adapta a tu equipo:** si ya hay un antivirus activo (como Microsoft Defender) trabaja como *complemento*, una
  segunda opinión que no choca con él, y **te avisa si se apaga**. Si no hay ninguno, trabaja como *suite* con
  protección básica.
- **Tiempo real:** revisa los archivos nuevos o modificados en Descargas, Escritorio, los adjuntos que abres en Outlook
  y las carpetas que agregues, y los pone en cuarentena (activada por defecto; desde la cuarentena se restauran).
- **Unidades USB:** al conectarlas analiza el primer nivel y los archivos de riesgo, aunque monten varias particiones.
- **Análisis programados** (rápido, completo o personalizado; diario, semanal o mensual) con el programador del sistema:
  corren aunque la app esté cerrada y avisan con una notificación.
- **Cuarentena ofuscada** (los archivos aislados no se pueden ejecutar ni abrir por accidente), historial, exclusiones (carpetas, archivos y patrones) y modo avanzado con los detalles
  técnicos (clamd, firmas, tareas del sistema).
- **Firmas al día solas** cada 4 horas y aviso de versiones nuevas de la app.
- Tema claro y oscuro, español e inglés. Todo se analiza en tu equipo: no se envía nada.

## Capturas

| | |
|---|---|
| ![Análisis con amenazas](docs/capturas/analisis.png) | ![Cuarentena](docs/capturas/cuarentena.png) |
| ![Protección y ajustes](docs/capturas/proteccion.png) | ![Programador](docs/capturas/programador.png) |
| ![Alerta: el antivirus del equipo se apagó](docs/capturas/alerta-antivirus.png) | ![Historial](docs/capturas/historial.png) |
| ![Panel general (tema claro)](docs/capturas/panel-claro.png) | ![Bienvenida](docs/capturas/bienvenida.png) |

## Descargar (Windows)

Baja `ClamAVSentinel-<versión>-setup-x64.exe` de la última
[publicación](https://github.com/tonyreeldev/clamav-sentinel/releases/latest). Se instala por usuario, sin permisos de
administrador, y trae ClamAV incluido. El instalador aún no está firmado: Windows SmartScreen puede pedir «Más
información → Ejecutar de todas formas». El archivo `.sha256` de la misma publicación sirve para comprobarlo.

**Límites, sin promesas de más:** ClamAV detecta por firmas y revisa los archivos después de guardarse; no bloquea
programas antes de abrirse ni vigila comportamiento. No reemplaza a un antivirus completo.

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

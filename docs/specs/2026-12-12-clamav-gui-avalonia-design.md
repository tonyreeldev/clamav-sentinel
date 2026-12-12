# ClamAV GUI (Avalonia): diseño

Fecha: 12/12/2026 · Equipo: TR-DEV-WK · Estado: **borrador, pendiente de aprobación**

Port de [tonyreeldev/clamav-gui](https://github.com/tonyreeldev/clamav-gui) (Tauri 2 + React, solo Windows, v1.0.11) a
**Avalonia + .NET 10**, multiplataforma (Windows, macOS, Linux), con los fallos de la revisión del 12/12/2026
corregidos. Repo nuevo y aparte; el de Tauri queda como está hasta que este lo iguale.

## 1. Objetivos

- Misma propuesta: antivirus libre con el motor de ClamAV que se instala, se configura y se actualiza solo.
- Una sola base de código para Windows, macOS y Linux; lo propio de cada sistema queda detrás de interfaces.
- Nunca decir "resuelto", "limpio" o "protegido" sin que lo esté (principio que guía todas las correcciones).
- Mismo stack y convenciones que SentryBox-Windows: Avalonia 12, CommunityToolkit.Mvvm, xUnit, `Directory.Build.props`
  con `TreatWarningsAsErrors`, solución `.slnx`, núcleo sin UI probado aparte.

Fuera de alcance en la v1: protección en tiempo real a nivel de kernel (clamonacc/fanotify, minifiltro de Windows),
firma de código de pago, tienda de apps, actualizador automático de la propia app.

## 2. Estructura

```
ClamAVGui.slnx
src/ClamAVGui.Core       net10.0, sin UI: motor, cuarentena, historial, ajustes, tiempo real, escaneos
src/ClamAVGui.Platform   net10.0: implementaciones por SO (Windows / macOS / Linux) de las interfaces del núcleo
src/ClamAVGui.App        Avalonia: vistas, ViewModels, bandeja, modo sin ventana (escaneo programado)
tests/ClamAVGui.Core.Tests, tests/ClamAVGui.Platform.Tests, tests/ClamAVGui.App.Tests
installer/               Inno Setup (Windows), script .app (macOS), AppImage/tar.gz (Linux)
```

Un solo ejecutable. Modos:
- normal: ventana (o solo bandeja con `--minimized` al iniciar sesión);
- `--scan=main|full --scheduled`: escaneo programado (ver 5.4).

Instancia única con un mutex con nombre (Windows) o un archivo de bloqueo (macOS/Linux), más un canal local
(named pipe / socket Unix en la carpeta del usuario, solo accesible por él) para que la segunda instancia pase sus
argumentos a la primera.

## 3. Datos y carpetas

Todo por usuario, sin permisos de administrador:

| Qué | Windows | macOS | Linux |
|---|---|---|---|
| Ajustes, historial, logs | `%LOCALAPPDATA%\ClamAVGui` | `~/Library/Application Support/ClamAVGui` | `$XDG_DATA_HOME/clamavgui` |
| Firmas y `freshclam.conf`/`clamd.conf` propios | `…\clamav\` | igual | igual |
| Cuarentena | `…\quarantine\` (**Local**, no Roaming) | igual | igual |

- Ajustes: `settings.json` con `schemaVersion`; exportar/importar recorre las claves **del archivo importado** y
  valida contra el esquema (corrige el fallo de importar tras "Borrar ajustes").
- Historial: un archivo JSON Lines por mes; escritura con bloqueo de archivo para que el escaneo programado y la app
  abierta no se pisen.
- Logs: un archivo por operación (UUID), como hoy.

## 4. Motor (ClamAVGui.Core)

### 4.1 Localizar ClamAV
Rutas absolutas conocidas primero, nunca `where`/`which` sobre la carpeta actual:
- Windows: `%ProgramFiles%\ClamAV\` (MSI oficial vía winget).
- macOS: `/opt/homebrew/bin`, `/usr/local/bin` (Homebrew), `/opt/local/bin` (MacPorts).
- Linux: `/usr/bin`, `/usr/sbin` (clamd suele estar en sbin), `/usr/local/bin|sbin`.
- Solo si no está, se busca en el `PATH` y se muestra al usuario qué ruta se usará.
Herramientas del sistema (`schtasks`, `launchctl`, `systemctl`, `powershell`) siempre por ruta absoluta.

### 4.2 clamd propio
- La app arranca **su** clamd con su `clamd.conf` y lo apaga al salir (y en bajo consumo tras 15 min sin uso).
- macOS/Linux: `LocalSocket` en la carpeta de datos del usuario, permisos 600. Windows (clamd solo admite TCP):
  puerto libre elegido al arrancar, guardado junto al PID; se reutiliza un clamd ya vivo **solo** si el PID guardado
  es un `clamd` de la ruta esperada y es dueño de ese puerto. Corrige el puerto fijo 3311 que cualquiera podía ocupar.
- Límites configurables (por defecto `MaxFileSize 400M`, `MaxScanSize 1G`). Los archivos que los superan **no se dan
  por limpios**: quedan en el historial como "omitido por tamaño" (corrige las ISO grandes que pasaban sin revisar).
- Recarga: se confía en el `SelfCheck` de clamd; nunca `RELOAD` forzado (duplica la memoria).

### 4.3 Escaneos
- La app recorre los archivos ella misma (exclusiones exactas, progreso real archivo a archivo, cancelación limpia) y
  los envía a clamd por varias conexiones en paralelo (por defecto 4).
- Sin clamd (no se pudo cargar), plan B: `clamscan --file-list=<lista temporal>`; el código 2 (error) **nunca** se
  interpreta como limpio.
- Cada escaneo es un objeto `ScanSession` con su id; eventos, progreso y resultado pertenecen a la sesión, así que un
  escaneo detenido no puede marcar como terminado al siguiente (corrige ese fallo del frontend).
- Tipos: Principal (carpetas del usuario comunes, iguales en la app y en el programado), Completo, Carpeta, Archivo.

### 4.4 Exclusiones
`ExclusionMatcher` sobre rutas normalizadas (`Path.GetFullPath`, separadores unificados):
- sin distinguir mayúsculas en Windows y macOS; distinguiéndolas en Linux;
- con límite de carpeta: excluir `C:\foo` excluye `C:\foo` y `C:\foo\…`, nunca `C:\foobar`;
- la cuarentena siempre excluida.

### 4.5 Cuarentena
- Archivo ofuscado (XOR con clave por elemento y cabecera `CGQ1`) + metadatos JSON: ningún otro antivirus ni un doble
  clic lo ejecuta, y no se borra solo por Defender.
- Mover: renombrar; si es otro volumen, copiar ofuscando y borrar el original; si no se puede borrar el original, se
  deshace la copia y se informa el error.
- Restaurar: no sobrescribe; si el destino existe propone otro nombre.
- **Acciones masivas con resultado por elemento** (`BulkResult { ok[], failed[(item, error)] }`); la UI muestra
  exactamente cuáles quedaron y por qué (corrige el "todo resuelto" con éxito parcial).

### 4.6 Firmas
`freshclam` con config propia al iniciar (tras 60 s si ya hay firmas) y cada 4 h; un solo freshclam a la vez.
Primera descarga sin esperar. Proxy y mirror se pueden agregar al `freshclam.conf` propio (no se sobrescribe).

## 5. Funciones

### 5.1 Protección en tiempo real
- `FileSystemWatcher` recursivo sobre las carpetas vigiladas (Windows: ReadDirectoryChangesW; macOS: FSEvents;
  Linux: inotify; si se agota `max_user_watches` se avisa con el comando para subirlo).
- Cola con periodo de calma de 2 s (descargas a medio escribir), reintentos si el archivo está bloqueado.
- Modos Equilibrado / Seguro / Estricto / Experto con las mismas extensiones y reglas que la v1.0.11.
- El interruptor refleja el **estado real** (activo / iniciando / error con motivo) y "Activar" siempre reintenta
  aunque el ajuste ya diga encendido (corrige el botón que no hacía nada).
- Notificación honesta: "bloqueado" solo si quedó en cuarentena.

### 5.2 Programador
| SO | Cómo |
|---|---|
| Windows | Tarea con XML (`schtasks /create /xml`): batería permitida, "ejecutar si se perdió"; sin PowerShell interpolado |
| macOS | LaunchAgent en `~/Library/LaunchAgents` con `StartCalendarInterval` + `launchctl bootstrap gui/<uid>` |
| Linux | Timer de systemd de usuario con `OnCalendar` y `Persistent=true`; sin systemd, `crontab` |

Diario, semanal (día elegido; el formulario propone **el día de hoy de verdad**) y mensual (día del mes). "Próximo
escaneo" lo calcula una función pura con pruebas (corrige el +7 días a ciegas).

### 5.3 Inicio con el sistema y bandeja
- Windows `HKCU\…\Run`; macOS LaunchAgent `RunAtLoad`; Linux `~/.config/autostart/*.desktop`. Se reescribe en cada
  arranque con la ruta actual del ejecutable.
- Bandeja con `TrayIcon` de Avalonia (Linux: StatusNotifierItem); ícono azul/rojo según protección real.
- Cerrar la ventana la oculta y libera la vista (el núcleo sigue); "Salir" desde la bandeja.

### 5.4 Escaneo programado (corrige el fallo grave)
- Si la app está abierta, la tarea le pasa el escaneo por el canal local y se ve en la ventana.
- Si no, corre sin ventana con el **mismo** núcleo: escribe historial y log, aplica la acción configurada
  (cuarentena por defecto) y envía notificación con el resultado. Nada de escanear en silencio.

### 5.5 Notificaciones
Interfaz `INotifier`: Windows toast (WinRT, `net10.0-windows10.0.19041`), macOS `UNUserNotificationCenter` si la app
está empaquetada y `osascript` como plan B, Linux `org.freedesktop.Notifications` por D-Bus (Tmds.DBus) con
`notify-send` como plan B.

### 5.6 Instalar ClamAV
- Windows: `winget install --id Cisco.ClamAV --exact` (una ventana UAC).
- macOS: `brew install clamav` si hay Homebrew; si no, pasos para instalarlo.
- Linux: según `/etc/os-release`, `pkexec` + apt (`clamav clamav-daemon`, con el servicio del sistema desactivado
  porque la app usa su clamd), dnf (`clamav clamd clamav-update`), pacman (`clamav`) o zypper; si no hay `pkexec`,
  se muestran los comandos.
- La disponibilidad **se comprueba antes** de ofrecer o lanzar la instalación (corrige la instalación con estado viejo).

### 5.7 Seguridad del sistema (panel de Inicio)
- Windows: firewall, Defender, protección de red, contra ransomware y SmartScreen, leídos con WMI y registro
  (sin script PowerShell); interruptores con una sola UAC y comandos fijos, como en la v1.0.11.
- macOS (solo lectura): firewall de aplicaciones, Gatekeeper, SIP, FileVault.
- Linux (solo lectura): ufw/firewalld, actualizaciones automáticas si se detectan.

### 5.8 Historial, estadísticas, ajustes, idiomas y temas
- Historial filtrable y borrable por fecha/rango; tipos de escaneo traducidos.
- Estadísticas: amenazas por tipo, actividad, CPU/RAM/disco (lecturas propias por SO).
- Ajustes: general, escaneo, tiempo real, actualización, avanzado; exportar/importar.
- Idiomas: **español e inglés** en la v1 (recursos `.resx`); los otros cinco de la versión Tauri se migran después
  con un script desde sus JSON.
- Temas claro/oscuro/sistema con color de acento; escudos azul/verde/rojo de la versión actual.

## 6. Interfaz

Barra lateral: Inicio, Escanear, Cuarentena, Historial, Programador, Estadísticas, Ajustes, Acerca de. Inicio con el
escudo de estado, últimas acciones y el panel de seguridad. Mismo lenguaje visual que la versión Tauri (capturas en
`docs/screenshots` del repo original); diseño detallado de cada vista en el plan de cada etapa.

## 7. Etapas

| Etapa | Contenido | Se puede probar |
|---|---|---|
| 1. Núcleo | Localizar ClamAV, clamd propio, firmas, escaneos (sesiones, exclusiones, plan B), cuarentena ofuscada, historial, ajustes; UI: Inicio, Escanear, Cuarentena, Historial | Escanear una carpeta con EICAR en los tres SO |
| 2. Protección continua | Tiempo real, programador (3 SO), escaneo programado con historial y aviso, bandeja, inicio con el sistema, notificaciones, instancia única | Dejarla en bandeja y descargar EICAR |
| 3. Completa | Instalar ClamAV (3 SO), panel de seguridad, estadísticas, ajustes completos, temas, instaladores, README y release | Paridad con la v1.0.11 + correcciones |

Cada etapa: plan propio, rama `etapa-N`, pruebas, revisión final y fusión a `main` con tu OK. GitHub
(`tonyreeldev/clamav-gui-avalonia`, público) solo cuando lo digas.

## 8. Pruebas

- Núcleo: matcher, próximo escaneo, parser de respuestas de clamd, cuarentena (ida y vuelta, otro volumen, error al
  borrar el original), historial concurrente, acciones masivas parciales.
- Integración con ClamAV real (opcional, por variable de entorno): EICAR por clamd y por clamscan.
- Plataforma: generación de XML de tarea, plist de launchd y unidades systemd comparadas con archivos esperados.
- Pruebas manuales por etapa en Windows (TR-DEV-WK), macOS (Mac mini) y Linux (VM o equipo a definir).

## 9. Riesgos y decisiones abiertas

- **Linux para probar**: hace falta una máquina o VM; propuesta: VM Ubuntu 24.04 + una con Fedora.
- **macOS sin firma**: la app pedirá "Abrir de todas formas" la primera vez (igual que SentryBox).
- **Nombre**: "ClamAV" es marca de Cisco; se mantiene "ClamAV GUI" como en el repo actual, con la aclaración de que no
  es un producto oficial.
- **Memoria**: clamd usa ~1 GB con las firmas cargadas; el modo de bajo consumo se mantiene.

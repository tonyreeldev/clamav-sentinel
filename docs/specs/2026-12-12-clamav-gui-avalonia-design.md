# ClamAV Sentinel: diseño

Fecha: 12/12/2026 · Equipo: TR-DEV-WK · Estado: **aprobado por el usuario el 12/12/2026** (nombre ClamAV Sentinel, español e inglés, Linux en etapa 4)

Port de [tonyreeldev/clamav-gui](https://github.com/tonyreeldev/clamav-gui) (Tauri 2 + React, solo Windows, v1.0.11) a
**Avalonia + .NET 10**, multiplataforma (**Windows y macOS** en la v1; Linux como etapa futura), con los fallos de la revisión del 12/12/2026
corregidos. Repo nuevo y aparte; el de Tauri queda como está hasta que este lo iguale.

## 1. Objetivos

- Misma propuesta: antivirus libre con el motor de ClamAV que se instala, se configura y se actualiza solo.
- Una sola base de código para Windows, macOS y Linux; lo propio de cada sistema queda detrás de interfaces.
- **Linux queda para el final** (decisión del 12/12/2026): la arquitectura ya lo contempla (interfaces, rutas,
  socket Unix) y lo que aquí se describe para Linux es el diseño de esa etapa futura; la v1 no lo compila ni lo prueba.
- Nunca decir "resuelto", "limpio" o "protegido" sin que lo esté (principio que guía todas las correcciones).
- Mismo stack y convenciones que SentryBox-Windows: Avalonia 12, CommunityToolkit.Mvvm, xUnit, `Directory.Build.props`
  con `TreatWarningsAsErrors`, solución `.slnx`, núcleo sin UI probado aparte.

Fuera de alcance en la v1: protección en tiempo real a nivel de kernel (clamonacc/fanotify, minifiltro de Windows),
firma de código de pago, tienda de apps, actualizador automático de la propia app.

## 2. Estructura

```
ClamAVSentinel.slnx
src/ClamAVSentinel.Core       net10.0, sin UI: motor, cuarentena, historial, ajustes, tiempo real, escaneos
src/ClamAVSentinel.Platform   net10.0: implementaciones por SO (Windows / macOS / Linux) de las interfaces del núcleo
src/ClamAVSentinel.App        Avalonia: vistas, ViewModels, bandeja, modo sin ventana (escaneo programado)
tests/ClamAVSentinel.Core.Tests, tests/ClamAVSentinel.Platform.Tests, tests/ClamAVSentinel.App.Tests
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
| Ajustes, historial, logs | `%LOCALAPPDATA%\ClamAVSentinel` | `~/Library/Application Support/ClamAVSentinel` | `$XDG_DATA_HOME/clamav-sentinel` |
| Firmas y `freshclam.conf`/`clamd.conf` propios | `…\clamav\` | igual | igual |
| Cuarentena | `…\quarantine\` (**Local**, no Roaming) | igual | igual |

- Ajustes: `settings.json` con `schemaVersion`; exportar/importar recorre las claves **del archivo importado** y
  valida contra el esquema (corrige el fallo de importar tras "Borrar ajustes").
- Historial: un archivo JSON Lines por mes; escritura con bloqueo de archivo para que el escaneo programado y la app
  abierta no se pisen.
- Logs: un archivo por operación (UUID), como hoy.

## 4. Motor (ClamAVSentinel.Core)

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
- comodines como en el diseño: `C:\Dev\**\node_modules` (`**` = cualquier profundidad, `*` = dentro de un nivel) y
  extensiones `*.vhdx`;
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

### 5.0 Enfoque: complemento o suite según la protección del equipo (decisión del 12/12/2026)

ClamAV Sentinel se adapta a lo que el equipo ya tiene, en vez de competir con él:

- **Detección de la protección existente**, al abrir la app y periódicamente:
  - Windows: Centro de seguridad (WMI `root\SecurityCenter2`, `AntiVirusProduct`: producto registrado y si su
    tiempo real está activo); para Defender además `Get-MpComputerStatus`. Vale para Defender y para antivirus de
    terceros.
  - macOS: no hay antivirus completo del sistema (XProtect es básico) → modo suite.
  - En ajustes se puede forzar el modo a mano (automático / complemento / suite).
- **Modo complemento** (hay un antivirus activo, normalmente Defender): segunda opinión, sin competir.
  - No hay tiempo real amplio: se vigilan Descargas, Escritorio y unidades USB al conectarlas, con foco en
    comprimidos y documentos; análisis programados con otro motor y otras firmas.
  - Si algo pasa Defender y ClamAV lo reconoce, avisa y lo pone en cuarentena.
  - **Alerta destacada si el antivirus del sistema se apaga o pierde el tiempo real** (señal típica de malware).
  - Lo que Defender borre antes que ClamAV se ignora sin error (el archivo desaparece; no es un fallo).
- **Modo suite** (no hay antivirus activo, o macOS): protección principal dentro de lo posible.
  - Tiempo real sobre más carpetas, cuarentena automática activada por defecto, análisis rápido diario
    programado, firmas varias veces al día y panel de seguridad completo (firewall, cifrado, actualizaciones; 5.7).
- **Honestidad sobre los límites** (se muestra en la app, no se promete de más):
  - ClamAV detecta por firmas: suma donde sus firmas difieren de las de Microsoft (macros, phishing guardado,
    comprimidos, malware de Linux/macOS), pero ante algo totalmente nuevo lo más probable es que tampoco lo conozca.
  - Desde una app normal se analiza **después** de que el archivo se escribe: no bloquea antes de ejecutar ni
    vigila comportamiento. En macOS bloquear de verdad exige el permiso Endpoint Security de Apple (fuera de v1).
  - El modo suite se presenta como "protección básica", nunca como "100 % protegido".
- Se implementa en la **etapa 2** junto con 5.1, 5.2 y 5.5; el panel de seguridad completo, en la etapa 3.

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

Fuente del diseño: `docs/diseno/stitch/` (sistema de diseño "Technical Grid" + 4 pantallas HTML del usuario, 12/12/2026)
y sus capturas en `docs/diseno/capturas/`. Se traduce a estilos y controles de Avalonia; no se usa WebView.

### 6.1 Sistema de diseño
- Tokens del archivo `clamav_gui_design_system.md` como recursos de Avalonia (`ThemeDictionaries` Light/Dark):
  colores, radios (4/6/8/12), espaciado (4/8/12/16/24/32), tipografía.
- Fuentes incluidas en la app (licencia OFL): **Archivo** (títulos y cifras), **Lato** (texto y controles),
  **Source Code Pro** (rutas, firmas, logs, cifras tabulares). Íconos: Material Symbols Outlined (Apache 2.0) como
  fuente incluida; nada se descarga de internet.
- Profundidad con capas tonales y bordes de 1 px, sin sombras pesadas; transiciones de 100 ms (estado) y 200 ms
  (paneles), desactivadas si el sistema pide reducir animaciones.
- Textos en español, tipo oración, fechas `DD/MM/AAAA HH:mm`, cifras tabulares.

### 6.2 Modo claro y oscuro
- Ajuste **Tema: Sistema (por defecto) / Claro / Oscuro**. En "Sistema" sigue al SO y cambia en vivo cuando el usuario
  cambia el tema de Windows, macOS o GNOME/KDE (`RequestedThemeVariant = Default` + `ActualThemeVariantChanged`).
- La paleta clara es la del diseño. La oscura se deriva con el mismo criterio (tonos pizarra fríos), por ejemplo:

| Token | Claro | Oscuro |
|---|---|---|
| background / surface | `#F6F8FA` | `#0F1117` |
| surface-container-lowest (tarjetas) | `#FFFFFF` | `#161922` |
| surface-container (paneles hundidos) | `#EDEDF9` | `#1C2030` |
| outline-variant (bordes) | `#C4C5D7` | `#2E3346` |
| on-surface / on-surface-variant | `#1A1B23` / `#434655` | `#E3E4EE` / `#A9ADC1` |
| primary (botón principal) | `#0037B0` | `#3D63DD` |
| success / warning / error | `#15803D` / `#B45309` / `#BA1A1A` | `#4ADE80` / `#FBBF24` / `#F87171` |
| consola (logs, comando) | `#2E3039` | `#0A0C12` |

  Contraste mínimo AA (4,5:1 en texto) comprobado con una prueba automática sobre los pares de tokens.
- La barra de título sigue el tema en Windows 11 (modo oscuro inmersivo) y macOS.

### 6.3 Ventana de tamaño estándar y diseño adaptable
- **Tamaño inicial estándar: 1120 × 720** (píxeles lógicos, ya escalados por DPI), centrada en la pantalla donde se
  abre. Nunca ocupa más del **85 %** del área de trabajo de esa pantalla: en un portátil 1366 × 768 abre en
  1120 × ~620; en un monitor 4K abre con su tamaño estándar, no a pantalla completa.
- Mínimo **860 × 560**. Recuerda tamaño, posición y si estaba maximizada; si la pantalla guardada ya no existe
  (monitor desconectado), vuelve a centrarse en la principal.
- Diseño adaptable al ancho real de la ventana (no a la resolución de la pantalla); ajustado en la etapa 1 tras ver
  las capturas:

| Medida | Corte | Efecto |
|---|---|---|
| Ancho de la ventana | < 1000 px | barra lateral solo con íconos (64 px, con tooltip); si no, completa (240 px) |
| Ancho del contenido (ventana − barra − 48) | ≥ 800 px | dos columnas (principal + lateral de 320 px) |
| Ancho del contenido | < 800 px | una columna: la lateral pasa debajo; tablas con columnas secundarias recortadas |

- Tablas con columnas prioritarias (firma, ruta, acción) y rutas largas recortadas al medio con la completa en tooltip.

### 6.4 Pantallas
Barra lateral (del diseño) con nombre y plataforma real ("Windows", "macOS" o "Linux"), estado de clamd y versión
de firmas al pie:

1. **Panel general** (diseño `panel_general…`): estado de protección, análisis rápido y "Analizar carpeta o archivo",
   tarjetas de modos, base de firmas, cuarentena, actividad reciente y panel de seguridad del sistema (5.7).
2. **Análisis** (`gestor_de_an_lisis`): modos, progreso real (archivo actual, analizados, velocidad, amenazas,
   restante), **Pausar/Reanudar** y Detener (posible porque la app reparte los archivos), objetivos con arrastrar y
   soltar, opciones avanzadas con el comando equivalente visible.
3. **Cuarentena** (`cuarentena_y_registro…`): pestañas "Archivos en cuarentena" y "Registro de detecciones", búsqueda,
   selección múltiple con resultado por elemento, severidad (malware / PUA por el nombre de la firma), SHA-256,
   exportar informe, vaciar.
4. **Historial**: todas las operaciones con filtros (el "Ver historial completo" del panel lleva aquí).
5. **Programador**: lista de escaneos programados y próximo escaneo.
6. **Firmas y ajustes** (`actualizaci_n_de_firmas…`): firmas (main/daily/bytecode, log de freshclam, actualizar),
   protección y comportamiento del motor, exclusiones, tema, idioma, inicio con el sistema, bajo consumo,
   importar/exportar. "Abrir clamd.conf" lo muestra en solo lectura (lo genera la app).
7. **Acerca de**: enlace al pie de la barra lateral.

Las estadísticas de la versión Tauri (CPU/RAM/disco, amenazas por tipo) pasan a una sección del Historial.

Interruptor **Modo avanzado** (cabecera del diseño): muestra los detalles técnicos (rutas de clamd, comandos,
revisiones CVD); apagado, la vista queda simple para usuarios generales.

Correcciones al diseño para que diga la verdad: la cuarentena se llama "almacén aislado" (los archivos van
ofuscados, no cifrados); la protección en tiempo real se describe como vigilancia de carpetas con clamd (no
clamonacc); las cifras de ejemplo (rutas de "Carlos", revisiones) se reemplazan por datos reales.

## 7. Etapas

| Etapa | Contenido | Se puede probar |
|---|---|---|
| 1. Núcleo | Localizar ClamAV, clamd propio, firmas, escaneos (sesiones, exclusiones, plan B), cuarentena ofuscada, historial, ajustes; UI con el diseño nuevo (claro/oscuro, ventana estándar): Panel general, Análisis, Cuarentena, Historial | Escanear una carpeta con EICAR en Windows y macOS |
| 2. Protección continua | Enfoque complemento/suite (5.0: detección de la protección del equipo y alerta si se apaga), tiempo real, programador (Windows y macOS), escaneo programado con historial y aviso, bandeja, inicio con el sistema, notificaciones, instancia única | Dejarla en bandeja y descargar EICAR |
| 3. Completa | Instalar ClamAV (Windows y macOS), panel de seguridad, estadísticas, ajustes completos, temas, instaladores, README y release | Paridad con la v1.0.11 + correcciones |
| 5. Red y accesos (futuro, solo Windows) | a) Bloqueo de intentos de ingreso: lee el registro de seguridad (inicios de sesión fallidos por RDP, SMB…), bloquea la IP con una regla del Firewall de Windows por un tiempo, historial con «Desbloquear» y lista de IPs de confianza (red local, VPN, Tailscale). b) Después: control de programas que se conectan (firmados por editores conocidos pasan sin preguntar; desconocidos sin firma desde Descargas/temporales se bloquean o avisan), historial con «Permitir» y exclusiones de carpetas y aplicaciones. Requiere un servicio de Windows con permisos de sistema (hoy la app se instala sin administrador) | Fuerza bruta de RDP desde otra máquina de prueba queda bloqueada y se puede desbloquear |
| 4. Linux (futuro) | Implementaciones Linux de 4.1, 4.2, 5.1-5.7 (inotify, systemd, autostart, D-Bus, apt/dnf/pacman, ufw), paquete AppImage/tar.gz | EICAR en VM Ubuntu 24.04 y Fedora |

**Correo (decidido el 12/12/2026):** Outlook clásico guarda cada adjunto al abrirlo o previsualizarlo en
`%LOCALAPPDATA%\Microsoft\Windows\INetCache\Content.Outlook`; desde la etapa 2 esa carpeta se vigila en tiempo real
(si existe, en los dos modos). El Outlook nuevo guarda en Descargas, que ya se vigila. Pendiente para más adelante, solo
si se usa Outlook clásico: un complemento que analice cada correo al llegar (los complementos web del Outlook nuevo, el
web y el de Mac no pueden actuar al recibir un correo). La etapa 5 (red y accesos) también se decidió ese día.

Cada etapa: plan propio, rama `etapa-N`, pruebas, revisión final y fusión a `main` con tu OK. GitHub
(`tonyreeldev/clamav-sentinel`, público) solo cuando lo digas.

## 8. Pruebas

- Núcleo: matcher, próximo escaneo, parser de respuestas de clamd, cuarentena (ida y vuelta, otro volumen, error al
  borrar el original), historial concurrente, acciones masivas parciales.
- Integración con ClamAV real (opcional, por variable de entorno): EICAR por clamd y por clamscan.
- Plataforma: generación de XML de tarea, plist de launchd y unidades systemd comparadas con archivos esperados.
- Pruebas manuales por etapa en Windows (TR-DEV-WK), macOS (Mac mini); Linux en la etapa 4.

## 9. Riesgos y decisiones abiertas

- **Linux para probar** (etapa 4): VM Ubuntu 24.04 + una con Fedora, cuando se retome.
- **macOS sin firma**: la app pedirá "Abrir de todas formas" la primera vez (igual que SentryBox).
- **Nombre**: **ClamAV Sentinel** (decidido 12/12/2026). "ClamAV" es marca de Cisco: el README y Acerca de aclaran
  que no es un producto oficial. Repo futuro: `tonyreeldev/clamav-sentinel`.
- **Memoria**: clamd usa ~1 GB con las firmas cargadas; el modo de bajo consumo se mantiene.

# ClamAV Sentinel · Etapa 2: protección continua

Fecha: 12/12/2026 · Equipo: TR-DEV-WK · Spec: `docs/specs/2026-12-12-clamav-gui-avalonia-design.md` (5.0-5.5, aprobado)
Rama: `etapa-2` (sale de `etapa-1`; se rebasa sobre `main` cuando la etapa 1 se fusione) · Plataformas: Windows y macOS

**Resultado al cerrar la etapa:** la app queda en la bandeja, arranca con el sistema y vigila carpetas. Detecta sola
si el equipo ya tiene antivirus activo: con Defender u otro trabaja como **complemento** (vigila Descargas, Escritorio
y USB, segunda opinión, alerta si el antivirus se apaga); sin antivirus o en macOS trabaja como **suite** (más
carpetas, cuarentena automática, análisis rápido diario). Los análisis programados corren con o sin la ventana
abierta, quedan en el historial, aplican la acción configurada y avisan con una notificación del sistema. Solo puede
correr una instancia.

No entra: instalar ClamAV desde la app, panel de seguridad completo (5.7), estadísticas, pantalla de ajustes
completa, instaladores (todo eso es etapa 3); Linux (etapa 4).

## Tareas

Cada tarea termina con pruebas pasando (`dotnet test`), compilación sin advertencias y un commit.

### 1. Ajustes nuevos (Core)
- `AppSettings` con `schemaVersion` 2 y migración desde la 1: `ProtectionMode` (Auto / Complement / Suite),
  `RealTime` (activado, nivel Equilibrado/Seguro/Estricto/Experto, carpetas extra, vigilar USB), `Schedules` (lista),
  `StartWithSystem`, `CloseToTray`, `Notifications` (activadas, solo amenazas).
- Valores por modo efectivo: suite → cuarentena automática y análisis rápido diario propuestos; complemento → sin
  cambiar lo que el usuario ya eligió.
- **Pruebas:** un `settings.json` v1 carga como v2 con valores por defecto; exportar/importar con las claves nuevas;
  tipos inválidos en `Schedules` no rompen el resto.

### 2. Detección de la protección del equipo (Core + Platform)
- `IProtectionProbe` → `ProtectionStatus` (productos: nombre, activo, tiempo real activo, al día; fuente; error).
- Windows: WMI `root\SecurityCenter2` `AntiVirusProduct` con `System.Management`, decodificando `productState`;
  para Defender además `MSFT_MpComputerStatus` (`root\Microsoft\Windows\Defender`) por WMI, sin PowerShell.
- macOS: siempre "sin antivirus completo" (XProtect informado aparte, solo texto).
- `ProtectionModeResolver`: función pura ajuste + estado → modo efectivo.
- `ProtectionMonitor`: sondeo cada 60 s (y al volver de suspensión); evento cuando el antivirus o su tiempo real
  **pasa de activo a apagado**, sin repetir la alerta mientras siga apagado.
- **Pruebas:** decodificación de `productState` con valores reales conocidos (Defender activo/apagado/desactualizado,
  terceros); resolver en los 3 ajustes × con/sin antivirus; el monitor dispara una sola alerta por caída y otra al
  volver a caer tras recuperarse.

### 3. Notificaciones (Platform)
- `INotifier.Show(título, texto, severidad, acción opcional)`.
- Windows: toast nativo con `Microsoft.Windows.SDK.NET` (App pasa a `net10.0-windows10.0.19041` solo en Windows,
  multi-destino), AUMID propio y acceso directo en el menú Inicio creado al primer arranque si falta; al hacer clic
  abre la ventana en la pantalla que corresponda.
- macOS: `osascript display notification` (la app sin empaquetar no puede usar `UNUserNotificationCenter`; queda
  para etapa 3 con el .app firmado).
- Notificación interna en la ventana como plan B si el SO las rechaza.
- **Pruebas:** XML del toast generado (escapa `<`, `&`, comillas); argumentos de osascript sin interpolar cadenas
  del usuario en el script (se pasan por `argv`).

### 4. Instancia única y canal local (Core + App)
- Mutex con nombre por usuario + canal local (named pipe en Windows, socket Unix 600 en la carpeta de datos en macOS)
  con mensajes JSON de una línea: `show`, `scan-scheduled <id>`, `scan-paths <rutas>`.
- La segunda instancia envía su orden a la primera y sale. Si la primera no responde en 3 s, se informa.
- **Pruebas:** dos instancias en el mismo proceso de prueba (canal con nombre aleatorio): la segunda entrega y sale;
  mensajes mal formados se ignoran; el socket queda con permisos 600.

### 5. Bandeja y ciclo de vida (App)
- `TrayIcon` de Avalonia con ícono azul (protegido), ámbar (complemento con aviso) o rojo (antivirus apagado,
  tiempo real con error o clamd caído); menú: Abrir, Análisis rápido, Pausar tiempo real 1 h, Salir.
- Cerrar la ventana la oculta y libera la vista (el núcleo sigue); "Salir" detiene tiempo real, clamd y canal.
- Argumento `--background` (inicio con el sistema): arranca sin ventana.
- **Pruebas:** lógica del estado del ícono (función pura); prueba manual del ciclo cerrar/abrir/salir.

### 6. Inicio con el sistema (Platform)
- Windows: `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` con ruta entre comillas + `--background`.
- macOS: LaunchAgent `~/Library/LaunchAgents/com.tonyreel.clamavsentinel.plist` con `RunAtLoad`.
- Se reescribe en cada arranque con la ruta actual del ejecutable; apagar el ajuste lo borra.
- **Pruebas:** plist generado comparado con archivo esperado (rutas con espacios); valor del registro con comillas.

### 7. Tiempo real (Core)
- `RealTimeGuard`: `FileSystemWatcher` recursivo por carpeta (Created/Changed/Renamed), `InternalBufferSize` 64 KiB;
  si el buffer se desborda, se reanaliza la carpeta afectada (solo archivos modificados en los últimos 5 min).
- Cola con calma de 2 s por ruta, reintentos con espera creciente si el archivo está bloqueado (hasta 5), descarta
  temporales de descarga (`.crdownload`, `.part`, `.download`, `.tmp`) hasta que se renombren.
- Filtro por nivel con las extensiones y reglas de la v1.0.11 (tabla en `RealTimeRules`); exclusiones del núcleo.
- Usa el mismo clamd de la app; si clamd no está, lo arranca y mientras tanto encola.
- Archivo desaparecido antes de analizarlo (Defender lo borró) → se ignora y se anota en el log, sin error.
- Estado real expuesto: Apagado / Iniciando / Activo / Error (motivo). "Activar" siempre reintenta.
- Resultado: cuarentena si el modo/ajuste lo pide; historial (tipo "tiempo real", agrupado por hora para no llenar);
  notificación "bloqueado" **solo** si quedó en cuarentena, "detectado" si no.
- Carpetas: complemento → Descargas y Escritorio (+ las que el usuario agregue); suite → además Documentos y carpeta
  temporal del usuario.
- **Pruebas:** con un escáner falso: calma de 2 s (varias escrituras = un análisis), reintento con archivo bloqueado,
  archivo borrado antes de tiempo, temporales ignorados hasta el renombrado, exclusiones, desborde de buffer,
  estado Error si la carpeta no existe y reintento al activar.

### 8. Unidades USB (Core + Platform)
- `IRemovableDriveWatcher`: Windows con `DriveInfo` + evento WMI `Win32_VolumeChangeEvent`; macOS vigilando
  `/Volumes` (excluye el volumen del sistema y los `.dmg` montados por la propia app de instalación).
- Al conectar: análisis del primer nivel + ejecutables, scripts, comprimidos y documentos con macros (nivel
  Equilibrado), con aviso y opción "Analizar todo".
- **Pruebas:** filtro de volúmenes (sistema, red y ópticos fuera); con un watcher falso, el análisis se lanza una vez
  por montaje.

### 9. Programador: modelo y próximo escaneo (Core)
- `ScheduledScan` (id, tipo rápido/completo/personalizado, rutas, frecuencia diaria/semanal/mensual, hora, día de la
  semana, día del mes, acción).
- `NextRunCalculator`: función pura con zona horaria local; mensual con día 31 → último día del mes; cambio de
  horario de verano.
- El formulario propone el día de hoy de verdad (corrige el `getDay()` corrido de la v1.0.11).
- **Pruebas:** tabla de casos (hoy antes/después de la hora, semanal mismo día, 29-31 en febrero, bisiesto, DST).

### 10. Programador: tareas del SO (Platform)
- Windows: XML de Task Scheduler generado (`StartWhenAvailable`, batería permitida, `--scheduled <id>`) y
  `schtasks /create /xml /tn "ClamAV Sentinel\<id>" /f` con argumentos en lista; borrar y listar por la carpeta.
- macOS: LaunchAgent por escaneo con `StartCalendarInterval` y `launchctl bootstrap gui/<uid>` / `bootout`.
- Sincronización al guardar: lo que hay en el SO se ajusta a los ajustes (crea, actualiza, borra huérfanos propios).
- **Pruebas:** XML y plist comparados con archivos esperados; rutas con espacios y caracteres especiales escapados.

### 11. Escaneo programado de verdad (Core + App)
- `--scheduled <id>`: si hay instancia abierta, le pasa la orden por el canal y el análisis se ve en la ventana; si
  no, corre sin ventana con el **mismo** `ScanCoordinator`: historial, log, acción configurada (cuarentena por
  defecto) y notificación con el resultado. Código de salida distinto de 0 si hubo error.
- **Pruebas:** con escáner falso, el modo sin ventana escribe historial y aplica cuarentena; con canal falso, entrega
  la orden a la instancia abierta.

### 12. Pantallas (App)
- **Panel general:** tarjeta "Protección" con modo efectivo (complemento/suite y por qué), antivirus detectado, estado
  real del tiempo real con botón Activar/Pausar; banner rojo si el antivirus del sistema se apagó; texto de límites
  (spec 5.0, "protección básica", nunca "100 %").
- **Programador** (pantalla nueva en la barra lateral): lista, próximo escaneo, crear/editar/borrar, "Ejecutar ahora".
- **Ajustes mínimos de protección** (sección en el Panel o diálogo): modo Auto/Complemento/Suite, nivel de tiempo
  real, carpetas vigiladas, USB, inicio con el sistema, cerrar a la bandeja, notificaciones. La pantalla de ajustes
  completa sigue en etapa 3.
- Textos en es y en.
- **Pruebas:** view models con servicios falsos (alerta visible al caer el antivirus, Activar reintenta, formulario
  del programador propone hoy).

### 13. Pruebas en los dos sistemas y cierre
- Windows (TR-DEV-WK): detecta Defender → complemento; apagar el tiempo real de Defender (lo hace el usuario) →
  alerta; dejar la app en bandeja y bajar un archivo con firma propia de prueba a Descargas → cuarentena y toast;
  USB; tarea programada con la app cerrada y abierta; inicio con el sistema tras reiniciar sesión.
- macOS (Mac mini): modo suite, LaunchAgents, notificación por osascript, `/Volumes`.
- Revisión final, `docs/ESTADO.md`, fusión a `main` con el OK del usuario. Nada en GitHub sin OK.

## Orden y paralelismo
1 → (2, 3, 4, 9 en paralelo) → (5, 6, 7, 10) → (8, 11) → 12 → 13.
Todo se puede hacer y probar en Windows; la parte macOS de 3, 4, 6, 8 y 10 se prueba en la Mac.

## Riesgos
- **Toast en Windows** sin instalador exige acceso directo con AUMID en el menú Inicio: se crea al primer arranque.
- **SecurityCenter2** no existe en Windows Server: se trata como "desconocido" y el modo Auto queda en complemento
  si Defender responde por su WMI, si no en suite.
- **Ruido del tiempo real** (carpetas con muchos cambios): calma, filtro por nivel y exclusiones; tope de cola con
  aviso si se supera.
- **Memoria**: clamd (~1 GB) queda cargado mientras haya tiempo real; el modo de bajo consumo (etapa 3) lo descarga
  tras inactividad.

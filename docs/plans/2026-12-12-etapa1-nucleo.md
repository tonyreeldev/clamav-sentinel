# ClamAV Sentinel · Etapa 1: núcleo + primeras pantallas

Fecha: 12/12/2026 · Equipo: TR-DEV-WK · Spec: `docs/specs/2026-12-12-clamav-gui-avalonia-design.md` (aprobado)
Rama: `etapa-1` · Plataformas: Windows (hoy) y macOS (lunes 14/12, Mac mini)

**Resultado al cerrar la etapa:** la app abre en una ventana de tamaño estándar, con tema claro/oscuro según el
sistema, en español o inglés; muestra Panel general, Análisis, Cuarentena e Historial con datos reales; escanea una
carpeta con clamd (o clamscan si clamd no carga), pausa/reanuda/detiene, pone en cuarentena con resultado por
elemento, restaura y elimina, y todo queda en el historial. Detecta EICAR en Windows y macOS.

No entra en esta etapa: tiempo real, programador, bandeja, inicio con el sistema, notificaciones del SO, instalar
ClamAV desde la app (se muestra cómo instalarlo), panel de seguridad, estadísticas, instaladores.

## Requisitos para probar
- Windows: ClamAV instalado (`winget install --id Cisco.ClamAV --exact`, una UAC: lo ejecuta el usuario).
- macOS: `brew install clamav`.
- EICAR: las pruebas lo generan en una carpeta temporal a partir de una cadena partida (no se guarda en el repo para
  que Defender no lo borre). Si Defender lo bloquea, la prueba de integración lo indica y se omite.

## Tareas

Cada tarea termina con pruebas pasando (`dotnet test`), compilación sin advertencias y un commit.

### 1. Esqueleto de la solución
- `ClamAVSentinel.slnx`, `Directory.Build.props` (como SentryBox: `Nullable`, `TreatWarningsAsErrors`, autor Tony
  Reel, GPL-3.0), `global.json` con .NET 10.
- Proyectos `src/ClamAVSentinel.Core`, `src/ClamAVSentinel.Platform`, `src/ClamAVSentinel.App` (Avalonia 12,
  CommunityToolkit.Mvvm) y sus tres proyectos de prueba (xUnit).
- `LICENSE` (GPL-3.0), `README.md` mínimo con la aclaración de marca, `.gitignore`/`.gitattributes`.
- **Prueba:** la solución compila y corre una prueba vacía en cada proyecto.

### 2. Rutas, ajustes e idiomas (Core)
- `AppPaths`: carpetas por SO según la tabla 3 del spec (Local en Windows).
- `SettingsStore`: `settings.json` con `schemaVersion`, valores por defecto, guardado atómico (archivo temporal +
  reemplazo), exportar/importar recorriendo las claves del archivo importado y validando tipos.
- Recursos `Strings.resx` (es) y `Strings.en.resx`; idioma por defecto el del SO si es es/en, si no inglés.
- **Pruebas:** importar tras borrar restaura todo; claves desconocidas se ignoran con aviso; un JSON roto no pisa los
  ajustes actuales; todas las claves existen en los dos idiomas.

### 3. Exclusiones (Core)
- `ExclusionMatcher`: rutas normalizadas, mayúsculas según SO, límite de carpeta, `**`, `*`, `*.ext`; la cuarentena
  siempre excluida.
- **Pruebas:** `C:\foo` no excluye `C:\foobar`; `c:\FOO\x` excluido en Windows; `C:\Dev\**\node_modules` excluye
  `C:\Dev\a\b\node_modules\x.js`; `*.vhdx` excluye en cualquier carpeta; en macOS `/Users/x/Foo` excluye `/users/x/foo`.

### 4. Localizar ClamAV y ejecutar procesos (Core + Platform)
- `IClamAvLocator` con rutas absolutas conocidas (spec 4.1) y PATH solo como último recurso, informando la ruta.
- `IProcessRunner`: ejecución con argumentos como lista (sin cadenas de shell), tiempo límite, cancelación y salida
  línea a línea con decodificación tolerante.
- Implementaciones Windows y macOS en Platform.
- **Pruebas:** con un directorio falso de binarios, el localizador elige Program Files / Homebrew antes que el PATH;
  el runner corta por tiempo y por cancelación.

### 5. Cliente y gestor de clamd (Core + Platform)
- `ClamdClient`: protocolo `z` (NUL), comandos PING, VERSION, SCAN, SHUTDOWN; parser de respuestas OK / FOUND / ERROR
  con rutas que contienen `: `.
- `ClamdManager`: escribe `clamd.conf` propio (límites del ajuste, `AlertExceedsMax yes`), arranca y espera con
  tiempo límite, apaga al salir.
  - macOS: `LocalSocket` en la carpeta de datos con permisos 600.
  - Windows: puerto libre al arrancar; `clamd.pid` con PID + puerto; reutiliza solo si el PID es un `clamd.exe` de la
    ruta esperada y es dueño del puerto (tabla TCP de Windows por P/Invoke `GetExtendedTcpTable`).
- **Pruebas:** parser (casos de la versión Tauri + `Heuristics.Limits.Exceeded`); un servidor falso en el puerto no se
  reutiliza; un clamd que sale al arrancar da error claro; socket con permisos 600 (macOS).

### 6. Firmas (Core)
- `SignatureInfo`: lee la cabecera de `main`, `daily` y `bytecode` (`.cvd`/`.cld`: `ClamAV-VDB:fecha:versión:firmas:…`)
  para mostrar revisión, tamaño, número de firmas y fecha.
- `FreshclamUpdater`: `freshclam.conf` propio (no se sobrescribe si existe), un solo proceso a la vez, salida en vivo
  al log, resultado (actualizado / ya al día / error con motivo).
- **Pruebas:** cabeceras reales de ejemplo; dos llamadas simultáneas ejecutan un solo freshclam.

### 7. Historial y logs (Core)
- `HistoryStore`: JSON Lines por mes, escritura con bloqueo de archivo (la usará también el escaneo programado),
  lectura filtrada por fecha/tipo/estado, borrado por fecha y rango.
- `OperationLog`: un archivo por operación (UUID), apertura validando el id.
- **Pruebas:** dos procesos escribiendo a la vez no pierden líneas; filtros y borrado por rango; una línea corrupta se
  salta sin perder el resto.

### 8. Cuarentena (Core)
- `QuarantineStore`: cabecera `CGQ1` + XOR con clave aleatoria por elemento, metadatos JSON (ruta, firma, severidad
  malware/PUA, SHA-256, tamaño, fecha).
- Mover (renombrar u ofuscar copiando entre volúmenes; si no se puede borrar el original se deshace), restaurar sin
  sobrescribir (propone `nombre (restaurado).ext`), eliminar, vaciar.
- `BulkResult` por elemento para cuarentena, restaurar y eliminar en lote.
- **Pruebas:** ida y vuelta conserva bytes y SHA-256; el archivo guardado no contiene la cadena EICAR; error al borrar
  el original deja todo como estaba; un lote con un archivo bloqueado informa 2 ok + 1 fallo con motivo.

### 9. Motor de escaneo (Core)
- `ScanSession` con id: recorre los objetivos (exclusiones, sin seguir enlaces/uniones, errores de acceso registrados),
  reparte archivos a N conexiones clamd (por defecto 4), progreso (actual, analizados, total estimado en segundo
  plano, velocidad, amenazas, restante), Pausar/Reanudar/Detener.
- Archivos sobre el límite → "omitido por tamaño" (no limpio). Sin clamd → plan B `clamscan --file-list`; código 2 =
  error, nunca limpio.
- Acción al detectar: preguntar (por defecto en manual) o cuarentena automática (ajuste).
- Tipos: Rápido (mismas carpetas en app y programado), Completo (unidades locales fijas / volúmenes en macOS),
  Personalizado (rutas elegidas).
- Resultado final al historial con resumen y log.
- **Pruebas:** con un cliente clamd falso: pausa detiene el reparto, detener cancela sin marcar "terminado"; los
  eventos de una sesión detenida no llegan a la siguiente; el plan B con código 2 da error; integración real con
  EICAR (opcional por variable `CLAMAVSENTINEL_LIVE=1`).

### 10. Base de la interfaz (App)
- Tokens del diseño en `ThemeDictionaries` Light/Dark (tabla 6.2), estilos de botones, tarjetas, insignias, tablas,
  interruptores y consola según el diseño Stitch.
- Fuentes incluidas: Archivo, Lato, Source Code Pro y Material Symbols Outlined (se descargan una vez de sus
  repositorios oficiales y quedan en `src/ClamAVSentinel.App/Assets/Fonts` con sus licencias).
- Tema Sistema/Claro/Oscuro con cambio en vivo; barra de título oscura en Windows 11 y macOS.
- `WindowPlacement`: función pura para el tamaño inicial (1120 × 720, tope 85 % del área de trabajo, mínimo
  860 × 560) y para validar la posición guardada contra las pantallas actuales.
- Marco: barra lateral de 240 px (íconos de 64 px en ventana estrecha), cabecera con título, insignia de estado e
  interruptor Modo avanzado; navegación entre las cuatro pantallas.
- **Pruebas:** `WindowPlacement` para 1366×768, 1920×1080, 3840×2160 y una pantalla guardada que ya no existe;
  contraste AA de los pares de tokens en los dos temas; los breakpoints cambian el diseño (prueba headless de
  Avalonia).

### 11. Panel general (App)
- Estado de protección real (en esta etapa: "Protección en tiempo real: llega en la etapa 2", motor y firmas),
  botones de análisis rápido y "Analizar carpeta o archivo", tarjetas de modos, base de firmas con "Actualizar",
  cuarentena con contador, actividad reciente (últimas 5 del historial) y "Ver historial completo".
- Si ClamAV no está instalado: estado vacío con los pasos para instalarlo y "Volver a comprobar".

### 12. Análisis (App)
- Modos, progreso en vivo de la sesión, Pausar/Reanudar/Detener, objetivos con "Añadir ruta" y arrastrar y soltar,
  opciones avanzadas (subcarpetas, PUA, heurística, comprimidos) con el comando equivalente en Modo avanzado.
- Al terminar: resumen y lista de amenazas con acciones por elemento y en lote (resultado por elemento visible).

### 13. Cuarentena (App)
- Pestañas archivos / registro de detecciones, búsqueda, selección múltiple, restaurar/eliminar selección, vaciar
  (con confirmación), exportar informe (CSV), "Almacén aislado: <ruta>".

### 14. Historial (App)
- Tabla con filtros por fecha, tipo y estado; ver log de cada operación; borrar por fecha o rango (con confirmación).

### 15. Pruebas en los dos sistemas y cierre
- Windows (TR-DEV-WK): EICAR en Descargas → análisis personalizado → cuarentena → restaurar → eliminar; pausa y
  detener; tema claro/oscuro en vivo; ventana en el monitor del equipo y al cambiar de resolución.
- macOS (lunes 14/12): lo mismo + socket de clamd + barra de título oscura.
- Revisión final del código de la etapa, corrección de lo crítico/importante, `docs/ESTADO.md` y fusión a `main`
  con el OK del usuario.

## Orden y paralelismo
1 → 2 → (3, 4, 7 en paralelo) → 5 → 6 → 8 → 9 → 10 → (11, 12, 13, 14) → 15.
Las tareas 1-10 se pueden hacer y probar por completo en Windows; la parte macOS de 4, 5 y 10 se prueba el lunes.

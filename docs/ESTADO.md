# Estado: ClamAV Sentinel

Actualizado: 12/12/2026 (TR-DEV-WK, Windows 11).

## Etapa 1, núcleo (rama `etapa-1`)

Hecho y probado con pruebas automáticas (324 en verde: 261 Core, 58 App, 5 Platform; más 4 reales con ClamAV):

- Núcleo: rutas por usuario, ajustes (guardado atómico, exportar/importar), idiomas es/en, exclusiones con comodines
  (mayúsculas según el sistema, límite de carpeta), historial JSONL con bloqueo entre procesos, logs por operación.
- Motor: localizar ClamAV sin `where`, clamd propio (socket 600 en macOS, puerto libre + verificación de dueño en
  Windows), firmas y freshclam, sesiones de análisis con pausa/detener, plan B con clamscan (código 2 nunca es
  limpio, límites excedidos se informan), cuarentena automática opcional.
- Cuarentena ofuscada (CGQ1) con resultado por elemento.
- Interfaz: tema claro/oscuro que sigue al sistema, ventana estándar 1120×720 (tope 85 % del área de trabajo) que
  recuerda posición, barra lateral compacta bajo 1000 px y una columna bajo 800 px de contenido.
  Pantallas: Panel general (estado real), Análisis, Cuarentena e Historial.

## Falta para cerrar la etapa 1 (tarea 15)

- [x] Windows (12/12, ClamAV 1.5.5 por winget): descarga de firmas con el código de la app OK; clamd con las firmas
      reales en la ruta con espacio arranca en ~22 s y da limpio; detección real con firma propia .ndb por clamd y por
      clamscan OK. EICAR no se puede probar: Defender lo borra al escribirlo (la prueba lo detecta y se salta).
      Correr: `CLAMAVSENTINEL_LIVE=1 dotnet test tests/ClamAVSentinel.Core.Tests --filter LiveScanTests`.
- [ ] Probar a mano la app en Windows: Panel general → Análisis rápido → resultado.
- [ ] Lo mismo en la Mac (lunes 14/12): `brew install clamav`, socket Unix, rutas de macOS.
- [x] clamd.conf acepta rutas con espacios ("Tony Reel"): verificado en Windows.
- [ ] Revisión final del código y fusión a `main` (con OK del usuario). Nada en GitHub todavía.

## Conocido / para etapas siguientes

- Mensajes de la cuarentena del núcleo solo en español (localizar).
- Pausa del plan B (clamscan) solo antes de que arranque clamscan; sin progreso archivo a archivo con clamscan.
- Si clamd se cae a mitad de análisis, los archivos restantes quedan como error (sin reintento).
- Encabezado del Expander en tema oscuro con el fondo por defecto de Fluent (ajuste visual menor).
- Pantalla de ajustes (tema, idioma, exclusiones, límites): etapa 3. Hoy los ajustes del motor se cambian desde Análisis.

# Estado: ClamAV Sentinel

Actualizado: 13/12/2026 (TR-DEV-WK, Windows 11). Versión publicada: **0.1.2** (Windows).

Repositorio público: <https://github.com/tonyreeldev/clamav-sentinel>. El trabajo vive en la rama `etapa-2` (rama
por defecto hasta la fusión); `main` recibe las etapas 1 y 2 cuando estén probadas también en macOS y con OK.

## Etapa 1, núcleo (rama `etapa-1`, incluida en `etapa-2`)

Hecho: rutas por usuario, ajustes (guardado atómico, exportar/importar), español e inglés, exclusiones con comodines,
historial JSONL con bloqueo entre procesos, logs por operación; motor (localizar ClamAV, clamd propio con socket en
macOS y puerto verificado en Windows, firmas con freshclam, sesiones con pausa/detener, plan B con clamscan);
cuarentena ofuscada; interfaz adaptable con tema claro/oscuro (Panel general, Análisis, Cuarentena, Historial).

## Etapa 2, protección continua (rama `etapa-2`)

Hecho y **probado en Windows** el 12 y 13/12/2026 con el instalador:

- [x] Modo complemento/suite automático y alerta si el antivirus del equipo se apaga (Defender apagado y encendido).
- [x] Tiempo real (Descargas, Escritorio, adjuntos de Outlook, carpetas propias) con cuarentena automática por
      defecto y notificación «Amenaza bloqueada».
- [x] Unidades USB al conectarlas, en cola si llegan varias (memoria Ventoy con dos particiones).
- [x] Análisis programados con el Programador de tareas: con la app abierta y **con la app cerrada** (proceso sin
      ventana, clamd propio, notificación del resultado).
- [x] Bandeja, inicio con el sistema, instancia única, notificaciones, bienvenida.
- [x] Pantallas: Programador, Protección y ajustes, exclusiones, modo avanzado.
- [x] Firmas automáticas cada 4 h y actualización de la app desde las publicaciones de GitHub.
- [x] Instalador Inno Setup por usuario con ClamAV 1.5.5 incluido.
- [x] Revisión de código (13/12): 12 hallazgos importantes y 1 menor corregidos en 0.1.1 (fce6117).
- [ ] **macOS (lunes 14/12):** clonar el repo, rama `etapa-2`; `brew install clamav`; probar tiempo real, launchd,
      notificaciones, bandeja y empaquetado.
- [ ] Fusión de `etapa-1` y `etapa-2` a `main`, solo con OK del usuario; luego volver `main` la rama por defecto.

Pruebas automáticas: 696 en verde (Core 487, Platform 72, App 137).

## Conocido / siguientes etapas

- Hecho en 0.1.2: elegir tema e idioma en Protección y ajustes → Aplicación.
- Etapa 3 en Windows: panel de seguridad completo (Firewall, BitLocker, Windows Update), estadísticas, comparar con
  la v1.0.11 de ClamAV GUI, instalador firmado.
- Mensajes de la cuarentena del núcleo solo en español.
- Plan B (clamscan): pausa solo antes de arrancar y sin progreso archivo a archivo.
- Si clamd se cae a mitad de análisis, los archivos restantes quedan como error (sin reintento).
- Encabezado del Expander en tema oscuro con el fondo por defecto de Fluent.
- Futuro: complemento de Outlook clásico (solo si se usa), etapa 5 «Red y accesos» (solo Windows), etapa 4 Linux.

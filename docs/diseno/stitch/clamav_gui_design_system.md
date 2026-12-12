---
name: "ClamAV Sentinel UI"
description: "Sistema de diseño técnico y claro para ClamAV GUI en Windows con Avalonia UI, pensado tanto para usuarios generales como para administradores."
---

## Overview

**ClamAV Sentinel UI** combina la claridad y accesibilidad de una aplicación moderna de escritorio en Windows (Avalonia UI) con la precisión técnica que esperan quienes administran motores `clamd` y `freshclam`. La estética sigue un enfoque **Technical Grid** en modo claro: superficies limpias en tonos pizarra frío, bordes estructurales de 1px, jerarquía tipográfica marcada y paneles monoespaciados sutiles para rutas, hashes y registros de análisis.

El diseño prioriza una experiencia guiada en primer plano —estado de protección inmediato y acciones de análisis en un clic— mientras mantiene opciones avanzadas de ClamAV (`clamscan`, `clamd`, `freshclam`, exclusiones y parámetros CLI) accesibles mediante divulgación progresiva sin saturar la vista inicial.

## Colors

La paleta parte de un azul cobalto técnico (`primary`) para las acciones principales y la navegación activa, acompañado de un verde azulado (`secondary`) para telemetría del motor y acciones secundarias. Los estados de seguridad usan semántica estricta: verde bosque para protección activa, ámbar para advertencias o firmas desactualizadas, y carmesí para amenazas detectadas o errores críticos.

```yaml
colors:
  primary: "#0037B0"
  on-primary: "#FFFFFF"
  primary-container: "#DCE1FF"
  on-primary-container: "#001551"
  secondary: "#006A61"
  on-secondary: "#FFFFFF"
  secondary-container: "#B3FFF3"
  on-secondary-container: "#00201D"
  tertiary: "#7F2500"
  on-tertiary: "#FFFFFF"
  tertiary-container: "#FFDBCF"
  on-tertiary-container: "#390C00"
  success: "#15803D"
  on-success: "#FFFFFF"
  success-container: "#DCFCE7"
  on-success-container: "#14532D"
  warning: "#B45309"
  on-warning: "#FFFFFF"
  warning-container: "#FEF3C7"
  on-warning-container: "#78350F"
  error: "#BA1A1A"
  on-error: "#FFFFFF"
  error-container: "#FFDAD6"
  on-error-container: "#410002"
  background: "#F6F8FA"
  on-background: "#1A1B23"
  surface: "#F6F8FA"
  surface-dim: "#D9D9E5"
  surface-bright: "#FFFFFF"
  surface-container-lowest: "#FFFFFF"
  surface-container-low: "#F3F2FE"
  surface-container: "#EDEDF9"
  surface-container-high: "#E8E7F3"
  surface-container-highest: "#E2E1ED"
  on-surface: "#1A1B23"
  surface-variant: "#E0E1F4"
  on-surface-variant: "#434655"
  outline: "#747686"
  outline-variant: "#C4C5D7"
  inverse-surface: "#2E3039"
  inverse-on-surface: "#F0F0FB"
```

## Typography

Se utiliza una tríada tipográfica optimizada para interfaces técnicas de escritorio: **Archivo** aporta carácter geométrico y firmeza en títulos y cifras clave; **Lato** ofrece lectura cómoda en controles, tablas y descripciones; y **Source Code Pro** garantiza alineación tabular en rutas de Windows, versiones de firmas CVD, comandos de ClamAV y registros en vivo.

```yaml
typography:
  display-lg:
    fontFamily: "Archivo"
    fontSize: 36px
    fontWeight: 700
    lineHeight: 44px
    letterSpacing: -0.5px
  display-lg-mobile:
    fontFamily: "Archivo"
    fontSize: 28px
    fontWeight: 700
    lineHeight: 34px
    letterSpacing: -0.25px
  headline-lg:
    fontFamily: "Archivo"
    fontSize: 24px
    fontWeight: 600
    lineHeight: 30px
    letterSpacing: -0.25px
  headline-md:
    fontFamily: "Archivo"
    fontSize: 18px
    fontWeight: 600
    lineHeight: 24px
    letterSpacing: 0px
  title-md:
    fontFamily: "Archivo"
    fontSize: 15px
    fontWeight: 600
    lineHeight: 20px
    letterSpacing: 0px
  body-lg:
    fontFamily: "Lato"
    fontSize: 15px
    fontWeight: 400
    lineHeight: 22px
    letterSpacing: 0px
  body-md:
    fontFamily: "Lato"
    fontSize: 13px
    fontWeight: 400
    lineHeight: 19px
    letterSpacing: 0px
  body-sm:
    fontFamily: "Lato"
    fontSize: 12px
    fontWeight: 400
    lineHeight: 16px
    letterSpacing: 0px
  label-lg:
    fontFamily: "Lato"
    fontSize: 13px
    fontWeight: 700
    lineHeight: 18px
    letterSpacing: 0.1px
  label-sm:
    fontFamily: "Lato"
    fontSize: 11px
    fontWeight: 700
    lineHeight: 14px
    letterSpacing: 0.3px
  mono-md:
    fontFamily: "Source Code Pro"
    fontSize: 12px
    fontWeight: 500
    lineHeight: 18px
    letterSpacing: 0px
  mono-sm:
    fontFamily: "Source Code Pro"
    fontSize: 11px
    fontWeight: 400
    lineHeight: 16px
    letterSpacing: 0px
```

## Layout & Spacing

La aplicación de escritorio usa un marco persistente con riel lateral izquierdo de 240px y un área de trabajo principal fluida (optimizada para 1280px). La densidad es **Compact Technical**: rejilla de 12 columnas con canaletas de 16px y márgenes de 24px, manteniendo una escala estricta de 4px/8px para alinear tarjetas, filas de tabla y paneles de registro.

```yaml
spacing:
  gutter-xs: 4px
  gutter-sm: 8px
  gutter-md: 12px
  gutter-lg: 16px
  gutter-xl: 24px
  section: 32px
  page-margin: 24px
```

## Elevation & Depth

La jerarquía visual se construye mediante **capas tonales y divisores estructurales de 1px** (`outline-variant`), evitando sombras pesadas o desenfoques de cristal. El fondo base (`surface`) recibe contenedores principales en `surface-container-lowest` con borde de 1px, mientras que los paneles de consola, rutas o metadatos técnicos se hunden visualmente usando `surface-container` o `surface-container-low`.

## Shapes

El lenguaje de formas sigue una geometría técnica contenida: radios de 6px por defecto para botones, entradas y tarjetas operativas, 4px para etiquetas de estado y chips compactos, y 8px para contenedores principales de sección.

```yaml
rounded:
  sm: 4px
  DEFAULT: 6px
  md: 8px
  lg: 12px
  full: 9999px
```

## Motion & Micro-interaction

Las transiciones son secas y directas, propias de una herramienta nativa de Windows. Los cambios de estado en botones, interruptores y filas ocurren en 100ms; la apertura de paneles avanzados o modales de confirmación usa 200ms con desaceleración limpia. Se respeta `prefers-reduced-motion` y solo se animan opacidad, color y transformaciones.

```yaml
motion:
  state-change:
    duration: 100ms
    delay: 0ms
    timingFunction: ease-out
  surface-enter:
    duration: 200ms
    delay: 0ms
    timingFunction: cubic-bezier(0.2, 0, 0, 1)
  surface-exit:
    duration: 140ms
    delay: 0ms
    timingFunction: cubic-bezier(0.3, 0, 1, 1)
```

## Voice & Content Strategy

Toda la interfaz se redacta en **español claro y directo**, en modo imperativo o infinitivo funcional para acciones ("Iniciar análisis rápido", "Actualizar firmas", "Restaurar archivo", "Eliminar de cuarentena"). Se evitan tecnicismos innecesarios en la capa principal, pero se muestran con precisión en los detalles técnicos (`clamd.exe`, `freshclam`, `main.cvd`, `daily.cvd`, flags `--heuristic-alerts`).

- **Capitalización:** Tipo oración (*Sentence case*) en títulos, botones, pestañas y etiquetas.
- **Cifras y rutas:** Uso obligatorio de `tabular-nums` en contadores de archivos, porcentajes, tamaños en MB y marcas de tiempo (`DD/MM/YYYY HH:mm`).
- **Estados vacíos y errores:** Indican el motivo exacto y la acción recomendada (por ejemplo, si `clamd` está detenido, ofrecer "Iniciar servicio clamd").

## Components

Component implementations live as individual HTML sticker sheet files in
`components/`. Each file contains the canonical, styled HTML components with
`<!-- COMPONENT: name -->` comment markers. Read each file before use.

- **Badge** → `@components/badge.html` — `badge-numeric`, `badge-dot`
- **Button** → `@components/button.html` — `button-primary`, `button-icon`, `button-with-icon`
- **Card** → `@components/card.html` — `card-elevated`, `card-action`, `card-interactive`, `card-interactive-2`
- **Table** → `@components/table.html` — `table-standard`, `table-interactive`, `table-selectable`
- **Toggle** → `@components/toggle.html` — `toggle-standard`, `toggle-label`, `toggle-description`

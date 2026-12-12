# Especificaciones de Diseño: Icono "ClamAV Sentinel"

Este documento detalla la arquitectura visual, paleta cromática y elementos técnicos que componen el icono oficial diseñado para la aplicación de escritorio **ClamAV Sentinel** (Avalonia UI / Windows).

---

## 1. Concepto y Composición General

El diseño se basa en una estética de **ciberseguridad moderna y tecnología avanzada**, integrándose de forma nativa con el tema oscuro (Dark Mode) de la interfaz de la aplicación.

* **Formato:** Contenedor cuadrado con esquinas redondeadas (*Squircle* estilo Windows 11 / macOS) para garantizar legibilidad tanto en la barra de tareas como en el acceso directo del escritorio y dentro de la propia interfaz.
* **Perspectiva:** Frontal simétrica con profundidad 2.5D lograda mediante biseles metálicos, sombras paralelas y efectos de iluminación interna (*glow*).

---

## 2. Desglose de Capas y Elementos

### A. Contenedor Base (Fondo)
* **Forma:** Cuadrado de bordes suaves con un radio de esquina proporcional al 22% del tamaño total.
* **Acabado:** Superficie mate en tono azul pizarra muy oscuro, delimitada por un borde sutil de 1px en gris azulado que le otorga relieve sobre fondos oscuros.

### B. Escudo Exterior (Armadura)
* **Estructura:** Escudo heráldico moderno de líneas angulares y cortes geométricos de precisión.
* **Materialidad:** Aleación metálica cepillada en tonos gris acero y azul titanio, con biseles marcados que reflejan una fuente de luz superior.
* **Detalles Tech:** Cuatro nodos luminosos en los flancos superiores e inferiores acompañados de micro-ranuras de ventilación/circuito.

### C. Núcleo Central ("Sentinel Core")
* **Estructura Exterior:** Estrella hexagonal de puntas afiladas y geometría robusta que actúa como contenedor del núcleo.
* **Núcleo Interno:** Un hexágono tridimensional translúcido (estilo cristal/holograma) con una red interna de nodos conectados (malla poligonal) y un punto de luz central de alta intensidad que simboliza la vigilancia activa y el análisis heurístico.

### D. Trazados de Circuito (PCB)
* **Disposición:** Líneas de circuito impreso distribuidas radialmente desde el núcleo hacia los bordes interiores del escudo.
* **Elementos:** Pistas ortogonales y diagonales rematadas en nodos circulares, complementadas por arcos concéntricos de radar que refuerzan la idea de escaneo continuo.

---

## 3. Paleta de Colores Exacta

| Rol en el Diseño | Muestra | Código HEX | RGB |
| :--- | :--- | :--- | :--- |
| **Fondo Base (Contenedor)** | Dark Slate | `#19222E` | `rgb(25, 34, 46)` |
| **Borde del Contenedor** | Steel Border | `#364559` | `rgb(54, 69, 89)` |
| **Metal Oscuro (Sombras Escudo)** | Deep Titanium | `#2B3A4E` | `rgb(43, 58, 78)` |
| **Metal Claro (Biseles Escudo)** | Brushed Silver-Blue | `#7A94B8` | `rgb(122, 148, 184)` |
| **Acento Tecnológico (Circuitos)** | Electric Blue | `#1E90FF` | `rgb(30, 144, 255)` |
| **Brillo del Núcleo (Glow)** | Cyber Cyan | `#5CE1E6` | `rgb(92, 225, 230)` |
| **Punto Central (Máxima Luz)** | Pure Ice White | `#E0F7FA` | `rgb(224, 247, 250)` |

---

## 4. Recomendaciones de Implementación (Windows / Avalonia UI)

Para integrar correctamente este gráfico en tu proyecto de **Avalonia UI** y compilarlo como ejecutable de Windows:

1. **Archivo `.ico` (Para el ejecutable `.exe` y barra de tareas):**
   * Exporta la imagen recortando el margen exterior sobrante (dejando solo el *squircle* con fondo transparente).
   * Genera un archivo multi-resolución `app.ico` que contenga los siguientes tamaños: `16x16`, `24x24`, `32x32`, `48x48`, `64x64` y `256x256` píxeles.
2. **Archivo `.png` (Para la interfaz interna):**
   * Guarda una versión en `Assets/logo-sentinel.png` a `512x512` píxeles con fondo transparente para utilizarla en la esquina superior izquierda de la barra lateral (reemplazando el icono genérico actual).
3. **Configuración en `.csproj`:**
   ```xml
   <PropertyGroup>
     <ApplicationIcon>Assets\app.ico</ApplicationIcon>
   </PropertyGroup>
   ```
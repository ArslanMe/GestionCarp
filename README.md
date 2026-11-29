# GestionCarp

Aplicación de escritorio para Windows que sirve para **explorar carpetas, compartir su estructura y renombrar
archivos por lotes**, con soporte especial para series: los subtítulos se renombran a la vez que los capítulos
para que el reproductor los cargue solo.

## Funciones (fase 1)

### 🏠 Inicio
- Panel al abrir la app: espacio de cada disco (aviso si queda poco), carpetas recientes, búsqueda rápida y favoritas,
  estado de copias y vigilancia, etiquetas y últimas operaciones con deshacer.

### 📁 Explorador y exportar
- Árbol completo de cualquier carpeta, con tamaño, número de archivos y subcarpetas.
- Filtros: profundidad, mostrar u ocultar archivos, ocultos/sistema, carpetas a excluir (`.git; node_modules`)
  y tipos de archivo (`*.mkv; *.mp4`).
- Exportación en **texto (árbol)**, **Markdown**, **JSON**, **HTML** (página con carpetas plegables),
  **Excel** (.xlsx, una fila por elemento con filtros) y **Word** (.docx), con tamaños, fechas y totales opcionales.
  Botón **Copiar al portapapeles** y **Guardar como…**. Si seleccionas una subcarpeta, se exporta solo esa.
- **¿Qué ocupa más?**: barras con el porcentaje de cada carpeta y archivo, orden por tamaño, filtro de tamaño mínimo
  y estadísticas por tipo de archivo con los 25 archivos más grandes.
- **Mapa de bloques** (al estilo de WinDirStat): cada archivo es un rectángulo del tamaño que ocupa, coloreado por
  tipo y agrupado por carpetas; clic para seleccionarlo en el árbol, doble clic para acercarse.
- **Vista previa** de lo seleccionado (fotos, fotograma de vídeo, carátulas, texto y subtítulos) con su ficha:
  tamaño, fechas, resolución, duración, cámara…
- **🕓 Cambios en el tiempo**: guarda una instantánea en cada análisis y muestra qué es nuevo, qué se borró y qué
  creció o encogió desde la vez anterior (o desde la fecha que elijas).
- **Perfiles de exportación**: guarda combinaciones de formato y opciones (inventario en Excel, informe en Word…)
  y aplícalas con un clic.
- **Usar como plantilla**: lleva las carpetas a la pestaña *Crear carpetas* para repetir la estructura en otro sitio.

  ```
  Mi Serie/
  ├── Temporada 1/
  │   ├── Mi Serie - Cap01.mkv
  │   └── Mi Serie - Cap01.es.srt
  └── Temporada 2/
  ```

### ✏️ Renombrar (estilo ReNamer)
- Reglas encadenables con **vista previa en tiempo real**:
  - **Numerar**: `Mi Serie - Cap` + `01, 02, 03…` (inicio, incremento, cifras, al principio/final o
    sustituyendo el nombre, reinicio por carpeta para temporadas).
  - **Plantilla de series**: `{serie} - T{temp:00}E{ep:00} - {titulo}` → `Mi Serie - T01E05 - Piloto`.
    Detecta temporada y episodio en el nombre (o la temporada en carpetas como `Temporada 2`).
    Con **títulos reales** de TVMaze: `bb.S05E14.1080p.mkv` → `Breaking Bad - T05E14 - Ozymandias.mkv`.
  - **Limpiar nombres**: `[Grupo] Mi.Serie.S01E02.1080p.WEB-DL.x264-XYZ` → `Mi Serie S01E02`.
  - **Por contenido (metadatos)**: `{fecha:yyyy-MM-dd HH.mm.ss}` o `{pista:00} - {titulo}` con datos internos de
    fotos (EXIF de JPEG, PNG), música (MP3, FLAC, M4A), vídeo (MP4, MOV, MKV) y documentos (PDF, Word, Excel,
    PowerPoint, LibreOffice, EPUB): fecha, cámara, resolución, artista, álbum, duración, autor, páginas…
    Películas sin etiquetas: `The.Matrix.1999.1080p.BluRay.x264.mkv` → `The Matrix (1999) [1080p].mkv`.
    Alternativas: `{titulo|nombre}`.
  - **Reemplazar** (texto o expresión regular), **Insertar**, **Eliminar** (primeros/últimos caracteres,
    un tramo o todo lo que hay entre `[` `]`), **Mayúsculas/minúsculas**.
- **Presets**: guarda combinaciones de reglas con un nombre, cárgalas con un clic y expórtalas a un archivo
  para compartirlas. Incluye presets de ejemplo.
  - Cada regla puede aplicarse al nombre, a la extensión o a ambos.
- **Orden natural** (`cap2` antes que `cap10`) y reordenación manual.
- Detección de errores antes de tocar nada: nombres duplicados, caracteres no válidos en Windows, nombres
  reservados (`CON`, `NUL`…), archivos que ya existen, rutas demasiado largas.
- Renombrado seguro (intercambios `A↔B` incluidos): si algo falla, se revierte todo.
- **Deshacer**, también después de cerrar la aplicación (historial en `%LocalAppData%\GestionCarp`).
- **Subtítulos acompañantes**: al renombrar `serie.e1.mkv`, sus subtítulos `serie.e1.srt`,
  `serie.e1.es.srt` o `serie.e1.en.forced.ass` pasan a llamarse como el vídeo nuevo, conservando el idioma.

### 💬 Subtítulos
Para cuando los subtítulos tienen nombres distintos a los vídeos (por ejemplo, descargados aparte):
- Empareja **por número de episodio** (`S01E05`, `1x05`, `Cap 5`, `Capítulo 05`, `Episodio 5`, `Serie - 05`…)
  o **por orden** dentro de cada carpeta (cada idioma por separado).
- Renombra cada subtítulo como su vídeo: `Mi Serie - Cap05.mkv` → `Mi Serie - Cap05.es.srt`.
- Conserva o añade la etiqueta de idioma, y saca los subtítulos de carpetas `Subs` para dejarlos junto al vídeo.
- Puedes desmarcar los que no quieras tocar; también se puede deshacer.

### 🧱 Crear carpetas
- Pega un árbol (el que exporta GestionCarp), una lista con sangría, Markdown o JSON y se crea esa estructura
  dentro de la carpeta que elijas. Vista previa con lo que se creará, lo que ya existe y los nombres no válidos.
- Opcionalmente crea también los archivos (vacíos). Se puede **deshacer**: borra solo lo creado que siga vacío.

### ⚖️ Comparar carpetas
- Muestra qué está solo en A, solo en B y qué es distinto (por nombre y tamaño, también fecha, o contenido exacto).
- **Copia lo que falta** de una carpeta a otra sin sobrescribir nunca nada (se puede deshacer) y copia un informe.

### 👯 Duplicados
- Encuentra archivos idénticos por contenido en una o varias carpetas, aunque tengan otro nombre.
- Marca automáticamente las copias sobrantes (conservando la más antigua, la más reciente o la de ruta más corta)
  y las envía a la **Papelera de reciclaje**.

### 🔎 Buscar (al estilo de Everything)
- Resultados **instantáneos mientras escribes**: un índice de nombres de archivo (guardado en disco y actualizado
  solo con los avisos de Windows) permite filtrar cientos de miles de archivos en milisegundos.
- Sintaxis de Everything: espacio = Y, `|` = O, `!` = NO, `"frase"`, `*.mkv`, `\carpeta\`, `ext:`, `size:`, `dm:`,
  `folder:`, `file:`. Ignora mayúsculas y tildes.
- El mismo filtro en el árbol del Explorador y en la lista del Renombrador.
- Resalta en negrita lo que coincide. Indexa solas las **memorias USB y discos externos** al conectarlos (y deja de
  mostrarlos al desconectarlos).
- **Buscar dentro de documentos**: `doc:contrato`, `titulo:informe`, `autor:pérez` en PDF, Word, Excel, PowerPoint,
  LibreOffice y EPUB (título y autor, leídos en segundo plano).
- **Buscar en el contenido**: `contenido:alquiler` encuentra PDF, Word, Excel, PowerPoint, LibreOffice, EPUB, TXT y
  subtítulos por el texto de dentro (índice de palabras en segundo plano).
- **OCR**: con el reconocimiento de texto de Windows también se encuentran fotos de documentos, capturas y PDF
  escaneados (opción «Leer imágenes»), y la vista previa tiene «🔤 Leer texto» para copiar el texto de una imagen.
- **Etiquetas de colores** (clic derecho → 🏷 Etiquetas, también en el árbol del Explorador): se ven como puntos,
  siguen al archivo al renombrarlo o moverlo y se buscan con `tag:importante`.
- **Vista previa** del resultado seleccionado (👁 o Alt+P).
- **Favoritas** (⭐, Ctrl+D para guardar la búsqueda actual) e **historial** (🕘) de las últimas búsquedas.

### 🗂 Organizar
- Ordena archivos en carpetas por **año y mes** (con la fecha EXIF de las fotos), por **tipo**, **extensión**,
  **cámara** o **artista/álbum**, o con una plantilla propia como `{tipo}/{año}/{mes}`.
- Vista previa de adónde va cada archivo, mover o copiar, números ante nombres repetidos (`foto (2).jpg`), borrado
  opcional de carpetas vacías y **deshacer**.

### 👁 Vigilar carpetas
- Lo que llega a una carpeta (por ejemplo *Descargas*) se **renombra con un preset** y/o se **organiza** solo en
  subcarpetas, cuando termina de descargarse o copiarse (ignora `.crdownload`, `.part`…).
- Registro de actividad, «Procesar lo que ya hay», pausa y deshacer con Ctrl+Z.
- **Limpieza programada**: una vez al día avisa (o manda a la Papelera) lo que lleva N días sin usarse.
- Sigue vigilando desde la **bandeja del sistema** al cerrar la ventana, con avisos, y puede **iniciar con Windows**.

### 🧹 Limpiar
- **Limpieza guiada**: propone qué sobra en una carpeta, por categorías: duplicados (conserva el original), temporales,
  descargas a medias, comprimidos ya descomprimidos, instaladores, archivos grandes olvidados y carpetas vacías.
- Lo seguro viene marcado; el resto se revisa con la vista previa. Todo va a la **Papelera** (avisa en USB/red, donde
  Windows borra definitivamente).

### 🔄 Copias de seguridad
- Copia una carpeta a un disco externo y la pone al día **sola al conectarlo** (lo reconoce por nombre y tamaño,
  sea cual sea la letra). Solo copia lo nuevo o cambiado.
- Nunca pierde nada: lo borrado y las versiones anteriores se apartan en `_GestionCarp_borrados\fecha` del disco.
- Vista previa de lo que se copiará, progreso, cancelar y aviso en la bandeja.

### General
- **Atajos de teclado**: Ctrl+F, Ctrl+1…0, Alt+Inicio, Ctrl+D, Alt+P, Ctrl+O, F5, Ctrl+Enter, Ctrl+Z, Esc… (Ayuda → Atajos de teclado).
- **Menú contextual del Explorador** (opcional, *Archivo*): clic derecho en una carpeta → *GestionCarp* (explorar,
  renombrar, subtítulos, comparar, duplicados, crear carpetas) y en archivos → *Renombrar con GestionCarp*.
- **Tema claro, oscuro o según Windows** (menú *Ver*), con barra de título oscura.
- Interfaz en **español, inglés y portugués** (menú *Idioma*); el cambio es inmediato y se recuerda.
- **Buscar actualizaciones** (menú *Ayuda*): compara tu versión con la última publicada en GitHub y, si hay una
  nueva, la descarga, sustituye el programa y lo reinicia. Puede comprobarse automáticamente al iniciar.
- Ventana **Acerca de** con la versión instalada y el autor.
- **Guía de uso** integrada (menú *Ayuda* o tecla <kbd>F1</kbd>): se abre en el navegador sin conexión, en el
  apartado de la pestaña en la que estés y en el idioma elegido.
- La ventana se adapta al tamaño de la pantalla la primera vez y recuerda su tamaño y posición.

## Descargar

En **[Releases](https://github.com/ArslanMe/GestionCarp/releases/latest)** hay dos opciones:

- **`GestionCarp-Setup.exe` (recomendado)**: instalador en español, inglés o portugués. No pide permisos de
  administrador, crea el acceso en el menú Inicio (y en el escritorio si quieres) y se desinstala desde
  *Configuración → Aplicaciones*. Al desinstalar pregunta si borrar también tus ajustes.
- **`GestionCarp.exe` (portable)**: se abre directamente, sin instalar nada (por ejemplo, desde una memoria USB).

Las dos se actualizan solas desde *Ayuda → Buscar actualizaciones*.

### 🐧 Linux (vista previa)

- **`gestioncarp_x.y.z_amd64.deb`**: instalador para Ubuntu, Debian, Linux Mint y derivadas. Ábrelo con el
  instalador de software o ejecuta `sudo apt install ./gestioncarp_*.deb`. Aparece en el menú de aplicaciones y
  como comando `gestioncarp`.
- **`GestionCarp-x86_64.AppImage`**: portable para cualquier distribución. Dale permiso de ejecución
  (`chmod +x GestionCarp-x86_64.AppImage`) y ábrelo.

La versión de Linux (Avalonia) tiene **las 12 pestañas**: Inicio, Explorador, Renombrar, Subtítulos, Crear carpetas,
Comparar, Duplicados, Buscar (índice de la carpeta personal y de los discos montados en `/media`, `/run/media` y
`/mnt`), Organizar, Vigilar, Limpiar y Copias. Lo que se borra va a la papelera del escritorio (`gio trash`) y todo
se puede deshacer. También tiene bandeja del sistema e inicio con la sesión (Vigilar y Copias siguen funcionando
con la ventana cerrada), vista previa, mapa de bloques, estadísticas y cambios en el Explorador, etiquetas de colores
y búsqueda dentro de los documentos (`contenido:`, `titulo:`, `autor:`, `tag:`). Paquetes opcionales:
`tesseract-ocr` y `tesseract-ocr-spa` (OCR de fotos y PDF escaneados), `poppler-utils` y `ffmpeg` (miniaturas de
PDF y vídeo) y `libnotify-bin` (avisos del escritorio). Cada actualización de `main` publica una
versión nueva automáticamente. Requiere Windows 10 (1809) o Windows 11.

Si Windows muestra «Windows protegió su PC» (el programa no está firmado), pulsa
**Más información → Ejecutar de todas formas**.

## Compilar desde el código

Requiere el [SDK de .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) (la versión exacta está en `global.json`).

```bash
dotnet test
dotnet run --project src/GestionCarp.App        # Windows
dotnet run --project src/GestionCarp.Desktop    # Linux (o cualquier sistema)
```

## Estructura

| Proyecto | Contenido |
|---|---|
| `src/GestionCarp.Core` | Lógica sin interfaz: análisis y exportación del árbol, reglas, planificador, ejecutor con deshacer, emparejado de subtítulos. |
| `src/GestionCarp.App` | Interfaz WPF para Windows (MVVM). |
| `src/GestionCarp.Desktop` | Interfaz multiplataforma (Avalonia) para Linux; irá sustituyendo a la de WPF. |
| `packaging/linux` | Script que crea el AppImage y el .deb. |
| `installer` | Instalador de Windows (Inno Setup). |
| `tests/GestionCarp.Core.Tests` | Pruebas automáticas de la lógica. |


## Autor y licencia

Creado por **Raudel Camacho** · © 2026 Raudel Camacho

Publicado con la [licencia MIT](LICENSE): puedes usar, copiar, modificar y distribuir el programa libremente,
siempre que se conserve el aviso de copyright y de licencia.

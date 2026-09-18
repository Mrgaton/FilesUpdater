# 01. Visión General de la Arquitectura

## 1. El Problema Actual: Bloques Fijos y Descargas Ineficientes

En la versión actual de `FilesUpdater`, la división de archivos se realiza por **bloques fijos estáticos** (`Utils.ChunkSize = (99 * 1024 * 1024) + ((1024 / 2) * 1024)` ≈ 99.5 MB):

```
Archivo V1: [  Chunk 0 (99.5 MB)  ][  Chunk 1 (99.5 MB)  ][  Chunk 2 (99.5 MB)  ]
              |                      |                      |
            (Inserta 1 KB al inicio de Chunk 0)
              ↓                      ↓                      ↓
Archivo V2: [  Chunk 0 (Modificado) ][  Chunk 1 (Desplazado)][  Chunk 2 (Desplazado)]
            --> ¡TODOS los chunks subsecuentes cambian de hash y deben descargarse!
```

### Consecuencias:
1. **Efecto Desplazamiento (Boundary Shift)**: Una pequeña actualización en los primeros megabytes de un paquete de texturas o binario invalida el 100% de los chunks posteriores.
2. **Reescritura Masiva en Disco**: Para actualizar un juego de 80 GB, el cliente a menudo termina sobrescribiendo o duplicando decenas de gigabytes de archivos temporales.
3. **Pérdida de Ancho de Banda**: Si se corrigen 50 KB en un chunk de 99.5 MB, el usuario descarga 99.5 MB completos.

---

## 2. El Nuevo Paradigma: Content-Defined Chunking (CDC)

En lugar de cortar a intervalos rígidos de bytes, **CDC (Content-Defined Chunking)** inspecciona los datos con una función hash rodante (Rolling Gear Hash):

```
                         Ventana deslizante byte a byte
                     [  b0  b1  b2  b3 ... bn  ]  --> Gear Hash
                                                         ↓
                                              ¿Coincide con máscara?
                                              /                    \
                                            SÍ                      NO
                                            ↓                        ↓
                                    ¡Límite de Chunk!        Avanzar al siguiente byte
```

### Características de Rolling Gear Hash en FilesUpdater:
- **FastCDC Normalizado**: Utiliza dos máscaras de bits (`_hardMask` y `_easyMask`) para forzar que los chunks se mantengan cerca del tamaño promedio deseado (ej. 128 KB o 256 KB), evitando tanto fragmentos minúsculos como chunks excesivamente grandes.
- **Alineación por Sectores**: Límites alineados con sectores de disco (16 KB o 4 KB), lo cual permite operaciones de I/O directas (Zero-Copy / Direct I/O / Block Cloning).
- **Invarianza ante Inserciones**: Si se insertan o borran bytes en un archivo:
  - Solo el chunk local que contiene la modificación cambia de hash.
  - Los chunks anteriores y posteriores conservan exactamente el mismo hash y offset relativo de contenido.

---

## 3. Deduplicación Global (Intra e Inter-Archivos)

Al generar los chunks con CDC, el hash del contenido del chunk (XXH3-64 o XXH3-128) se convierte en su identificador único (Content-Addressed Storage - CAS):

1. **Intra-Archivo**: Texturas repetidas, ceros de padding, estructuras repetitivas dentro del mismo archivo `.pak` se guardan una sola vez.
2. **Inter-Archivos**: Si `game_part1.pak` y `game_part2.pak` comparten librerías, animaciones o modelos, el chunk solo se sube al CDN una vez.
3. **Inter-Versiones**: Al actualizar de V1 a V2, el 90-98% de los chunks de un juego son idénticos a los de la versión previa.

---

## 4. El Dilema de Compresión Zstandard y la Solución Dual

### El Dilema Técnico
- **Zstandard con Chunks Pequeños (128 KB)**:
  - Zstandard obtiene ratios de compresión excepcionales (60-80% de reducción en juegos) gracias a su ventana de coincidencia amplia (`WindowLog2 = 26-27`, es decir, 64 MB a 128 MB) y al emparejamiento a larga distancia (**LDM - Long Distance Matching**).
  - Si comprimimos individualmente chunks de 128 KB, el compresor "olvida" el contexto cada 128 KB: no puede encontrar similitudes entre assets situados a varios megabytes de distancia. La tasa de compresión cae en picado (solo 20-35%).
  - Además, descargar 50 GB en 400.000 peticiones HTTP individuales colapsa la pila de red y el CDN por overhead de cabeceras y TCP/TLS.
- **Zstandard con Chunks Gigantes (99 MB - 128 MB)**:
  - Compresión máxima, pocas peticiones HTTP, saturación perfecta del ancho de banda en descargas en frío.
  - Pero si un parche modifica solo 200 KB dentro de un chunk gigante, el usuario debe descargar los 128 MB enteros.

### La Solución: Arquitectura de Compresión Dual

El sistema genera **dos representaciones del juego en el CDN**, vinculadas por el mismo catálogo de chunks CDC:

```mermaid
graph TD
    A[Archivos Originales del Juego] --> B[Segmentador CDC Rolling Gear Hash]
    B --> C[Catálogo de Chunks Únicos CDC ~128 KB]
    
    C --> D[CAPA 1: Super-Chunks / Bundles 60-128 MB]
    C --> E[CAPA 2: Chunks CDC Individuales ~128 KB]
    
    D --> D1[Zstandard Nivel Alto<br/>WindowLog=27 + LDM<br/>Máxima Compresión]
    E --> E1[Zstandard Individual / CAS<br/>Descarga Quirúrgica<br/>Mínimo Payload]
    
    D1 --> F[(Almacenamiento CDN / Servidor)]
    E1 --> F
```

1. **Capa 1 (Cold / Super-Chunks de 60 a 128 MB)**:
   - Los archivos se empaquetan en super-chunks continuos de 60 a 128 MB.
   - Se comprimen con Zstandard a nivel alto con ventana completa de 128 MB y LDM activado.
   - Diseñado para: **Instalaciones limpias (descargas desde cero)** o archivos donde la tasa de cambio es tan alta (> 20-30%) que sale más rentable descargar el bloque grande comprimido.
2. **Capa 2 (Warm / Incremental / Chunks CDC individuales de ~128 KB)**:
   - Cada chunk CDC único se comprime individualmente con Zstd (o se almacena en un packfile con indexación de rangos de bytes HTTP).
   - Diseñado para: **Actualizaciones progresivas (deltas)** y **reparación selectiva de chunks dañados**.

---

## 5. Matriz de Decisión del Cliente

Cuando el cliente `FilesUpdater` verifica el juego, no elige ciegamente un método: ejecuta una evaluación de coste por archivo y por super-chunk:

| Situación en el Cliente | Acción Seleccionada | Beneficio |
| :--- | :--- | :--- |
| **Instalación desde cero** (Archivo no existe localmente) | Descarga **Super-Chunks (60–128 MB)** | Máxima velocidad de descarga, compresión Zstandard máxima, saturación de red. |
| **Actualización ligera** (Archivo existe, faltan < 20% de chunks CDC) | Descarga **Chunks CDC individuales** que faltan | Ahorro extremo de datos (se descargan solo unos pocos megabytes en vez de gigabytes). |
| **Actualización pesada** (Archivo existe, pero cambió > 30% del contenido) | Descarga **Super-Chunks** correspondientes | Menor tiempo total de CPU y red que descargar miles de fragmentos pequeños. |
| **Verificación / Archivo Dañado** (Se detecta corrupción en un bloque de 128 KB) | Descarga **Chunk CDC individual específico** | Reparación instantánea sin volver a descargar el archivo de 100 MB. |

---

## 6. Actualizaciones Progresivas In-Place (Sin Reescribir)

El cliente incorpora un motor de reubicación y parcheo in-place que actualiza los archivos del juego en su misma ubicación en disco:

1. **Mapeo de Bloques Existentes**: El cliente escanea el archivo local y descubre en qué offsets se encuentran los chunks que la nueva versión necesita.
2. **Generación del Plan de Reubicación (DAG)**:
   - Chunks que cambian de offset dentro del mismo archivo.
   - Chunks que provienen de otros archivos locales (Cross-File Reuse).
   - Chunks nuevos descargados del CDN.
3. **Resolución Topológica y Evacuación**:
   - Si el chunk A debe moverse al offset de B antes de que B se mueva, el motor detecta el ciclo mediante ordenación topológica y evacúa temporalmente B a memoria o a un buffer de disco.
4. **Aceleración por Sistema de Archivos**:
   - **Windows ReFS**: Clona extents sin mover datos físicos (`FSCTL_DUPLICATE_EXTENTS_TO_FILE`).
   - **Linux**: Inserta/colapsa rangos (`FALLOC_FL_INSERT_RANGE` / `COLLAPSE_RANGE`).
   - **Fallback genérico**: Sobrescritura en el mismo archivo sin necesidad de espacio libre extra para duplicar el archivo entero.

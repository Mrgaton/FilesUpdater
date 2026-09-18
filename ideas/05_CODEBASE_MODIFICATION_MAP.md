# 05. Mapa Exhaustivo de Modificaciones del Código

Este documento desglosa **cada archivo, clase y método** que debe modificarse o crearse en la solución para implementar el nuevo sistema de CDC, compresión dual y actualizaciones in-place.

---

## 🗺️ Resumen por Proyectos

```
FilesUpdater.sln
│
├── FilesCompiler/             # Modificaciones del compilador y empaquetador
│   ├── Compiler.cs            --> [MODIFICAR] Implementar pipeline dual (Bundles + Chunks CDC)
│   ├── RollingGearHash.cs     --> [MODIFICAR] Exponer chunker por stream y agrupación de bundles
│   ├── CdcDedupAnalyzer.cs    --> [MODIFICAR] Compartir estructuras de hash con FilesUpdaterLib
│   ├── ChunkedViewStream.cs   --> [MODIFICAR] Soportar offsets y longitudes variables
│   └── Program.cs             --> [MODIFICAR] Nuevos flags CLI (--bundle-size, --dual, etc.)
│
├── FilesUpdaterLib/           # Núcleo compartido (Librería de actualización y cliente)
│   ├── Structures/
│   │   └── ConfigStructure.cs --> [MODIFICAR] Soporte Manifest V2 (Magic, Chunks CDC, Bundles)
│   ├── Helper/
│   │   ├── InPlaceRelocationEngine.cs --> [MODIFICAR] Soporte multi-archivo (Cross-File Moves)
│   │   ├── FileBlockEngine.cs         --> [MODIFICAR] Detección de ReFS / fallocate por volumen
│   │   ├── ChunkedWriterHelper.cs     --> [MODIFICAR] Escritura de chunks CDC a offsets variables
│   │   └── Utils.cs                   --> [MODIFICAR] Rutas de bundles/, chunks/, constantes V2
│   ├── FilesChecker.cs        --> [MODIFICAR] Integración de Matriz de Decisión y parcheo in-place
│   └── ServerHelper.cs        --> [MODIFICAR] Descarga de super-chunks y chunks CDC individuales
│
├── FilesUpdater/              # Launcher y Frontend Photino
│   ├── Program.cs             --> [MODIFICAR] Soporte de reporte de progreso en dos etapas
│   └── WebUI.cs               --> [MODIFICAR] Estados visuales (Reubicando, Parcheando in-place)
│
└── FilesTests/                # Pruebas unitarias y de integración
    └── Program.cs             --> [MODIFICAR] Suites de prueba para V2, Dual Compression e In-Place
```

---

## 1. Proyecto `FilesUpdaterLib` (El Núcleo)

### 📄 `FilesUpdaterLib/Structures/ConfigStructure.cs`
**Estado actual**: Soporta `Version = 1` con `ChunkSize` fijo e información básica de archivo (`FileStruct`: Hash, Size, LastModified).  
**Cambios necesarios**:
- [ ] **Añadir soporte para Manifest V2**:
  - Crear clase `ConfigStructureV2` y tipos relacionados:
    - `CdcChunkDescriptor`: `ulong Hash`, `int UncompressedLength`, `int CompressedLength`, `uint Crc32C`.
    - `SuperChunkBundleDescriptor`: `uint BundleId`, `ulong Hash`, `long CompressedSize`, `long UncompressedSize`, `uint ChunkStartIndex`, `ushort ChunkCount`.
    - `FileDescriptorV2`: `ulong FullHash`, `long Size`, `long? LastModified`, `uint[] ChunkIndices`, `uint[] BundleIds`.
- [ ] **Modificar métodos `Encode` y `Decode`**:
  - Leer primeros 4 bytes: si coinciden con Magic `FUPD` (0x44505546), invocar decodificador V2 (`DecodeV2`).
  - Si el primer byte es `0x01` (formato legado), mantener compatibilidad hacia atrás mediante `DecodeV1`.
- [ ] **Serialización optimizada de enteros (VarInt / LEB128)**:
  - Implementar métodos de extensión para `BinaryReader` y `BinaryWriter` (`WriteVarUInt32`, `ReadVarUInt32`, `WriteVarInt64`, `ReadVarInt64`) para reducir el tamaño del manifest al almacenar miles de índices de chunks.

---

### 📄 `FilesUpdaterLib/Helper/Utils.cs`
**Estado actual**: Define constantes estáticas como `Utils.ChunkSize = ~99.5 MB`, extensiones `.upack`, `.uprog`.  
**Cambios necesarios**:
- [ ] **Nuevas constantes y rutas**:
  - `DefaultCdcTargetSize = 128 * 1024` (128 KB promedio).
  - `DefaultBundleSize = 64 * 1024 * 1024` (64 MB objetivo para super-chunks).
  - `BundlesFolder = "bundles"` (subcarpeta de super-chunks).
  - `ChunksFolder = "chunks"` (subcarpeta de chunks CDC individuales).
  - `CdcChunkExtension = ".czst"` (extensión de chunks individuales comprimidos).
  - `ManifestMagic = 0x44505546` (`FUPD`).
  - `ManifestVersion2 = 2`.
- [ ] **Métodos de utilidad para nombres y rutas**:
  - `GetBundleFileName(uint bundleId)` -> `b_{bundleId:D6}.upack`.
  - `GetCdcChunkRelativePath(ulong chunkHash)` -> `{chunkHash:x16}.Substring(0, 2)/{chunkHash:x16}.czst`.

---

### 📄 `FilesUpdaterLib/Helper/InPlaceRelocationEngine.cs`
**Estado actual**: Implementa ordenación topológica DAG y evacuación en memoria para movimientos de chunks dentro de un mismo archivo.  
**Cambios necesarios**:
- [ ] **Soporte para Movimientos Cross-File (Inter-Archivos)**:
  - Extender `ChunkMove` para incluir opcionalmente un `SourceHandle` o `SourceFilePath`:
    `public readonly record struct ChunkMove(string? SourceFilePath, long SourceOffset, long TargetOffset, long Length);`
  - Si un chunk nuevo en `pakchunk2.pak` ya existía en `pakchunk1.pak`, el motor debe poder leerlo directamente desde `pakchunk1.pak` sin descargarlo de la red.
- [ ] **Integración con `FileBlockEngine`**:
  - Cuando los offsets de origen y destino están alineados a sectores (4 KB / 16 KB) y el sistema de archivos soporta ReFS Block Cloning, delegar el movimiento a `FileBlockEngine.DuplicateExtents` para ejecución instantánea sin I/O de bytes.

---

### 📄 `FilesUpdaterLib/Helper/FileBlockEngine.cs`
**Estado actual**: Wrappers de `FALLOC_FL_INSERT_RANGE`, `FSCTL_DUPLICATE_EXTENTS_TO_FILE`, `FSCTL_SET_SPARSE`.  
**Cambios necesarios**:
- [ ] **Detección de capacidades del sistema de archivos**:
  - Crear método `GetFileSystemCapabilities(string path)` que determine si la ruta soporta:
    - `SupportsBlockCloning` (ReFS en Windows o btrfs/XFS en Linux).
    - `SupportsSparseFiles` (NTFS/ext4).
    - `SupportsFallocateRange` (Linux ext4/XFS).
- [ ] **Método unificado de transferencia rápida de extents**:
  - `TryCloneOrMoveRange(SafeFileHandle source, SafeFileHandle target, long srcOffset, long dstOffset, long length)` -> Devuelve `true` si se ejecutó a nivel de metadatos (Zero-Copy), o `false` para indicar que se requiere copia manual.

---

### 📄 `FilesUpdaterLib/Helper/ChunkedWriterHelper.cs`
**Estado actual**: Asume offsets fijos calculados como `chunkIndex * chunkSize`.  
**Cambios necesarios**:
- [ ] **Soporte de escritura a offsets arbitrarios**:
  - Permitir registrar escrituras pasando `(long targetOffset, ReadOnlySpan<byte> data)` en lugar de un índice de chunk rígido.
- [ ] **Tracking de progreso por bytes/chunks CDC**:
  - Reemplazar el `BitMapStorage` basado en índices secuenciales fijos por un tracking basado en `CdcChunkId` completados o rangos de bytes confirmados.

---

### 📄 `FilesUpdaterLib/ServerHelper.cs`
**Estado actual**: Descarga chunks fijos vía `relativePath.{chunk}.upack`.  
**Cambios necesarios**:
- [ ] **Descarga de Super-Chunks (Capa 1)**:
  - `DownloadBundleStreamAsync(uint bundleId, CancellationToken ct)`: Descarga `bundles/b_{bundleId:D6}.upack` desde el CDN.
  - Streaming directo con descompresión Zstandard de alto rendimiento (`ZstandardStream`).
- [ ] **Descarga de Chunks CDC Individuales (Capa 2)**:
  - `DownloadCdcChunkAsync(ulong chunkHash, CancellationToken ct)`: Descarga `chunks/{hash[0..2]}/{hash}.czst`.
  - `DownloadCdcChunksBatchAsync(...)`: Descarga paralela de múltiples chunks pequeños mediante `Parallel.ForEachAsync` reutilizando conexiones HTTP/2 o HTTP/3 ya negociadas.
- [ ] **Soporte de Cabeceras HTTP Range**:
  - Si los chunks CDC se almacenan empaquetados en `.cpack`, implementar `GetChunkByteRangeAsync(string packUrl, long offset, int length, CancellationToken ct)` con la cabecera `Range: bytes={offset}-{offset+length-1}`.

---

### 📄 `FilesUpdaterLib/FilesChecker.cs`
**Estado actual**: Compara hashes y tamaños; si difieren, descarga el archivo completo o sus chunks de 99.5 MB con `DownloadFileWithRetryAsync`.  
**Cambios necesarios**:
- [ ] **Integración de Manifest V2**:
  - Parsear la lista de `UniqueChunks`, `Bundles` y `Files` en formato V2.
- [ ] **Implementar la Matriz de Decisión**:
  - Para cada archivo modificado:
    - Si el archivo no existe localmente -> **Modo Cold**: Descargar los super-chunks correspondientes (`Bundles`).
    - Si el archivo existe localmente:
      - Escanear rápidamente los bloques del archivo local.
      - Calcular porcentaje de reutilización (Reusability Ratio).
      - Si Reusability > 70% (parche incremental) -> **Modo In-Place Warm**: Descargar únicamente los chunks CDC faltantes y ejecutar `InPlaceRelocationEngine`.
      - Si Reusability < 70% (archivo reescrito casi en su totalidad) -> **Modo Cold**: Descargar super-chunks.
- [ ] **Flujo de Parcheo In-Place**:
  - Reemplazar la sobreescritura directa por el ciclo de 6 pasos documentado en `04_IN_PLACE_UPDATE_AND_PATCHING.md`.

---

## 2. Proyecto `FilesCompiler` (El Empaquetador)

### 📄 `FilesCompiler/RollingGearHash.cs`
**Estado actual**: Implementa `Roll`, `IsBoundary`, `AnalyzeProject`, `AnalyzeFiles`.  
**Cambios necesarios**:
- [ ] **Método de segmentación en streaming**:
  - Crear `SegmentStreamAsync(Stream stream, Func<ChunkBoundary, Task> onChunkFound, CancellationToken ct)` para procesar archivos de cualquier tamaño sin cargarlos completos en RAM.
- [ ] **Generador de Bundles (Super-Chunks)**:
  - Crear método `GroupChunksIntoBundles(IReadOnlyList<FileChunkResult> files, long targetBundleSize)` que agrupe los chunks de forma contigua para la capa de descarga fría.

---

### 📄 `FilesCompiler/Compiler.cs`
**Estado actual**: Contiene `StreamCompressAndHashFile`, comprime cada chunk fijo a `filePath.{chunk}.upack`.  
**Cambios necesarios**:
- [ ] **Reemplazar completamente `StreamCompressAndHashFile` por el Pipeline Dual**:
  - **Paso 1 (CDC Analysis)**: Procesar todos los archivos con `RollingGearHash`.
  - **Paso 2 (Deduplication & Cataloging)**: Construir la tabla de chunks únicos, descartando duplicados idénticos en memoria.
  - **Paso 3 (Bundle Generation - Capa 1)**:
    - Agrupar secuencias de datos en super-chunks de 64-128 MB.
    - Comprimir cada bundle con Zstandard (`Quality = 16`, `WindowLog2 = 27`, `EnableLongDistanceMatching = true`).
    - Guardar en `outputPath/bundles/b_{bundleId:D6}.upack`.
  - **Paso 4 (CDC Chunk Generation - Capa 2)**:
    - Comprimir cada chunk único individualmente con Zstandard (`Quality = 9`, `WindowLog2 = 18`).
    - Guardar en `outputPath/chunks/{hash[0..2]}/{hash}.czst`.
  - **Paso 5 (Manifest Generation)**:
    - Instanciar `ConfigStructureV2`.
    - Llenar tablas de Chunks, Bundles y Archivos.
    - Serializar en `outputPath/snapshot.upack` y firmar con la clave ECDSA P-256.

---

### 📄 `FilesCompiler/ChunkedViewStream.cs`
**Estado actual**: Solo permite crear vistas sobre bloques de tamaño fijo `chunkIndex * chunkSizeBytes`.  
**Cambios necesarios**:
- [ ] Extender constructor para aceptar `(Stream rootStream, long startOffset, long length, bool leaveOpen = true)` para adaptarse a cualquier chunk CDC o super-chunk arbitrario.

---

### 📄 `FilesCompiler/Program.cs`
**Estado actual**: Parsea comandos `compile`, `analyze-cdc`.  
**Cambios necesarios**:
- [ ] **Nuevas opciones CLI**:
  - `--bundle-size <MB>`: Configurar el tamaño de los super-chunks (por defecto 64 o 128 MB).
  - `--cdc-target <KB>`: Configurar el tamaño promedio de los chunks CDC (por defecto 128 KB).
  - `--skip-cdc-chunks`: Opción para generar solo super-chunks si no se desean parches incrementales finos.
  - `--skip-bundles`: Opción para generar solo chunks CDC (útil en parches pequeños donde no hace falta regenerar los super-chunks).

---

## 3. Proyecto `FilesUpdater` (Interfaz de Usuario)

### 📄 `FilesUpdater/WebUI.cs` y `FilesUpdater/Program.cs`
**Estado actual**: Reporta `Checking`, `Fixing`, `Downloaded / Total`.  
**Cambios necesarios**:
- [ ] **Estados de progreso detallados**:
  - Añadir eventos y reportes específicos:
    - `"Analizando diferencias locales (CDC)..."`
    - `"Descargando paquete de instalación (Super-Chunk {id})..."`
    - `"Descargando parche incremental ({done}/{total} chunks)..."`
    - `"Reubicando datos en disco (In-Place Relocation)..."`
    - `"Verificando integridad final..."`
- [ ] Evitar mostrar que se descargan "100.000 archivos" cuando se actualizan chunks pequeños: agrupar la métrica visual en **Megabytes transferidos** y **Megabytes reconstruidos en disco**.

---

## 4. Proyecto `FilesTests` (Validación y Pruebas)

### 📄 `FilesTests/Program.cs`
**Cambios necesarios**:
- [ ] **Test Suite 5: Serialización y Firma de Manifest V2**:
  - Probar codificación binaria, decodificación, compresión VarInt y verificación de firma ECDSA con claves generadas en test.
- [ ] **Test Suite 6: Compresión Dual y Consistencia**:
  - Comprimir un directorio de prueba con el pipeline dual.
  - Descomprimir los Super-Chunks (Capa 1) y reconstruir los archivos.
  - Descomprimir los Chunks CDC individuales (Capa 2) y reconstruir los archivos.
  - Verificar que ambos métodos producen **archivos idénticos byte a byte**.
- [ ] **Test Suite 7: Parcheo In-Place sin Reescritura**:
  - Crear archivo de 500 MB en disco temporal.
  - Modificar un bloque de 16 KB en medio del archivo e insertar 32 KB.
  - Ejecutar el motor de actualización in-place con la Capa 2.
  - Verificar que el archivo final coincide con la versión objetivo y que la cantidad de bytes escritos en disco fue mínima (sin duplicar los 500 MB).

---

## 🚀 Fases de Implementación Recomendadas

| Fase | Tareas Clave | Dependencias |
| :--- | :--- | :--- |
| **Fase 1: Estructuras y Manifest V2** | `ConfigStructureV2.cs`, métodos VarInt, serialización/deserialización binaria y compatibilidad hacia atrás. | Ninguna |
| **Fase 2: Compilador Dual (FilesCompiler)** | Refactorizar `Compiler.cs`, generar `bundles/` (60-128 MB con Zstd LDM) y `chunks/` (CDC ~128 KB). | Fase 1 |
| **Fase 3: Cliente de Red (ServerHelper)** | Implementar descarga de bundles (`.upack`) y chunks CDC (`.czst`), conexión multiplexada. | Fase 1, 2 |
| **Fase 4: Motor In-Place y FilesChecker** | Integrar `InPlaceRelocationEngine` y `FileBlockEngine` en `FilesChecker` con la matriz de decisión. | Fase 3 |
| **Fase 5: UI, Tests y Optimización** | Actualizar `WebUI.cs`, ejecutar test suites completas en `FilesTests` y afinar umbrales de decisión. | Fase 4 |

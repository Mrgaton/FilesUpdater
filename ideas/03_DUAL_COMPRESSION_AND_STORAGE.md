# 03. Compresión Dual y Almacenamiento Zstandard

## 1. Fundamentos Técnicos: ¿Por qué Compresión Dual?

La compresión moderna con **Zstandard (zstd)** es uno de los algoritmos más eficientes del mundo para videojuegos, pero su eficacia depende críticamente del tamaño del bloque que se le entrega:

| Parámetro | Chunks Pequeños CDC (~128 KB) | Super-Chunks Bundles (60–128 MB) |
| :--- | :--- | :--- |
| **Ventana de deslizamiento (WindowLog2)** | 17 (128 KB) | 26–27 (64 MB – 128 MB) |
| **Long Distance Matching (LDM)** | Inútil (no hay distancia que recorrer) | **Activo** (detecta patrones a decenas de MB) |
| **Ratio de compresión típico en juegos** | 20% – 35% de ahorro | **55% – 75% de ahorro** |
| **Overhead de red en descarga limpia** | Muy alto (cientos de miles de peticiones HTTP) | **Óptimo** (pocos streams continuos a máxima velocidad) |
| **Costo de actualizar 50 KB cambiados** | **50–128 KB de descarga** | Obliga a descargar 60–128 MB si no hay dualidad |

### La Solución de Compresión Dual
El compilador genera **ambas capas** a partir del mismo desglose de chunks CDC:

```
                      Archivos del Juego (ej. 60 GB)
                                   ↓
                   Segmentación CDC Rolling Gear Hash
               (Alineado a 16 KB, promedio 128 KB o 256 KB)
                                   ↓
             ┌─────────────────────┴─────────────────────┐
             ↓                                           ↓
    CAPA 1: SUPER-CHUNKS                       CAPA 2: CHUNKS CDC
       (Descarga Fría)                           (Descarga Parche)
             ↓                                           ↓
   Agrupación secuencial                      Deduplicación global
   en bloques de 64-128 MB                    y compresión individual
             ↓                                           ↓
   Zstandard WindowLog=27                     Zstandard WindowLog=17
   + LDM + Nivel 15-19                        Nivel 7-12
             ↓                                           ↓
   `bundles/b_000123.upack`                   `chunks/a1/a1b2c3d4.czst`
   (Para instalaciones limpias)               (Para actualizaciones quirúrgicas)
```

---

## 2. Capa 1: Super-Chunks (Cold Downloads / 60–128 MB)

### Propósito
Permitir que los usuarios que descargan el juego por primera vez (o que actualizan un archivo cuya estructura cambió drásticamente) obtengan el **máximo ratio de compresión posible de Zstandard** y la **máxima velocidad de red**, reduciendo el tamaño total de descarga a la mitad o un tercio en comparación con chunks pequeños.

### Algoritmo de Empaquetado
1. Los archivos se ordenan de forma determinista (orden alfabético por directorio o agrupados por tipo de extensión similar para maximizar la redundancia que Zstd puede comprimir).
2. Se leen chunks CDC continuos hasta acumular el tamaño objetivo de super-chunk (ej. **64 MB** o **128 MB** sin comprimir).
3. El super-chunk se comprime mediante `ZstandardStream`:

```csharp
var options = new ZstandardCompressionOptions
{
    Quality = 16,                             // Nivel de compresión alto
    AppendChecksum = true,                    // Checksum XXH64 nativo en frame Zstd
    EnableLongDistanceMatching = true,        // LDM activado para repeticiones lejanas
    WindowLog2 = 27,                          // 128 MB de ventana de contexto
    TargetBlockSize = 131072,                 // Bloques internos de 128 KB
};
```

4. El archivo resultante se guarda en la carpeta de salida como:
   `bundles/b_{bundleId:D6}.upack` (ej. `bundles/b_000042.upack`).
5. En el `Manifest V2`, se registra el `BundleId`, el rango de chunks CDC que contiene, y su hash de verificación.

---

## 3. Capa 2: Chunks CDC Individuales (Incremental Updates / Hotfixes)

### Propósito
Permitir que los usuarios que ya tienen el juego instalado descarguen **únicamente los fragmentos de 128 KB que realmente cambiaron**, sin verse obligados a descargar un super-chunk de 128 MB por unas pocas modificaciones menores de código, configuraciones o texturas.

### Algoritmo de Compresión de Chunks CDC
1. Para cada chunk único identificado por `RollingGearHash`:
   - Se calcula su hash de contenido (XXH3-64 o XXH3-128).
   - Si el chunk ya existe en el repositorio de compilaciones anteriores, se reutiliza sin recompilar (Build Incremental).
2. Si es un chunk nuevo:
   - Se comprime individualmente con Zstandard (modo balanceado, `WindowLog2 = 17-18`, nivel 9-12).
   - Se calcula su CRC32C.
3. Se almacena en la estructura jerárquica de chunks:
   `chunks/{hash[0..2]}/{hash}.czst`
   *(La subdivisión en carpetas de 2 caracteres evita problemas de límites de archivos por carpeta en sistemas de archivos NTFS/ext4).*

---

## 4. Estrategia de Almacenamiento en CDN y Costes

### ¿Duplica esto el espacio en el servidor/CDN?
- Supongamos un juego con un tamaño sin comprimir de **50 GB**:
  - **Super-chunks (Capa 1)**: Con Zstandard `WindowLog=27` + LDM, el juego se comprime a aproximadamente **18 GB**.
  - **Chunks CDC (Capa 2)**: Al comprimirse individualmente sin ventana amplia, la suma de todos los chunks es de aproximadamente **28 GB**.
  - **Total de almacenamiento en CDN**: 18 GB + 28 GB = **46 GB**.

### Análisis de Viabilidad:
1. **El coste de almacenamiento es insignificante**: En almacenamiento S3 / Cloudflare R2 / Wasabi, 46 GB cuestan menos de **$0.30 USD al mes**.
2. **El ahorro en transferencia (egress) es masivo**:
   - En una descarga limpia: Se envían 18 GB en vez de 28 GB (ahorro de 10 GB por cada usuario nuevo).
   - En una actualización: Se envían 50 MB de chunks CDC en vez de 3 GB de super-chunks (ahorro del 98% en ancho de banda de parches).
3. **Poda de versiones antiguas**: Las super-chunks de versiones viejas pueden eliminarse del CDN cuando sale una versión nueva, conservando únicamente los chunks CDC que sirven de delta para los usuarios que vienen de versiones anteriores.

---

## 5. Integración en `FilesCompiler`: Pipeline de Doble Salida

El nuevo flujo de `Compiler.cs` opera en las siguientes etapas secuenciales:

```mermaid
sequenceDiagram
    participant C as FilesCompiler
    participant CDC as RollingGearHash
    participant CAS as ChunkRepository
    participant BND as BundlePacker
    participant MAN as ManifestWriter

    C->>CDC: Escanear archivos del juego (FastCDC normalizado)
    CDC-->>C: Lista de Chunks y Límites por archivo
    
    C->>CAS: Registrar Chunks únicos (Deduplicación)
    CAS-->>C: Catálogo de Chunks únicos
    
    par Compresión Paralela
        C->>CAS: Comprimir Chunks CDC individuales (.czst)
    and
        C->>BND: Agrupar y comprimir Super-Chunks de 64-128 MB (.upack)
    end

    C->>MAN: Generar Manifest V2 (snapshot.upack)
    C->>MAN: Firmar criptográficamente con ECDSA P-256
```

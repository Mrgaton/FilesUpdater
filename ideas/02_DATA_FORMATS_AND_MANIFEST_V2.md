# 02. Especificación de Formatos de Datos y Manifest V2

## 1. Análisis del Formato Actual (V1)

Actualmente, `ConfigStructure.cs` utiliza un formato binario simple:

```
[Byte: Version (1)]
[Int32: ChunkSize (fijo, ej. 99.5 MB)]
[Estructura anidada tipo árbol de directorios con Flags: NestedFlag (2), FileFlag (1), EndFlag (0)]
  -> Para cada archivo:
       - Hash (UInt64, XXH3)
       - Size (Int64)
       - LastModified (Boolean + Int64)
```

### Limitaciones de V1:
1. Solo almacena el hash global del archivo completo y un tamaño de chunk fijo.
2. No tiene catálogo de chunks CDC individuales ni registro de qué partes cambiaron.
3. No permite saber qué chunks son comunes entre dos archivos (sin deduplicación en el manifest).
4. No tiene soporte para super-chunks (bundles de 60-128 MB) ni mapeo dual.

---

## 2. Especificación del Formato Binario Manifest V2 (`snapshot.upack`)

El nuevo formato binario está diseñado para ser extremadamente compacto (menos de 2-5 MB para juegos de cientos de miles de archivos) y soportar direccionamiento bidireccional: tanto por super-chunks de 60-128 MB como por chunks CDC finos (~128 KB).

### Estructura de Secciones

```
+-------------------------------------------------------------+
| Header (Magic, Versión, Flags, Parámetros CDC y Bundles)     |
+-------------------------------------------------------------+
| Tabla Global de Chunks CDC Únicos (Deduplicados)           |
+-------------------------------------------------------------+
| Tabla de Super-Chunks / Bundles (60 - 128 MB)               |
+-------------------------------------------------------------+
| Árbol / Tabla de Archivos (Mapeo Archivo -> Chunks/Bundles) |
+-------------------------------------------------------------+
| Firma Criptográfica ECDSA P-256 (64 bytes)                  |
+-------------------------------------------------------------+
```

---

### Detalle de Secciones Binarias

#### 1. Header (Cabecera)
- **Magic**: 4 bytes ASCII `FUPD` (0x44505546 en Little Endian).
- **FormatVersion**: 1 byte (`0x02`).
- **Flags**: 2 bytes (bitfields):
  - Bit 0: `HasEcdsaSignature` (1 si incluye firma al final).
  - Bit 1: `HasDualBundles` (1 si incluye tabla de super-chunks de 60-128 MB).
  - Bit 2: `UsesXxh3_128` (0 para XXH3-64, 1 para XXH3-128).
  - Bit 3: `VarIntEncoding` (1 si los enteros usan compresión LEB128/VarInt).
- **SectorAlignment**: 2 bytes UInt16 (ej. 4096 o 16384).
- **TargetCdcChunkSize**: 4 bytes UInt32 (ej. 131072 = 128 KB).
- **TargetBundleSize**: 4 bytes UInt32 (ej. 67108864 = 64 MB o 134217728 = 128 MB).
- **TotalUniqueChunksCount**: 4 bytes UInt32.
- **TotalBundlesCount**: 4 bytes UInt32.
- **TotalFilesCount**: 4 bytes UInt32.

---

#### 2. Tabla Global de Chunks CDC Únicos (Deduplicados)
Esta sección contiene la lista indexada de todos los chunks únicos del proyecto. Los archivos referencian a estos chunks por su `ChunkIndex` (32 bits), permitiendo deduplicación instantánea.

Para cada chunk `i` de `0` a `TotalUniqueChunksCount - 1`:
- **ContentHash**: 8 bytes (UInt64) o 16 bytes (UInt128) según flag.
- **UncompressedLength**: VarInt o UInt32 (longitud del chunk en bytes, ej. 128 KB).
- **CompressedLength**: VarInt o UInt32 (tamaño del chunk comprimido individualmente con Zstd para la capa incremental).
- **Crc32C**: 4 bytes UInt32 (para validación ultrarrápida en cliente antes de descomprimir).

---

#### 3. Tabla de Super-Chunks / Bundles (Capa Fría de 60–128 MB)
Esta tabla define los contenedores grandes para descargas en frío desde cero:

Para cada bundle `j` de `0` a `TotalBundlesCount - 1`:
- **BundleId**: 4 bytes UInt32.
- **BundleHash**: 8 bytes UInt64 (XXH3 del bundle comprimido).
- **CompressedSize**: 8 bytes Int64 (tamaño real a descargar por HTTP).
- **UncompressedSize**: 8 bytes Int64 (tamaño del contenido sin comprimir, ~60–128 MB).
- **ChunkStartIndex**: 4 bytes UInt32 (primer chunk CDC que compone este bundle).
- **ChunkCount**: 2 bytes UInt16 (número de chunks CDC que contiene).

---

#### 4. Tabla de Archivos (Files Table)
Estructura serializada similar a la actual (con compresión de prefijos de directorio), pero donde cada archivo contiene la secuencia de chunks que lo componen:

- **Path**: String prefijado con longitud.
- **FileSize**: 8 bytes Int64.
- **FileFullHash**: 8 bytes UInt64 (hash XXH3 de todo el archivo).
- **LastModifiedTicks**: 8 bytes Int64 (marca de tiempo UTC).
- **FileChunkCount**: 4 bytes UInt32.
- **ChunkReferences**: Para cada chunk del archivo:
  - **ChunkIndex**: VarInt / UInt32 (apunta a la Tabla Global de Chunks CDC).
  - **FileOffset**: VarInt / Int64 (offset dentro del archivo, o se calcula acumulativamente para ahorrar espacio).
- **BundleReferences**: Lista de los IDs de super-chunk(s) que cubren las partes de este archivo.

---

#### 5. Footer (Pie y Firma)
- **SignatureLength**: 1 byte (ej. 64 bytes para P-256 r+s).
- **EcdsaSignature**: 64 bytes de firma binaria calculada sobre el contenido completo del stream desde el byte 0 hasta el final de la tabla de archivos.

---

## 3. Formato de Almacenamiento en Servidor / CDN

Para dar soporte a la compresión dual, el servidor / CDN contendrá la siguiente estructura:

```
cdn-root/
│
├── snapshot.upack               # Manifest V2 firmado
├── ecdsa_key.der                # Clave pública de verificación
│
├── bundles/                     # CAPA 1: Super-Chunks (60 - 128 MB)
│   ├── b_000000.upack           # Super-chunk 0 comprimido con Zstd (WindowLog=27)
│   ├── b_000001.upack           # Super-chunk 1
│   └── ...
│
└── chunks/                      # CAPA 2: Chunks CDC Individuales (~128 KB)
    ├── ab/
    │   ├── abc1234567890def.czst # Chunk CDC comprimido individualmente
    │   └── ...
    └── cd/
        └── cd0987654321fedc.czst
```

> [!TIP]
> **Optimización opcional de Capa 2 (Packfiles + HTTP Range)**:  
> Si se prefiere no tener millones de archivos pequeños en el CDN, los chunks CDC individuales se pueden empaquetar secuencialmente en archivos `.cpack` de 32 MB con un archivo de índice (`.cidx`). El cliente descarga únicamente el rango de bytes requerido mediante cabeceras HTTP `Range: bytes=start-end`.

---

## 4. Clases C# Propuestas para FilesUpdaterLib

```csharp
namespace FilesUpdaterLib.Structures
{
    public sealed class ConfigStructureV2
    {
        public const byte FormatVersion = 2;
        public ushort Flags { get; set; }
        public ushort SectorAlignment { get; set; } = 16 * 1024;
        public int TargetCdcChunkSize { get; set; } = 128 * 1024;
        public int TargetBundleSize { get; set; } = 64 * 1024 * 1024;

        // Catálogo global de chunks CDC deduplicados
        public List<CdcChunkDescriptor> UniqueChunks { get; set; } = [];

        // Catálogo de super-chunks (60 - 128 MB)
        public List<SuperChunkBundleDescriptor> Bundles { get; set; } = [];

        // Mapeo de archivos
        public ConcurrentDictionary<string, FileDescriptorV2> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public byte[]? Signature { get; set; }
    }

    public readonly record struct CdcChunkDescriptor(
        ulong Hash,
        int UncompressedLength,
        int CompressedLength,
        uint Crc32C);

    public sealed class SuperChunkBundleDescriptor
    {
        public uint BundleId { get; init; }
        public ulong Hash { get; init; }
        public long CompressedSize { get; init; }
        public long UncompressedSize { get; init; }
        public uint ChunkStartIndex { get; init; }
        public ushort ChunkCount { get; init; }
    }

    public sealed class FileDescriptorV2
    {
        public ulong FullHash { get; set; }
        public long Size { get; set; }
        public long? LastModified { get; set; }
        public uint[] ChunkIndices { get; set; } = [];
        public uint[] BundleIds { get; set; } = [];
    }
}
```

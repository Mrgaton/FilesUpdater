# 04. Motor de Actualización Progresiva In-Place

## 1. El Reto: Actualizar sin Duplicar ni Reescribir el Juego

En los launchers tradicionales sin tecnología in-place, actualizar un archivo de 40 GB (por ejemplo, un archivo `.pak` de Unreal Engine o `.vpk` de Source 2) en el que cambiaron 20 MB requiere:
1. Crear un archivo temporal nuevo de 40 GB en disco.
2. Copiar los 39.98 GB de datos idénticos desde el archivo viejo al nuevo.
3. Escribir los 20 MB modificados.
4. Borrar el archivo viejo y renombrar el temporal.

### Problemas Críticos:
- **Espacio Libre Requerido**: El usuario necesita **40 GB adicionales libres en su SSD** solo para aplicar un parche de 20 MB. Si no tiene espacio suficiente, la actualización falla.
- **Desgaste Prematuro del SSD**: Escribir 40 GB para cambiar 20 MB destruye las celdas de memoria flash innecesariamente.
- **Tiempo de Espera**: En discos mecánicos o SSDs saturados por temperatura (thermal throttling), copiar 40 GB toma minutos enteros.

---

## 2. La Solución FilesUpdater: Actualización Quirúrgica In-Place

El objetivo es modificar **el propio archivo existente en su mismo offset** sin crear duplicados y reutilizando los datos locales al 100%.

```
Archivo Local:    [ A ][ B ][ C ][ D ][ E ][ F ]   (Longitud: 6 Chunks)
                      \   \     /       /
                       \   \___/_______/
                        \     /       /
Objetivo V2:      [ A ][ D ][ C ][ X ][ B ][ F ][ Y ]
                   (Invariable: A, C, F)
                   (Reubicados: B hacia adelante, D hacia atrás)
                   (Descargados de la red: X, Y)
```

---

## 3. Fases del Algoritmo In-Place

### Fase 1: Escaneo y Mapeo de Bloques Locales
1. El cliente consulta el `snapshot.upack` local o escanea el archivo local con `RollingGearHash`.
2. Se construye un mapa en memoria: `Dictionary<ulong, LocalChunkLocation>`:
   - `Hash` -> `(FilePath, Offset, Length)`.
3. Se compara contra la lista de chunks requeridos por la nueva versión en el Manifest V2.

### Fase 2: Clasificación de Operaciones
Para cada chunk de la versión objetivo:
- **Caso A (Idéntico e Inmóvil)**: `TargetOffset == LocalOffset` y mismo hash.  
  👉 **Acción**: Nada. No se lee ni se escribe. (0 bytes de I/O).
- **Caso B (Reubicación Interna / Move)**: El chunk existe en el mismo archivo pero en un offset distinto.  
  👉 **Acción**: Se programa un `ChunkMove(SourceOffset, TargetOffset, Length)`.
- **Caso C (Reutilización Inter-Archivos / Cross-File Copy)**: El chunk existe en otro archivo del juego instalado.  
  👉 **Acción**: Se programa una copia directa entre descriptores de archivo.
- **Caso D (Dato Nuevo / Red)**: El chunk no existe en el disco del usuario.  
  👉 **Acción**: Se programa para descarga a través de la capa incremental de chunks CDC o super-chunk.

---

## 4. Resolución de Conflictos y Orden Topológico (DAG)

¿Qué ocurre si el **Chunk 2** debe moverse al offset que ocupa actualmente el **Chunk 3**, pero el **Chunk 3** debe moverse al offset del **Chunk 2**?
Si escribimos el Chunk 2 primero, **sobrescribimos y destruimos el Chunk 3 antes de poder leerlo**.

Para solucionar esto, `InPlaceRelocationEngine` implementa un grafo acíclico dirigido (**DAG**) con el algoritmo de Kahn:

```mermaid
graph LR
    subgraph Detección de Ciclos
        C2[Chunk 2] -->|Escribe sobre| C3[Chunk 3]
        C3 -->|Escribe sobre| C2
    end
    
    subgraph Resolución con Evacuación
        C3 -->|Evacuar a Buffer| BUF[(Memoria / Temp)]
        C2 -->|Mover a Destino| DEST3[Offset 3]
        BUF -->|Escribir a Destino| DEST2[Offset 2]
    end
```

1. **Construcción del Grafo de Dependencias**:
   - Cada movimiento `i` genera una arista hacia el movimiento `j` si el destino de `i` solapa con el origen de `j`.
2. **Ordenación Topológica**:
   - Se ejecutan primero los movimientos cuyo espacio de destino ya está libre (`InDegree == 0`).
3. **Rotura de Ciclos mediante Evacuación**:
   - Si se detecta un ciclo, se evacúa uno de los chunks del ciclo a un pequeño buffer en memoria (`ArrayPool<byte>`).
   - El espacio queda libre, el ciclo se rompe y el resto de los movimientos pueden ejecutarse en orden sin riesgo de corrupción.

---

## 5. Aceleración por Sistema de Archivos (`FileBlockEngine`)

Cuando el sistema operativo subyacente lo permite, `FileBlockEngine` reemplaza las copias de bytes por operaciones de metadatos a nivel de kernel (Zero-Copy):

### 1. Windows ReFS: Block Cloning
- Llamada nativa: `FSCTL_DUPLICATE_EXTENTS_TO_FILE`.
- Si el juego está instalado en un volumen ReFS (cada vez más común en Windows 11 Dev Drive y servidores), duplicar o reubicar 10 GB de chunks toma **0 milisegundos** y no consume espacio en disco físico: el sistema de archivos simplemente añade una referencia Copy-on-Write a los clusters existentes.

### 2. Linux (ext4 / XFS / btrfs): Range Manipulation
- Llamadas nativas: `fallocate` con flags:
  - `FALLOC_FL_INSERT_RANGE`: Inserta un espacio vacío en medio del archivo sin mover los datos posteriores físicamente.
  - `FALLOC_FL_COLLAPSE_RANGE`: Elimina un rango del archivo juntando los extremos a nivel de bloques de inodo.
  - `copy_file_range`: Clonación de extents entre archivos en el kernel.

### 3. Sparse Files y Zero-Data
- En Windows NTFS: `FSCTL_SET_SPARSE` y `FSCTL_SET_ZERO_DATA`.
- Permite liberar espacio de chunks obsoletos en archivos gigantes sin tener que compactar el archivo entero inmediatamente.

---

## 6. Secuencia Final de Parcheo en el Cliente

```csharp
// 1. Abrir archivo existente en modo ReadWrite compartido
using var fileStream = File.Open(targetPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
var handle = fileStream.SafeFileHandle;

// 2. Ajustar longitud si el nuevo archivo es más grande (pre-asignación para evitar fragmentación)
if (targetNewSize > oldSize)
{
    RandomAccess.SetLength(handle, targetNewSize);
}

// 3. Ejecutar reubicaciones de bloques locales existentes
InPlaceRelocationEngine.Relocate(handle, movesPlan, newWritesFromMemory, targetNewSize);

// 4. Descargar y escribir directamente los chunks nuevos restantes
await DownloadMissingChunksDirectlyToOffsetsAsync(handle, missingChunks, ct);

// 5. Truncar archivo si la nueva versión es más corta
if (targetNewSize < oldSize)
{
    RandomAccess.SetLength(handle, targetNewSize);
}

// 6. Verificar integridad final mediante hash XXH3
ulong finalHash = XXH3Hasher.Hash(handle, targetNewSize);
if (finalHash != remoteDescriptor.FullHash)
{
    throw new InvalidDataException($"Error de validación post-parcheo en {targetPath}");
}
```

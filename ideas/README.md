# Arquitectura FilesUpdater: CDC, Compresión Dual e In-Place Updates

Este directorio (`ideas/`) contiene el diseño técnico, la especificación de formatos y el **mapa detallado de modificaciones** para transformar `FilesUpdater` de un sistema de bloques fijos (~99.5 MB) a una plataforma de distribución de última generación con **Content-Defined Chunking (CDC)**, **compresión dual Zstandard** y **actualizaciones progresivas in-place**.

---

## 🎯 Objetivos Principales del Nuevo Sistema

1. **Eliminar Bloques Fijos y Soportar CDC (Rolling Gear Hash)**:
   - En lugar de cortar archivos en bloques estáticos (donde un solo byte insertado desplaza todos los límites e invalida todos los chunks subsiguientes), se emplea **Rolling Gear Hash (FastCDC)**.
   - Los límites de los chunks se descubren por el propio contenido de los archivos (con alineación de sector de 16 KB o 4 KB).
   - Inserciones, eliminaciones o desplazamientos internos solo alteran el chunk específico afectado; el resto del archivo mantiene hashes idénticos.

2. **Deduplicación Global e Intra-Archivo**:
   - Detección de chunks idénticos a nivel de todo el proyecto y entre versiones sucesivas del juego.
   - Descarga y almacenamiento único de datos compartidos entre archivos grandes (assets de Unreal Engine, paquetes Unity, tablas de texturas, shaders duplicados).

3. **Actualizaciones Progresivas "In-Place" (Sin Reescribir el Juego)**:
   - Evitar duplicar archivos gigantes (p. ej. archivos `.pak`, `.bundle` de 30–80 GB) durante las actualizaciones.
   - Reutilización de los bloques existentes en el disco del usuario mediante `InPlaceRelocationEngine` (reubicación in-place con ordenación topológica DAG y buffers de evacuación).
   - Aceleración a nivel de sistema de archivos con `FileBlockEngine`:
     - **Windows (ReFS)**: `FSCTL_DUPLICATE_EXTENTS_TO_FILE` (Copy-on-Write a nivel de bloque).
     - **Linux (btrfs/XFS/ext4)**: `fallocate` (`FALLOC_FL_INSERT_RANGE`, `FALLOC_FL_COLLAPSE_RANGE`).
     - **Fallback portable**: Desplazamiento en bloque minimizando escrituras en disco.

4. **Compresión Dual Inteligente (Cold Super-Chunks vs. Incremental CDC)**:
   - **El dilema tradicional**:
     - *Chunks pequeños (128 KB)*: Perfectos para parches pequeños y reparación rápida de errores, pero destruyen la compresión de Zstandard (ventana pequeña, sin contexto global) y saturan la red con cientos de miles de peticiones HTTP en descargas limpias.
     - *Chunks grandes (60–128 MB)*: Aprovechan la compresión Zstandard al máximo (`WindowLog2 = 27`, Long Distance Matching), pero obligan a descargar 128 MB para arreglar 50 KB en un parche.
   - **La Solución Dual**:
     - **Capa Fría / Cold (Super-Chunks de 60–128 MB)**: Archivos empaquetados en bloques grandes comprimidos con Zstandard a nivel alto con ventana máxima (128 MB) y LDM. Pensado para instalaciones limpias o cuando un archivo ha cambiado sustancialmente (> 25%).
     - **Capa Incremental / Warm (Chunks CDC individuales de ~128–256 KB)**: Chunks calculados con Rolling Gear Hash, comprimidos individualmente con Zstandard o almacenados en un repositorio direccionado por contenido (CAS / Packfile). Pensado para parches incrementales y reparación quirúrgica de archivos corruptos.
     - **Matriz de Decisión del Cliente**: El cliente evalúa la diferencia: si el churn supera el umbral, usa Super-Chunks; si faltan pocos chunks, descarga únicamente los chunks CDC individuales.

---

## 🗺️ Mapa de Documentación

Los documentos de esta carpeta están organizados de forma modular para servir de guía paso a paso en el desarrollo:

| Documento | Descripción |
| :--- | :--- |
| [**01_ARCHITECTURE_OVERVIEW.md**](01_ARCHITECTURE_OVERVIEW.md) | Visión global de la arquitectura, flujos de compilador y cliente, diagrama de componentes y matriz de decisión. |
| [**02_DATA_FORMATS_AND_MANIFEST_V2.md**](02_DATA_FORMATS_AND_MANIFEST_V2.md) | Especificación del nuevo formato binario `snapshot.upack` (V2), tablas de archivos, chunks CDC, super-chunks y firmas ECDSA. |
| [**03_DUAL_COMPRESSION_AND_STORAGE.md**](03_DUAL_COMPRESSION_AND_STORAGE.md) | Pipeline del compilador para generar la capa Fría (60–128 MB) y la capa Incremental (Rolling Gear Hash), ajustes Zstandard y estructura en CDN/servidor. |
| [**04_IN_PLACE_UPDATE_AND_PATCHING.md**](04_IN_PLACE_UPDATE_AND_PATCHING.md) | Algoritmo de parcheo in-place en el cliente: diffing a nivel de chunk, resolución de dependencias cíclicas, optimizaciones de SO y escritura directa. |
| [**05_CODEBASE_MODIFICATION_MAP.md**](05_CODEBASE_MODIFICATION_MAP.md) | **Mapa exhaustivo de código**: Archivo por archivo, clase por clase, método por método de todo lo que hay que modificar y crear en la solución. |

---

## 📊 Diagrama de Flujo General del Sistema

```mermaid
flowchart TD
    subgraph Servidor / FilesCompiler
        SRC[Archivos del Juego] --> CDC[Rolling Gear Hash FastCDC]
        CDC --> DEDUP[Deduplicación de Chunks]
        DEDUP --> MANIFEST[Generador de Manifest V2]
        
        DEDUP --> DUAL_SPLIT{Compresión Dual}
        DUAL_SPLIT -->|Instalación Limpia| BUNDLE[Super-Chunks 60-128 MB<br/>Zstd WindowLog=27 + LDM]
        DUAL_SPLIT -->|Parches / Hotfixes| CHUNKS[Chunks CDC Individuales<br/>~128 KB Zstd]
        
        BUNDLE --> CDN[(CDN / Storage)]
        CHUNKS --> CDN
        MANIFEST --> CDN
    end

    subgraph Cliente / FilesUpdater
        LOCAL[Juego Local en Disco] --> SCAN[Escaneo Local CDC / Hashes]
        CDN --> FETCH_MAN[Descargar Manifest V2]
        SCAN & FETCH_MAN --> DECISION{Matriz de Decisión<br/>¿Churn > Umbral?}
        
        DECISION -->|Instalación desde cero / Churn alto| DL_BUNDLE[Descargar Super-Chunks 60-128 MB]
        DECISION -->|Parche incremental / Reparación| DL_CHUNKS[Descargar Chunks CDC específicos]
        
        DL_BUNDLE --> STREAM_WRITE[Streaming directo a disco]
        DL_CHUNKS --> RELOC[InPlaceRelocationEngine<br/>DAG Moves + ReFS / fallocate]
        RELOC --> FINAL[Juego Actualizado Sin Reescribir]
        STREAM_WRITE --> FINAL
    end
```

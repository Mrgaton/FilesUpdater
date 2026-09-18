using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Hashing;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using FilesUpdaterLib.Helper;
using Microsoft.Win32.SafeHandles;

namespace FilesCompiler
{
    public readonly record struct ChunkBoundary(
        long Offset,
        int Length,
        ulong GearHash,
        ulong ContentHash = 0)
    {
        public uint ContentHash32 => (uint)ContentHash;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public long PaddedLength(int alignment = 16 * 1024) => RollingGearHash.AlignUp(Length, alignment);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int PaddingBytes(int alignment = 16 * 1024) => (int)(PaddedLength(alignment) - Length);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Deconstruct(out long offset, out int length, out ulong gearHash)
        {
            offset = Offset;
            length = Length;
            gearHash = GearHash;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Deconstruct(out long offset, out int length, out ulong gearHash, out ulong contentHash)
        {
            offset = Offset;
            length = Length;
            gearHash = GearHash;
            contentHash = ContentHash;
        }
    }

    public sealed record FileChunkResult(
        string? FilePath,
        long TotalBytes,
        ulong FileHash,
        IReadOnlyList<ChunkBoundary> Chunks);

    public sealed class RollingGearHashOptions
    {
        public int ContainerAlignment { get; set; } = 16 * 1024;
        public int Alignment { get => ContainerAlignment; set => ContainerAlignment = value; }
        public int SectorSize { get => ContainerAlignment; set => ContainerAlignment = value; }
        public int MinChunkSize { get; set; } = 32 * 1024;
        public int TargetChunkSize { get; set; } = 128 * 1024;
        public int MaxChunkSize { get; set; } = 512 * 1024;
        public int Normalization { get; set; } = 2;
        public bool PadLastChunkToSectorSize { get; set; } = false;
        public string? DiskPath { get; set; } = null;
    }

    public sealed record ProjectChunkProfile(
        string Path,
        int Alignment,
        long TotalBytes,
        int FileCount,
        long AverageFileSize,
        long MaxFileSize,
        int MinChunkSize,
        int TargetChunkSize,
        int MaxChunkSize,
        int Normalization = 2)
    {
        public int SectorSize => Alignment;
        public int ContainerAlignment => Alignment;

        public RollingGearHashOptions ToRollingGearHashOptions() => new()
        {
            ContainerAlignment = Alignment,
            MinChunkSize = MinChunkSize,
            TargetChunkSize = TargetChunkSize,
            MaxChunkSize = MaxChunkSize,
            Normalization = Normalization
        };

        public RollingGearHash CreateRollingGearHash() => new(ToRollingGearHashOptions());
    }

    public sealed class RollingGearHash
    {
        public const int SectorAlignment = 16 * 1024;
        private static readonly ulong[] GearTable = CreateGearTable();

        private readonly int _containerAlignment;
        private readonly int _minChunkSize;
        private readonly int _targetChunkSize;
        private readonly int _maxChunkSize;
        private readonly ulong _hardMask;
        private readonly ulong _easyMask;

        public int ContainerAlignment => _containerAlignment;
        public int Alignment => _containerAlignment;
        public int SectorSize => _containerAlignment;
        public int MinChunkSize => _minChunkSize;
        public int TargetChunkSize => _targetChunkSize;
        public int MaxChunkSize => _maxChunkSize;

        public RollingGearHash(RollingGearHashOptions? options = null)
        {
            options ??= new RollingGearHashOptions();

            int align = options.ContainerAlignment;
            if (align < 512 || !BitOperations.IsPow2((uint)align))
            {
                align = SectorAlignment;
            }

            _containerAlignment = align;
            _minChunkSize = Math.Max(64, options.MinChunkSize);
            _targetChunkSize = Math.Max(_minChunkSize, options.TargetChunkSize);
            _maxChunkSize = Math.Max(_targetChunkSize, options.MaxChunkSize);

            int baseBits = Math.Clamp((int)Math.Round(Math.Log2(_targetChunkSize)), 6, 30);
            _hardMask = CreateMask(baseBits + options.Normalization);
            _easyMask = CreateMask(Math.Max(1, baseBits - options.Normalization));
        }

        public static RollingGearHash CreateForPath(string path, int targetChunkSize = 128 * 1024)
        {
            return new RollingGearHash(new RollingGearHashOptions
            {
                DiskPath = path,
                TargetChunkSize = targetChunkSize
            });
        }

        public static RollingGearHashOptions CalculateAdaptiveOptions(
            long totalBytes,
            int alignment = SectorAlignment,
            int? targetChunkOverride = null)
        {
            if (alignment < 512 || !BitOperations.IsPow2((uint)alignment))
            {
                alignment = SectorAlignment;
            }

            int targetChunkSize;
            if (targetChunkOverride.HasValue && targetChunkOverride.Value > 0)
            {
                targetChunkSize = (int)BitOperations.RoundUpToPowerOf2((uint)targetChunkOverride.Value);
            }
            else
            {
                if (totalBytes <= 64L * 1024 * 1024)
                    targetChunkSize = 64 * 1024;
                else if (totalBytes <= 1L * 1024 * 1024 * 1024)
                    targetChunkSize = 128 * 1024;
                else if (totalBytes <= 8L * 1024 * 1024 * 1024)
                    targetChunkSize = 256 * 1024;
                else if (totalBytes <= 32L * 1024 * 1024 * 1024)
                    targetChunkSize = 512 * 1024;
                else
                    targetChunkSize = 1024 * 1024;
            }

            if (targetChunkSize < alignment * 2)
            {
                targetChunkSize = (int)BitOperations.RoundUpToPowerOf2((uint)(alignment * 2));
            }
            targetChunkSize = AlignUp(targetChunkSize, alignment);

            int minChunkSize = Math.Max(alignment, targetChunkSize / 4);
            minChunkSize = AlignUp(minChunkSize, alignment);

            int maxChunkSize = AlignUp(targetChunkSize * 4, alignment);

            return new RollingGearHashOptions
            {
                Alignment = alignment,
                MinChunkSize = minChunkSize,
                TargetChunkSize = targetChunkSize,
                MaxChunkSize = maxChunkSize,
                Normalization = 2
            };
        }

        public static RollingGearHashOptions CalculateAdaptiveOptionsForFile(
            long fileLength,
            int alignment = SectorAlignment)
        {
            if (alignment < 512 || !BitOperations.IsPow2((uint)alignment))
            {
                alignment = SectorAlignment;
            }

            int targetChunkSize;
            if (fileLength <= 1L * 1024 * 1024)
                targetChunkSize = 32 * 1024;
            else if (fileLength <= 16L * 1024 * 1024)
                targetChunkSize = 64 * 1024;
            else if (fileLength <= 128L * 1024 * 1024)
                targetChunkSize = 128 * 1024;
            else if (fileLength <= 1024L * 1024 * 1024)
                targetChunkSize = 256 * 1024;
            else
                targetChunkSize = 512 * 1024;

            if (targetChunkSize < alignment * 2)
            {
                targetChunkSize = (int)BitOperations.RoundUpToPowerOf2((uint)(alignment * 2));
            }
            targetChunkSize = AlignUp(targetChunkSize, alignment);

            int minChunkSize = Math.Max(alignment, targetChunkSize / 4);
            minChunkSize = AlignUp(minChunkSize, alignment);

            int maxChunkSize = AlignUp(targetChunkSize * 4, alignment);

            return new RollingGearHashOptions
            {
                Alignment = alignment,
                MinChunkSize = minChunkSize,
                TargetChunkSize = targetChunkSize,
                MaxChunkSize = maxChunkSize,
                Normalization = 2
            };
        }

        public static ProjectChunkProfile AnalyzeProject(
            string directoryPath,
            int? targetChunkOverride = null,
            int alignment = SectorAlignment)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
            string fullPath = Path.GetFullPath(directoryPath);
            if (!Directory.Exists(fullPath))
                throw new DirectoryNotFoundException($"Directory not found: {fullPath}");

            long totalBytes = 0;
            long maxFileBytes = 0;
            int fileCount = 0;

            var enumOptions = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                ReturnSpecialDirectories = false
            };

            var fileEnumerable = new System.IO.Enumeration.FileSystemEnumerable<long>(
                fullPath,
                (ref System.IO.Enumeration.FileSystemEntry entry) => entry.Length,
                enumOptions)
            {
                ShouldIncludePredicate = (ref System.IO.Enumeration.FileSystemEntry entry) => !entry.IsDirectory
            };

            foreach (long len in fileEnumerable)
            {
                totalBytes += len;
                if (len > maxFileBytes) maxFileBytes = len;
                fileCount++;
            }

            long avgFileBytes = fileCount > 0 ? totalBytes / fileCount : 0;
            var options = CalculateAdaptiveOptions(totalBytes, alignment, targetChunkOverride);

            return new ProjectChunkProfile(
                fullPath,
                alignment,
                totalBytes,
                fileCount,
                avgFileBytes,
                maxFileBytes,
                options.MinChunkSize,
                options.TargetChunkSize,
                options.MaxChunkSize,
                options.Normalization);
        }

        public static ProjectChunkProfile AnalyzeFiles(
            string rootPath,
            IEnumerable<string> relativeFilePaths,
            int? targetChunkOverride = null,
            int alignment = SectorAlignment)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
            ArgumentNullException.ThrowIfNull(relativeFilePaths);

            string fullPath = Path.GetFullPath(rootPath);
            long totalBytes = 0;
            long maxFileBytes = 0;
            int fileCount = 0;

            foreach (string relPath in relativeFilePaths)
            {
                string filePath = Path.Combine(fullPath, relPath);
                try
                {
                    var fi = new FileInfo(filePath);
                    if (fi.Exists)
                    {
                        long len = fi.Length;
                        totalBytes += len;
                        if (len > maxFileBytes) maxFileBytes = len;
                        fileCount++;
                    }
                }
                catch { }
            }

            long avgFileBytes = fileCount > 0 ? totalBytes / fileCount : 0;
            var options = CalculateAdaptiveOptions(totalBytes, alignment, targetChunkOverride);

            return new ProjectChunkProfile(
                fullPath,
                alignment,
                totalBytes,
                fileCount,
                avgFileBytes,
                maxFileBytes,
                options.MinChunkSize,
                options.TargetChunkSize,
                options.MaxChunkSize,
                options.Normalization);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong Roll(ulong hash, byte value) => unchecked((hash << 1) + GearTable[value]);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsBoundary(ulong gearHash, int chunkLength, out bool isMaximum)
        {
            if (chunkLength >= _maxChunkSize)
            {
                isMaximum = true;
                return true;
            }

            isMaximum = false;
            if (chunkLength < _minChunkSize)
            {
                return false;
            }

            ulong mask = chunkLength < _targetChunkSize ? _hardMask : _easyMask;
            return (gearHash & mask) == 0;
        }

        public static ulong RollSpan(ulong hash, ReadOnlySpan<byte> data)
        {
            ref ulong tableRef = ref MemoryMarshal.GetArrayDataReference(GearTable);
            ref byte dataRef = ref MemoryMarshal.GetReference(data);
            int len = data.Length;

            for (int i = 0; i < len; i++)
            {
                byte b = Unsafe.Add(ref dataRef, (nint)i);
                hash = unchecked((hash << 1) + Unsafe.Add(ref tableRef, (nint)b));
            }
            return hash;
        }

        public List<ChunkBoundary> Chunk(ReadOnlyMemory<byte> memory) => Chunk(memory.Span);

        public List<ChunkBoundary> Chunk(ReadOnlySpan<byte> span)
        {
            var list = new List<ChunkBoundary>();
            int total = span.Length;
            int offset = 0;
            ref ulong tableRef = ref MemoryMarshal.GetArrayDataReference(GearTable);
            ref byte dataRef = ref MemoryMarshal.GetReference(span);

            while (offset < total)
            {
                int remaining = total - offset;
                if (remaining <= _minChunkSize)
                {
                    ulong finalHash = RollSpan(0, span.Slice(offset, remaining));
                    list.Add(new ChunkBoundary(offset, remaining, finalHash));
                    break;
                }

                int skip = Math.Max(0, _minChunkSize - 64);
                int chunkLen = skip;
                ulong gearHash = 0;

                int preRollEnd = Math.Min(remaining, _minChunkSize);
                while (chunkLen < preRollEnd)
                {
                    byte b = Unsafe.Add(ref dataRef, (nint)(offset + chunkLen++));
                    gearHash = unchecked((gearHash << 1) + Unsafe.Add(ref tableRef, (nint)b));
                }

                ulong maskAtMin = chunkLen < _targetChunkSize ? _hardMask : _easyMask;
                if ((gearHash & maskAtMin) == 0)
                {
                    list.Add(new ChunkBoundary(offset, chunkLen, gearHash));
                    offset += chunkLen;
                    continue;
                }

                int maxLen = Math.Min(remaining, _maxChunkSize);
                bool cutFound = false;

                int hardEnd = Math.Min(maxLen, _targetChunkSize - 1);
                while (chunkLen < hardEnd)
                {
                    byte b = Unsafe.Add(ref dataRef, (nint)(offset + chunkLen++));
                    gearHash = unchecked((gearHash << 1) + Unsafe.Add(ref tableRef, (nint)b));
                    if ((gearHash & _hardMask) == 0)
                    {
                        list.Add(new ChunkBoundary(offset, chunkLen, gearHash));
                        offset += chunkLen;
                        cutFound = true;
                        break;
                    }
                }

                if (cutFound) continue;

                while (chunkLen < maxLen)
                {
                    byte b = Unsafe.Add(ref dataRef, (nint)(offset + chunkLen++));
                    gearHash = unchecked((gearHash << 1) + Unsafe.Add(ref tableRef, (nint)b));
                    if ((gearHash & _easyMask) == 0)
                    {
                        list.Add(new ChunkBoundary(offset, chunkLen, gearHash));
                        offset += chunkLen;
                        cutFound = true;
                        break;
                    }
                }

                if (cutFound) continue;

                list.Add(new ChunkBoundary(offset, chunkLen, gearHash));
                offset += chunkLen;
            }

            return list;
        }

        public List<ChunkBoundary> ChunkFile(string filePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            long fileLen = fs.Length;
            if (fileLen == 0) return [];

            if (fileLen <= int.MaxValue)
            {
                using var mmf = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile(fs, null, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
                using var accessor = mmf.CreateViewAccessor(0, fileLen, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read);
                unsafe
                {
                    byte* ptr = null;
                    accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
                    try
                    {
                        byte* dataPtr = ptr + accessor.PointerOffset;
                        return Chunk(new ReadOnlySpan<byte>(dataPtr, (int)fileLen));
                    }
                    finally
                    {
                        accessor.SafeMemoryMappedViewHandle.ReleasePointer();
                    }
                }
            }

            return new List<ChunkBoundary>(Chunk(fs));
        }

        public async IAsyncEnumerable<ChunkBoundary> ChunkAsync(
            Stream stream,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(stream);

            int bufferSize = Math.Max(1024 * 1024, _maxChunkSize * 2);
            byte[] readBuffer = ArrayPool<byte>.Shared.Rent(bufferSize);

            long currentOffset = 0;
            int currentChunkLength = 0;
            ulong gearHash = 0;

            try
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int bytesRead = await stream.ReadAsync(readBuffer.AsMemory(0, bufferSize), cancellationToken).ConfigureAwait(false);
                    if (bytesRead == 0)
                    {
                        break;
                    }

                    int bufferIndex = 0;
                    while (bufferIndex < bytesRead)
                    {
                        int skipTarget = Math.Max(0, _minChunkSize - 64);
                        if (currentChunkLength < skipTarget)
                        {
                            int canSkip = Math.Min(bytesRead - bufferIndex, skipTarget - currentChunkLength);
                            if (canSkip > 0)
                            {
                                bufferIndex += canSkip;
                                currentChunkLength += canSkip;
                                continue;
                            }
                        }

                        byte b = readBuffer[bufferIndex++];
                        gearHash = unchecked((gearHash << 1) + GearTable[b]);
                        currentChunkLength++;

                        if (currentChunkLength >= _minChunkSize)
                        {
                            ulong mask = currentChunkLength < _targetChunkSize ? _hardMask : _easyMask;
                            if ((gearHash & mask) == 0 || currentChunkLength >= _maxChunkSize)
                            {
                                yield return new ChunkBoundary(currentOffset, currentChunkLength, gearHash);
                                currentOffset += currentChunkLength;
                                currentChunkLength = 0;
                                gearHash = 0;
                            }
                        }
                    }
                }

                if (currentChunkLength > 0)
                {
                    if (currentChunkLength <= _minChunkSize && stream.CanSeek)
                    {
                        stream.Seek(currentOffset, SeekOrigin.Begin);
                        await stream.ReadExactlyAsync(readBuffer.AsMemory(0, currentChunkLength), cancellationToken).ConfigureAwait(false);
                        gearHash = RollSpan(0, readBuffer.AsSpan(0, currentChunkLength));
                    }
                    yield return new ChunkBoundary(currentOffset, currentChunkLength, gearHash);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(readBuffer);
            }
        }

        public IEnumerable<ChunkBoundary> Chunk(Stream stream)
        {
            ArgumentNullException.ThrowIfNull(stream);

            int bufferSize = Math.Max(1024 * 1024, _maxChunkSize * 2);
            byte[] readBuffer = ArrayPool<byte>.Shared.Rent(bufferSize);

            long currentOffset = 0;
            int currentChunkLength = 0;
            ulong gearHash = 0;

            try
            {
                while (true)
                {
                    int bytesRead = stream.Read(readBuffer, 0, bufferSize);
                    if (bytesRead == 0)
                    {
                        break;
                    }

                    int bufferIndex = 0;
                    while (bufferIndex < bytesRead)
                    {
                        int skipTarget = Math.Max(0, _minChunkSize - 64);
                        if (currentChunkLength < skipTarget)
                        {
                            int canSkip = Math.Min(bytesRead - bufferIndex, skipTarget - currentChunkLength);
                            if (canSkip > 0)
                            {
                                bufferIndex += canSkip;
                                currentChunkLength += canSkip;
                                continue;
                            }
                        }

                        byte b = readBuffer[bufferIndex++];
                        gearHash = unchecked((gearHash << 1) + GearTable[b]);
                        currentChunkLength++;

                        if (currentChunkLength >= _minChunkSize)
                        {
                            ulong mask = currentChunkLength < _targetChunkSize ? _hardMask : _easyMask;
                            if ((gearHash & mask) == 0 || currentChunkLength >= _maxChunkSize)
                            {
                                yield return new ChunkBoundary(currentOffset, currentChunkLength, gearHash);
                                currentOffset += currentChunkLength;
                                currentChunkLength = 0;
                                gearHash = 0;
                            }
                        }
                    }
                }

                if (currentChunkLength > 0)
                {
                    if (currentChunkLength <= _minChunkSize && stream.CanSeek)
                    {
                        stream.Seek(currentOffset, SeekOrigin.Begin);
                        stream.ReadExactly(readBuffer, 0, currentChunkLength);
                        gearHash = RollSpan(0, readBuffer.AsSpan(0, currentChunkLength));
                    }
                    yield return new ChunkBoundary(currentOffset, currentChunkLength, gearHash);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(readBuffer);
            }
        }

        public async IAsyncEnumerable<ChunkBoundary> ChunkFileAsync(
            string filePath,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            await using var fs = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 1,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            await foreach (var chunk in ChunkAsync(fs, cancellationToken).ConfigureAwait(false))
            {
                yield return chunk;
            }
        }

        public (ulong FileHash, List<ChunkBoundary> Chunks) ChunkWithHashes(
            ReadOnlyMemory<byte> memory,
            long seed = XXH3Hasher.Seed) => ChunkWithHashes(memory.Span, seed);

        public (ulong FileHash, List<ChunkBoundary> Chunks) ChunkWithHashes(
            ReadOnlySpan<byte> span,
            long seed = XXH3Hasher.Seed)
        {
            ulong fileHash = XxHash3.HashToUInt64(span, seed);
            var list = new List<ChunkBoundary>();
            int total = span.Length;
            int offset = 0;
            ref ulong tableRef = ref MemoryMarshal.GetArrayDataReference(GearTable);
            ref byte dataRef = ref MemoryMarshal.GetReference(span);

            while (offset < total)
            {
                int remaining = total - offset;
                if (remaining <= _minChunkSize)
                {
                    ulong finalGearHash = RollSpan(0, span.Slice(offset, remaining));
                    ulong finalContentHash = XxHash3.HashToUInt64(span.Slice(offset, remaining), seed);
                    list.Add(new ChunkBoundary(offset, remaining, finalGearHash, finalContentHash));
                    break;
                }

                int skip = Math.Max(0, _minChunkSize - 64);
                int chunkLen = skip;
                ulong gearHash = 0;

                int preRollEnd = Math.Min(remaining, _minChunkSize);
                while (chunkLen < preRollEnd)
                {
                    byte b = Unsafe.Add(ref dataRef, (nint)(offset + chunkLen++));
                    gearHash = unchecked((gearHash << 1) + Unsafe.Add(ref tableRef, (nint)b));
                }

                ulong maskAtMin = chunkLen < _targetChunkSize ? _hardMask : _easyMask;
                if ((gearHash & maskAtMin) == 0)
                {
                    ulong contentHash = XxHash3.HashToUInt64(span.Slice(offset, chunkLen), seed);
                    list.Add(new ChunkBoundary(offset, chunkLen, gearHash, contentHash));
                    offset += chunkLen;
                    continue;
                }

                int maxLen = Math.Min(remaining, _maxChunkSize);
                bool cutFound = false;

                int hardEnd = Math.Min(maxLen, _targetChunkSize - 1);
                while (chunkLen < hardEnd)
                {
                    byte b = Unsafe.Add(ref dataRef, (nint)(offset + chunkLen++));
                    gearHash = unchecked((gearHash << 1) + Unsafe.Add(ref tableRef, (nint)b));
                    if ((gearHash & _hardMask) == 0)
                    {
                        ulong contentHash = XxHash3.HashToUInt64(span.Slice(offset, chunkLen), seed);
                        list.Add(new ChunkBoundary(offset, chunkLen, gearHash, contentHash));
                        offset += chunkLen;
                        cutFound = true;
                        break;
                    }
                }

                if (cutFound) continue;

                while (chunkLen < maxLen)
                {
                    byte b = Unsafe.Add(ref dataRef, (nint)(offset + chunkLen++));
                    gearHash = unchecked((gearHash << 1) + Unsafe.Add(ref tableRef, (nint)b));
                    if ((gearHash & _easyMask) == 0)
                    {
                        ulong contentHash = XxHash3.HashToUInt64(span.Slice(offset, chunkLen), seed);
                        list.Add(new ChunkBoundary(offset, chunkLen, gearHash, contentHash));
                        offset += chunkLen;
                        cutFound = true;
                        break;
                    }
                }

                if (cutFound) continue;

                ulong maxContentHash = XxHash3.HashToUInt64(span.Slice(offset, chunkLen), seed);
                list.Add(new ChunkBoundary(offset, chunkLen, gearHash, maxContentHash));
                offset += chunkLen;
            }

            return (fileHash, list);
        }

        public (ulong FileHash, List<ChunkBoundary> Chunks) ChunkWithHashes(
            Stream stream,
            long seed = XXH3Hasher.Seed)
        {
            ArgumentNullException.ThrowIfNull(stream);

            int bufferSize = Math.Max(1024 * 1024, _maxChunkSize * 2);
            byte[] readBuffer = ArrayPool<byte>.Shared.Rent(bufferSize);

            var fileHasher = new XxHash3(seed);
            var chunkHasher = new XxHash3(seed);
            var list = new List<ChunkBoundary>();

            long currentOffset = 0;
            int currentChunkLength = 0;
            ulong gearHash = 0;

            try
            {
                while (true)
                {
                    int bytesRead = stream.Read(readBuffer, 0, bufferSize);
                    if (bytesRead == 0)
                    {
                        break;
                    }

                    fileHasher.Append(readBuffer.AsSpan(0, bytesRead));

                    int bufferIndex = 0;
                    int chunkSegmentStart = 0;

                    while (bufferIndex < bytesRead)
                    {
                        int skipTarget = Math.Max(0, _minChunkSize - 64);
                        if (currentChunkLength < skipTarget)
                        {
                            int canSkip = Math.Min(bytesRead - bufferIndex, skipTarget - currentChunkLength);
                            if (canSkip > 0)
                            {
                                bufferIndex += canSkip;
                                currentChunkLength += canSkip;
                                continue;
                            }
                        }

                        byte b = readBuffer[bufferIndex++];
                        gearHash = unchecked((gearHash << 1) + GearTable[b]);
                        currentChunkLength++;

                        if (currentChunkLength >= _minChunkSize)
                        {
                            ulong mask = currentChunkLength < _targetChunkSize ? _hardMask : _easyMask;
                            if ((gearHash & mask) == 0 || currentChunkLength >= _maxChunkSize)
                            {
                                int segLen = bufferIndex - chunkSegmentStart;
                                if (segLen > 0)
                                {
                                    chunkHasher.Append(readBuffer.AsSpan(chunkSegmentStart, segLen));
                                }

                                ulong chunkContentHash = chunkHasher.GetCurrentHashAsUInt64();
                                chunkHasher.Reset();

                                list.Add(new ChunkBoundary(currentOffset, currentChunkLength, gearHash, chunkContentHash));

                                currentOffset += currentChunkLength;
                                currentChunkLength = 0;
                                gearHash = 0;
                                chunkSegmentStart = bufferIndex;
                            }
                        }
                    }

                    int remainingInBuffer = bytesRead - chunkSegmentStart;
                    if (remainingInBuffer > 0)
                    {
                        chunkHasher.Append(readBuffer.AsSpan(chunkSegmentStart, remainingInBuffer));
                    }
                }

                if (currentChunkLength > 0)
                {
                    if (currentChunkLength <= _minChunkSize && stream.CanSeek)
                    {
                        stream.Seek(currentOffset, SeekOrigin.Begin);
                        stream.ReadExactly(readBuffer, 0, currentChunkLength);
                        gearHash = RollSpan(0, readBuffer.AsSpan(0, currentChunkLength));
                    }
                    ulong chunkContentHash = chunkHasher.GetCurrentHashAsUInt64();
                    list.Add(new ChunkBoundary(currentOffset, currentChunkLength, gearHash, chunkContentHash));
                }

                ulong fileHash = fileHasher.GetCurrentHashAsUInt64();
                return (fileHash, list);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(readBuffer);
            }
        }

        public async Task<(ulong FileHash, List<ChunkBoundary> Chunks)> ChunkWithHashesAsync(
            Stream stream,
            long seed = XXH3Hasher.Seed,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(stream);

            int bufferSize = Math.Max(1024 * 1024, _maxChunkSize * 2);
            byte[] readBuffer = ArrayPool<byte>.Shared.Rent(bufferSize);

            var fileHasher = new XxHash3(seed);
            var chunkHasher = new XxHash3(seed);
            var list = new List<ChunkBoundary>();

            long currentOffset = 0;
            int currentChunkLength = 0;
            ulong gearHash = 0;

            try
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int bytesRead = await stream.ReadAsync(readBuffer.AsMemory(0, bufferSize), cancellationToken).ConfigureAwait(false);
                    if (bytesRead == 0)
                    {
                        break;
                    }

                    fileHasher.Append(readBuffer.AsSpan(0, bytesRead));

                    int bufferIndex = 0;
                    int chunkSegmentStart = 0;

                    while (bufferIndex < bytesRead)
                    {
                        int skipTarget = Math.Max(0, _minChunkSize - 64);
                        if (currentChunkLength < skipTarget)
                        {
                            int canSkip = Math.Min(bytesRead - bufferIndex, skipTarget - currentChunkLength);
                            if (canSkip > 0)
                            {
                                bufferIndex += canSkip;
                                currentChunkLength += canSkip;
                                continue;
                            }
                        }

                        byte b = readBuffer[bufferIndex++];
                        gearHash = unchecked((gearHash << 1) + GearTable[b]);
                        currentChunkLength++;

                        if (currentChunkLength >= _minChunkSize)
                        {
                            ulong mask = currentChunkLength < _targetChunkSize ? _hardMask : _easyMask;
                            if ((gearHash & mask) == 0 || currentChunkLength >= _maxChunkSize)
                            {
                                int segLen = bufferIndex - chunkSegmentStart;
                                if (segLen > 0)
                                {
                                    chunkHasher.Append(readBuffer.AsSpan(chunkSegmentStart, segLen));
                                }

                                ulong chunkContentHash = chunkHasher.GetCurrentHashAsUInt64();
                                chunkHasher.Reset();

                                list.Add(new ChunkBoundary(currentOffset, currentChunkLength, gearHash, chunkContentHash));

                                currentOffset += currentChunkLength;
                                currentChunkLength = 0;
                                gearHash = 0;
                                chunkSegmentStart = bufferIndex;
                            }
                        }
                    }

                    int remainingInBuffer = bytesRead - chunkSegmentStart;
                    if (remainingInBuffer > 0)
                    {
                        chunkHasher.Append(readBuffer.AsSpan(chunkSegmentStart, remainingInBuffer));
                    }
                }

                if (currentChunkLength > 0)
                {
                    if (currentChunkLength <= _minChunkSize && stream.CanSeek)
                    {
                        stream.Seek(currentOffset, SeekOrigin.Begin);
                        await stream.ReadExactlyAsync(readBuffer.AsMemory(0, currentChunkLength), cancellationToken).ConfigureAwait(false);
                        gearHash = RollSpan(0, readBuffer.AsSpan(0, currentChunkLength));
                    }
                    ulong chunkContentHash = chunkHasher.GetCurrentHashAsUInt64();
                    list.Add(new ChunkBoundary(currentOffset, currentChunkLength, gearHash, chunkContentHash));
                }

                ulong fileHash = fileHasher.GetCurrentHashAsUInt64();
                return (fileHash, list);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(readBuffer);
            }
        }

        public FileChunkResult ChunkFileWithHashes(
            string filePath,
            long seed = XXH3Hasher.Seed)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            long fileLen = fs.Length;
            if (fileLen == 0)
            {
                ulong emptyHash = XxHash3.HashToUInt64([], seed);
                return new FileChunkResult(filePath, 0, emptyHash, []);
            }

            if (fileLen <= int.MaxValue)
            {
                using var mmf = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile(
                    fs, null, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
                using var accessor = mmf.CreateViewAccessor(0, fileLen, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read);
                unsafe
                {
                    byte* ptr = null;
                    accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
                    try
                    {
                        byte* dataPtr = ptr + accessor.PointerOffset;
                        var (fileHash, chunks) = ChunkWithHashes(new ReadOnlySpan<byte>(dataPtr, (int)fileLen), seed);
                        return new FileChunkResult(filePath, fileLen, fileHash, chunks);
                    }
                    finally
                    {
                        accessor.SafeMemoryMappedViewHandle.ReleasePointer();
                    }
                }
            }

            var (streamFileHash, streamChunks) = ChunkWithHashes(fs, seed);
            return new FileChunkResult(filePath, fileLen, streamFileHash, streamChunks);
        }

        public async Task<FileChunkResult> ChunkFileWithHashesAsync(
            string filePath,
            long seed = XXH3Hasher.Seed,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            await using var fs = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 1,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            long fileLen = fs.Length;
            if (fileLen == 0)
            {
                ulong emptyHash = XxHash3.HashToUInt64([], seed);
                return new FileChunkResult(filePath, 0, emptyHash, []);
            }

            var (fileHash, chunks) = await ChunkWithHashesAsync(fs, seed, cancellationToken).ConfigureAwait(false);
            return new FileChunkResult(filePath, fileLen, fileHash, chunks);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int AlignUp(int value, int alignment)
        {
            if (alignment < 512 || !BitOperations.IsPow2((uint)alignment))
            {
                alignment = SectorAlignment;
            }
            return (value + alignment - 1) & ~(alignment - 1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static long AlignUp(long value, long alignment)
        {
            if (alignment < 512 || !BitOperations.IsPow2((ulong)alignment))
            {
                alignment = SectorAlignment;
            }
            return (value + alignment - 1) & ~(alignment - 1);
        }

        private static ulong CreateMask(int bits)
        {
            if (bits <= 0) return 0;
            if (bits >= 64) return ulong.MaxValue;
            return (1UL << bits) - 1;
        }

        private static ulong[] CreateGearTable()
        {
            var table = new ulong[256];
            ulong state = 0x243F6A8885A308D3UL;
            for (int i = 0; i < table.Length; i++)
            {
                state = unchecked(state + 0x9E3779B97F4A7C15UL);
                ulong z = state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                table[i] = z ^ (z >> 31);
            }
            return table;
        }
    }
}

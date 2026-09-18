using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FilesCompiler
{
    public sealed class CdcDedupAnalyzer
    {
        public sealed class Settings
        {
            public int MinChunkSize { get; init; } = 32 * 1024;
            public int AverageChunkSize { get; init; } = 128 * 1024;
            public int MaxChunkSize { get; init; } = 512 * 1024;
            public int Normalization { get; init; } = 2;
            public int ReadBufferSize { get; init; } = 4 * 1024 * 1024;
            public int TopDuplicates { get; init; } = 20;
            public int TopModifiedFiles { get; init; } = 15;

            public static Settings FromOptions(RollingGearHashOptions options) => new()
            {
                MinChunkSize = options.MinChunkSize,
                AverageChunkSize = options.TargetChunkSize,
                MaxChunkSize = options.MaxChunkSize,
                Normalization = options.Normalization,
                ReadBufferSize = Math.Max(4 * 1024 * 1024, options.MaxChunkSize * 2)
            };

            public static Settings FromProfile(ProjectChunkProfile profile) =>
                FromOptions(profile.ToRollingGearHashOptions());

            public static Settings CreateAdaptive(string directoryPath)
            {
                var profile = RollingGearHash.AnalyzeProject(directoryPath);
                return FromProfile(profile);
            }

            public static Settings CreateAdaptiveForUpdate(string baseDir, string updateDir)
            {
                var baseProf = RollingGearHash.AnalyzeProject(baseDir);
                var updateProf = RollingGearHash.AnalyzeProject(updateDir);
                long maxBytes = Math.Max(baseProf.TotalBytes, updateProf.TotalBytes);
                int align = Math.Max(baseProf.Alignment, updateProf.Alignment);
                var options = RollingGearHash.CalculateAdaptiveOptions(maxBytes, align);
                return FromOptions(options);
            }
        }

        public enum FileDiffStatus
        {
            Unchanged,
            Renamed,
            Modified,
            Added,
            Deleted
        }

        public sealed record DuplicateChunkInfo(
            string Sha256,
            int ChunkSize,
            long Occurrences,
            long BytesSaved,
            string FirstFile,
            long FirstOffset);

        public sealed record FileDiffInfo(
            string RelativePath,
            FileDiffStatus Status,
            long UpdateSize,
            long BaseSize,
            int TotalChunks,
            int ReusedChunks,
            int NewChunks,
            long ReusedBytes,
            long NewBytes,
            string? MatchedBasePath = null)
        {
            public double ReusabilityPercent =>
                UpdateSize == 0 ? 100.0 : (double)ReusedBytes * 100.0 / UpdateSize;

            public double NewDataPercent =>
                UpdateSize == 0 ? 0.0 : (double)NewBytes * 100.0 / UpdateSize;
        }

        public sealed class Report
        {
            public required string Folder { get; init; }
            public required Settings Configuration { get; init; }

            public long FilesScanned { get; init; }
            public long EmptyFiles { get; init; }
            public long TotalBytes { get; init; }
            public long TotalChunks { get; init; }
            public long UniqueChunks { get; init; }
            public long DuplicateChunkOccurrences { get; init; }
            public long DuplicateGroups { get; init; }

            public long UniqueBytes { get; init; }
            public long BytesSaved { get; init; }

            public int SmallestChunk { get; init; }
            public int LargestChunk { get; init; }
            public double AverageActualChunkSize { get; init; }

            public long ContentDefinedBoundaries { get; init; }
            public long ForcedMaxBoundaries { get; init; }
            public long EndOfFileChunks { get; init; }

            public TimeSpan Elapsed { get; init; }

            public IReadOnlyList<DuplicateChunkInfo> TopDuplicateChunks { get; init; } = [];

            public double DeduplicationPercent =>
                TotalBytes == 0 ? 0 : BytesSaved * 100.0 / TotalBytes;

            public double UniquePercent =>
                TotalBytes == 0 ? 100 : UniqueBytes * 100.0 / TotalBytes;

            public double DeduplicationRatio =>
                UniqueBytes == 0 ? 1 : (double)TotalBytes / UniqueBytes;

            public double ThroughputMiBPerSecond =>
                Elapsed.TotalSeconds <= 0
                    ? 0
                    : TotalBytes / 1024.0 / 1024.0 / Elapsed.TotalSeconds;

            public override string ToString()
            {
                var sb = new StringBuilder();

                sb.AppendLine();
                sb.AppendLine("============================================================");
                sb.AppendLine(" GAME CDC DEDUPLICATION REPORT");
                sb.AppendLine("============================================================");
                sb.AppendLine();

                sb.AppendLine($"Folder:                 {Folder}");
                sb.AppendLine();

                sb.AppendLine("CDC configuration:");
                sb.AppendLine($"  Minimum:               {FormatBytes(Configuration.MinChunkSize)}");
                sb.AppendLine($"  Target average:        {FormatBytes(Configuration.AverageChunkSize)}");
                sb.AppendLine($"  Maximum:               {FormatBytes(Configuration.MaxChunkSize)}");
                sb.AppendLine($"  Normalization:         {Configuration.Normalization}");
                sb.AppendLine();

                sb.AppendLine("Input:");
                sb.AppendLine($"  Files scanned:         {FilesScanned:N0}");
                sb.AppendLine($"  Empty files:           {EmptyFiles:N0}");
                sb.AppendLine($"  Original size:         {FormatBytes(TotalBytes)}");
                sb.AppendLine();

                sb.AppendLine("Chunks:");
                sb.AppendLine($"  Total chunks:          {TotalChunks:N0}");
                sb.AppendLine($"  Unique chunks:         {UniqueChunks:N0}");
                sb.AppendLine($"  Duplicate occurrences: {DuplicateChunkOccurrences:N0}");
                sb.AppendLine($"  Duplicate groups:      {DuplicateGroups:N0}");
                sb.AppendLine();

                sb.AppendLine($"  Smallest chunk:        {FormatBytes(SmallestChunk)}");
                sb.AppendLine($"  Average chunk:         {FormatBytes((long)AverageActualChunkSize)}");
                sb.AppendLine($"  Largest chunk:         {FormatBytes(LargestChunk)}");
                sb.AppendLine();

                sb.AppendLine("Boundary reasons:");
                sb.AppendLine($"  Gear/content boundary: {ContentDefinedBoundaries:N0}");
                sb.AppendLine($"  Forced at maximum:     {ForcedMaxBoundaries:N0}");
                sb.AppendLine($"  End-of-file:           {EndOfFileChunks:N0}");
                sb.AppendLine();

                sb.AppendLine("DEDUPLICATION RESULT:");
                sb.AppendLine();
                sb.AppendLine($"  Original:              {FormatBytes(TotalBytes)}");
                sb.AppendLine($"  After exact dedup:     {FormatBytes(UniqueBytes)}");
                sb.AppendLine($"  SAVED:                 {FormatBytes(BytesSaved)}");
                sb.AppendLine($"  SAVED %:               {DeduplicationPercent:F3}%");
                sb.AppendLine($"  Dedup ratio:           {DeduplicationRatio:F4}x");
                sb.AppendLine();

                sb.AppendLine("Performance:");
                sb.AppendLine($"  Time:                  {Elapsed}");
                sb.AppendLine($"  Throughput:            {ThroughputMiBPerSecond:F1} MiB/s");

                if (TopDuplicateChunks.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("TOP DUPLICATE CHUNKS:");
                    sb.AppendLine();

                    int index = 1;
                    foreach (DuplicateChunkInfo duplicate in TopDuplicateChunks)
                    {
                        sb.AppendLine($"  #{index++}");
                        sb.AppendLine($"    Size:        {FormatBytes(duplicate.ChunkSize)}");
                        sb.AppendLine($"    Occurrences: {duplicate.Occurrences:N0}");
                        sb.AppendLine($"    Saved:       {FormatBytes(duplicate.BytesSaved)}");
                        sb.AppendLine($"    SHA-256:     {duplicate.Sha256}");
                        sb.AppendLine($"    First file:  {duplicate.FirstFile}");
                        sb.AppendLine($"    Offset:      {duplicate.FirstOffset:N0}");
                        sb.AppendLine();
                    }
                }

                sb.AppendLine("============================================================");
                return sb.ToString();
            }
        }

        public sealed class UpdateReport
        {
            public required string BaseFolder { get; init; }
            public required string UpdateFolder { get; init; }
            public required Settings Configuration { get; init; }

            public long BaseFilesCount { get; init; }
            public long BaseEmptyFilesCount { get; init; }
            public long BaseTotalBytes { get; init; }
            public long BaseTotalChunks { get; init; }
            public long BaseUniqueChunks { get; init; }
            public long BaseUniqueBytes { get; init; }

            public long UpdateFilesCount { get; init; }
            public long UpdateEmptyFilesCount { get; init; }
            public long UpdateTotalBytes { get; init; }
            public long UpdateTotalChunks { get; init; }
            public long UpdateUniqueChunks { get; init; }
            public long UpdateUniqueBytes { get; init; }

            public long ReusedChunksCount { get; init; }
            public long ReusedBytes { get; init; }
            public long ReusedUniqueChunksCount { get; init; }

            public long NewChunksCount { get; init; }
            public long NewBytes { get; init; }
            public long NewUniqueChunksCount { get; init; }
            public long NewUniqueBytes { get; init; }

            public long UpdateInternalDedupBytes { get; init; }
            public long BaseRetainedBytes { get; init; }
            public long BaseObsoleteBytes { get; init; }

            public int UnchangedFilesCount { get; init; }
            public long UnchangedFilesBytes { get; init; }

            public int RenamedFilesCount { get; init; }
            public long RenamedFilesBytes { get; init; }

            public int ModifiedFilesCount { get; init; }
            public long ModifiedFilesBytes { get; init; }
            public long ModifiedFilesReusedBytes { get; init; }
            public long ModifiedFilesNewBytes { get; init; }

            public int AddedFilesCount { get; init; }
            public long AddedFilesBytes { get; init; }
            public long AddedFilesReusedBytes { get; init; }
            public long AddedFilesNewBytes { get; init; }

            public int DeletedFilesCount { get; init; }
            public long DeletedFilesBytes { get; init; }

            public IReadOnlyList<FileDiffInfo> TopModifiedFiles { get; init; } = [];
            public IReadOnlyList<FileDiffInfo> TopReusedFiles { get; init; } = [];
            public IReadOnlyList<FileDiffInfo> AllFilesDiff { get; init; } = [];
            public IReadOnlyList<DuplicateChunkInfo> TopReusedChunks { get; init; } = [];

            public int SmallestChunk { get; init; }
            public int LargestChunk { get; init; }
            public double AverageActualChunkSize { get; init; }
            public long ContentDefinedBoundaries { get; init; }
            public long ForcedMaxBoundaries { get; init; }
            public long EndOfFileChunks { get; init; }

            public TimeSpan BaseScanElapsed { get; init; }
            public TimeSpan UpdateScanElapsed { get; init; }
            public TimeSpan TotalElapsed { get; init; }

            public double ReusabilityPercent =>
                UpdateTotalBytes == 0 ? 100.0 : (double)ReusedBytes * 100.0 / UpdateTotalBytes;

            public double ReusedChunksPercent =>
                UpdateTotalChunks == 0 ? 100.0 : (double)ReusedChunksCount * 100.0 / UpdateTotalChunks;

            public double NewBytesPercent =>
                UpdateTotalBytes == 0 ? 0.0 : (double)NewBytes * 100.0 / UpdateTotalBytes;

            public double DownloadPayloadReductionPercent =>
                UpdateTotalBytes == 0
                    ? 100.0
                    : (1.0 - ((double)NewUniqueBytes / UpdateTotalBytes)) * 100.0;

            public double BaseRetentionPercent =>
                BaseTotalBytes == 0 ? 0.0 : (double)BaseRetainedBytes * 100.0 / BaseTotalBytes;

            public double ThroughputMiBPerSecond =>
                TotalElapsed.TotalSeconds <= 0
                    ? 0
                    : (BaseTotalBytes + UpdateTotalBytes) / 1024.0 / 1024.0 / TotalElapsed.TotalSeconds;

            public override string ToString()
            {
                var sb = new StringBuilder();

                sb.AppendLine();
                sb.AppendLine("================================================================================");
                sb.AppendLine(" CDC UPDATE & REUSABILITY ANALYSIS REPORT");
                sb.AppendLine("================================================================================");
                sb.AppendLine();

                sb.AppendLine($"Base Version (V1):     {BaseFolder}");
                sb.AppendLine($"Update Version (V2):   {UpdateFolder}");
                sb.AppendLine();

                sb.AppendLine("CDC Configuration:");
                sb.AppendLine($"  Min Chunk Size:      {FormatBytes(Configuration.MinChunkSize)}");
                sb.AppendLine($"  Target Average:      {FormatBytes(Configuration.AverageChunkSize)}");
                sb.AppendLine($"  Max Chunk Size:      {FormatBytes(Configuration.MaxChunkSize)}");
                sb.AppendLine($"  Normalization:       {Configuration.Normalization}");
                sb.AppendLine();

                sb.AppendLine("--------------------------------------------------------------------------------");
                sb.AppendLine(" VERSION OVERVIEW");
                sb.AppendLine("--------------------------------------------------------------------------------");
                sb.AppendLine($"  Base (V1):           {FormatBytes(BaseTotalBytes),10} | {BaseFilesCount,6:N0} files | {BaseTotalChunks,8:N0} chunks ({BaseUniqueChunks:N0} unique)");
                sb.AppendLine($"  Update (V2):         {FormatBytes(UpdateTotalBytes),10} | {UpdateFilesCount,6:N0} files | {UpdateTotalChunks,8:N0} chunks ({UpdateUniqueChunks:N0} unique)");
                sb.AppendLine();

                sb.AppendLine("--------------------------------------------------------------------------------");
                sb.AppendLine(" UPDATE REUSABILITY & PATCH EFFICIENCY (CDC)");
                sb.AppendLine("--------------------------------------------------------------------------------");
                sb.AppendLine($"  Update Total Size:                 {FormatBytes(UpdateTotalBytes)}");
                sb.AppendLine($"  Reused from Base (V1):             {FormatBytes(ReusedBytes),10}  ({ReusabilityPercent:F2}% of V2)");
                sb.AppendLine($"  Reused Chunks:                     {ReusedChunksCount,10:N0}  ({ReusedChunksPercent:F2}% of total chunks)");
                sb.AppendLine($"  Unique Chunks Reused:              {ReusedUniqueChunksCount,10:N0}");
                sb.AppendLine();
                sb.AppendLine($"  New Chunks (Occurrences):          {NewChunksCount,10:N0}  ({(100.0 - ReusedChunksPercent):F2}%)");
                sb.AppendLine($"  New Bytes (Raw):                   {FormatBytes(NewBytes),10}  ({NewBytesPercent:F2}%)");
                sb.AppendLine($"  New Unique Chunks to Transfer:     {NewUniqueChunksCount,10:N0}");
                sb.AppendLine($"  NET PATCH DOWNLOAD PAYLOAD:        {FormatBytes(NewUniqueBytes),10}  (Unique new chunks)");
                sb.AppendLine($"  PATCH DOWNLOAD REDUCTION:          {DownloadPayloadReductionPercent,9:F2}%  (Saved vs full download)");
                sb.AppendLine();
                sb.AppendLine($"  Base Retention:                    {FormatBytes(BaseRetainedBytes),10}  ({BaseRetentionPercent:F2}% of V1 retained)");
                sb.AppendLine($"  Base Obsolete / Churn:             {FormatBytes(BaseObsoleteBytes),10}  ({(100.0 - BaseRetentionPercent):F2}% discarded)");
                sb.AppendLine();

                sb.AppendLine("--------------------------------------------------------------------------------");
                sb.AppendLine(" FILE-LEVEL CHANGES SUMMARY");
                sb.AppendLine("--------------------------------------------------------------------------------");
                sb.AppendLine($"  Unchanged Files:      {UnchangedFilesCount,6:N0} files  ({FormatBytes(UnchangedFilesBytes)})");
                if (RenamedFilesCount > 0)
                {
                    sb.AppendLine($"  Renamed/Moved Files:  {RenamedFilesCount,6:N0} files  ({FormatBytes(RenamedFilesBytes)})");
                }
                sb.AppendLine($"  Modified Files:       {ModifiedFilesCount,6:N0} files  ({FormatBytes(ModifiedFilesBytes)})");
                if (ModifiedFilesCount > 0)
                {
                    sb.AppendLine($"    -> Reused inside:   {FormatBytes(ModifiedFilesReusedBytes)} ({(ModifiedFilesBytes == 0 ? 0 : (double)ModifiedFilesReusedBytes * 100.0 / ModifiedFilesBytes):F2}%)");
                    sb.AppendLine($"    -> New data inside: {FormatBytes(ModifiedFilesNewBytes)} ({(ModifiedFilesBytes == 0 ? 0 : (double)ModifiedFilesNewBytes * 100.0 / ModifiedFilesBytes):F2}%)");
                }
                sb.AppendLine($"  Added Files:          {AddedFilesCount,6:N0} files  ({FormatBytes(AddedFilesBytes)})");
                if (AddedFilesCount > 0 && AddedFilesReusedBytes > 0)
                {
                    sb.AppendLine($"    -> Shared chunks:   {FormatBytes(AddedFilesReusedBytes)} reused from Base");
                }
                sb.AppendLine($"  Deleted Files:        {DeletedFilesCount,6:N0} files  ({FormatBytes(DeletedFilesBytes)})");
                sb.AppendLine();

                if (TopModifiedFiles.Count > 0)
                {
                    sb.AppendLine("--------------------------------------------------------------------------------");
                    sb.AppendLine(" TOP MODIFIED FILES BY NEW DOWNLOAD BYTES (HEAVIEST PATCHES)");
                    sb.AppendLine("--------------------------------------------------------------------------------");
                    int rank = 1;
                    foreach (var file in TopModifiedFiles)
                    {
                        sb.AppendLine($"  #{rank++,2} {file.RelativePath}");
                        sb.AppendLine($"      Size: {FormatBytes(file.UpdateSize)} | New: {FormatBytes(file.NewBytes)} ({file.NewDataPercent:F1}%) | Reused: {FormatBytes(file.ReusedBytes)} ({file.ReusabilityPercent:F1}%) | Chunks: {file.ReusedChunks}/{file.TotalChunks} reused");
                    }
                    sb.AppendLine();
                }

                if (TopReusedFiles.Count > 0)
                {
                    sb.AppendLine("--------------------------------------------------------------------------------");
                    sb.AppendLine(" TOP MODIFIED FILES WITH HIGHEST REUSE (CDC SAVINGS)");
                    sb.AppendLine("--------------------------------------------------------------------------------");
                    int rank = 1;
                    foreach (var file in TopReusedFiles)
                    {
                        sb.AppendLine($"  #{rank++,2} {file.RelativePath}");
                        sb.AppendLine($"      Size: {FormatBytes(file.UpdateSize)} | Reused: {FormatBytes(file.ReusedBytes)} ({file.ReusabilityPercent:F1}%) | New: {FormatBytes(file.NewBytes)} | Chunks: {file.ReusedChunks}/{file.TotalChunks} reused");
                    }
                    sb.AppendLine();
                }

                sb.AppendLine("--------------------------------------------------------------------------------");
                sb.AppendLine(" CHUNK BOUNDARIES & HARDWARE PERFORMANCE");
                sb.AppendLine("--------------------------------------------------------------------------------");
                sb.AppendLine($"  Smallest Chunk:       {FormatBytes(SmallestChunk)}");
                sb.AppendLine($"  Average Chunk:        {FormatBytes((long)AverageActualChunkSize)}");
                sb.AppendLine($"  Largest Chunk:        {FormatBytes(LargestChunk)}");
                sb.AppendLine($"  Boundaries (Gear):    {ContentDefinedBoundaries:N0}");
                sb.AppendLine($"  Boundaries (Forced):  {ForcedMaxBoundaries:N0}");
                sb.AppendLine($"  Boundaries (EOF):     {EndOfFileChunks:N0}");
                sb.AppendLine($"  Base Scan Time:       {BaseScanElapsed}");
                sb.AppendLine($"  Update Scan Time:     {UpdateScanElapsed}");
                sb.AppendLine($"  Total Elapsed:        {TotalElapsed}");
                sb.AppendLine($"  I/O Throughput:       {ThroughputMiBPerSecond:F1} MiB/s");
                sb.AppendLine("================================================================================");

                return sb.ToString();
            }
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024)
                return $"{bytes:N0} B";

            double value = bytes;
            string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];
            int unit = 0;

            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }

            return $"{value:N2} {units[unit]}";
        }

        public static Task<Report> AnalyzeFolderAsync(
            string folder,
            Settings? settings = null,
            CancellationToken cancellationToken = default)
        {
            settings ??= Settings.CreateAdaptive(folder);
            return new CdcDedupAnalyzer(settings)
                .AnalyzeAsync(folder, cancellationToken);
        }

        public static Task<UpdateReport> AnalyzeUpdateAsync(
            string baseFolder,
            string updateFolder,
            Settings? settings = null,
            CancellationToken cancellationToken = default)
        {
            settings ??= Settings.CreateAdaptiveForUpdate(baseFolder, updateFolder);
            return new CdcDedupAnalyzer(settings)
                .AnalyzeAsync(baseFolder, updateFolder, cancellationToken);
        }

        private readonly Settings _settings;
        private readonly RollingGearHash _rollingGearHash;

        public CdcDedupAnalyzer(Settings? settings = null)
        {
            _settings = settings ?? new Settings();
            ValidateSettings(_settings);

            _rollingGearHash = new RollingGearHash(new RollingGearHashOptions
            {
                Alignment = RollingGearHash.SectorAlignment,
                MinChunkSize = _settings.MinChunkSize,
                TargetChunkSize = _settings.AverageChunkSize,
                MaxChunkSize = _settings.MaxChunkSize,
                Normalization = _settings.Normalization
            });
        }

        public async Task<Report> AnalyzeAsync(
            string folder,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(folder);
            string root = Path.GetFullPath(folder);

            if (!Directory.Exists(root))
            {
                throw new DirectoryNotFoundException($"Directory not found: {root}");
            }

            var stopwatch = Stopwatch.StartNew();
            var scanState = await ScanDirectoryAsync(root, cancellationToken);
            stopwatch.Stop();

            long uniqueChunks = scanState.Chunks.Count;
            long duplicateOccurrences = scanState.TotalChunks - uniqueChunks;

            var topDuplicates = scanState.Chunks
                .Where(x => x.Value.Occurrences > 1)
                .Select(x =>
                {
                    ChunkStat stat = x.Value;
                    return new DuplicateChunkInfo(
                        x.Key.ToHex(),
                        stat.Length,
                        stat.Occurrences,
                        (stat.Occurrences - 1) * stat.Length,
                        stat.FirstFile,
                        stat.FirstOffset);
                })
                .OrderByDescending(x => x.BytesSaved)
                .ThenByDescending(x => x.Occurrences)
                .Take(_settings.TopDuplicates)
                .ToArray();

            long duplicateGroups = scanState.Chunks.LongCount(x => x.Value.Occurrences > 1);

            return new Report
            {
                Folder = root,
                Configuration = _settings,
                FilesScanned = scanState.FilesScanned,
                EmptyFiles = scanState.EmptyFiles,
                TotalBytes = scanState.TotalBytes,
                TotalChunks = scanState.TotalChunks,
                UniqueChunks = uniqueChunks,
                DuplicateChunkOccurrences = duplicateOccurrences,
                DuplicateGroups = duplicateGroups,
                UniqueBytes = scanState.UniqueBytes,
                BytesSaved = scanState.TotalBytes - scanState.UniqueBytes,
                SmallestChunk = scanState.TotalChunks == 0 ? 0 : scanState.SmallestChunk,
                LargestChunk = scanState.LargestChunk,
                AverageActualChunkSize = scanState.TotalChunks == 0 ? 0 : (double)scanState.TotalBytes / scanState.TotalChunks,
                ContentDefinedBoundaries = scanState.ContentDefinedBoundaries,
                ForcedMaxBoundaries = scanState.ForcedMaxBoundaries,
                EndOfFileChunks = scanState.EndOfFileChunks,
                Elapsed = stopwatch.Elapsed,
                TopDuplicateChunks = topDuplicates
            };
        }

        public async Task<UpdateReport> AnalyzeAsync(
            string baseFolder,
            string updateFolder,
            CancellationToken cancellationToken = default)
        {
            return await AnalyzeUpdateInternalAsync(baseFolder, updateFolder, cancellationToken);
        }

        private async Task<UpdateReport> AnalyzeUpdateInternalAsync(
            string baseFolder,
            string updateFolder,
            CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(baseFolder);
            ArgumentException.ThrowIfNullOrWhiteSpace(updateFolder);

            string baseRoot = Path.GetFullPath(baseFolder);
            string updateRoot = Path.GetFullPath(updateFolder);

            if (!Directory.Exists(baseRoot))
                throw new DirectoryNotFoundException($"Base directory not found: {baseRoot}");

            if (!Directory.Exists(updateRoot))
                throw new DirectoryNotFoundException($"Update directory not found: {updateRoot}");

            var totalStopwatch = Stopwatch.StartNew();

            var baseStopwatch = Stopwatch.StartNew();
            var baseState = await ScanDirectoryAsync(baseRoot, cancellationToken);
            baseStopwatch.Stop();

            var updateStopwatch = Stopwatch.StartNew();
            var updateState = await ScanDirectoryAsync(updateRoot, cancellationToken);
            updateStopwatch.Stop();

            long reusedChunksCount = 0;
            long reusedBytes = 0;
            long newChunksCount = 0;
            long newBytes = 0;

            var reusedBaseChunkKeys = new HashSet<ChunkKey>();
            var newUpdateChunkKeys = new HashSet<ChunkKey>();
            var updateUniqueChunksTrack = new HashSet<ChunkKey>();
            long newUniqueBytes = 0;

            var baseFileByPath = baseState.Files;
            var baseFilesByContentHash = new Dictionary<ChunkKeyListHash, List<ScannedFileInfo>>();

            foreach (var baseFile in baseState.Files.Values)
            {
                var contentKey = baseFile.GetContentKey();
                if (!baseFilesByContentHash.TryGetValue(contentKey, out var list))
                {
                    list = [];
                    baseFilesByContentHash[contentKey] = list;
                }
                list.Add(baseFile);
            }

            var allDiffs = new List<FileDiffInfo>();
            var matchedBaseFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var updateFile in updateState.Files.Values)
            {
                int fileReusedChunks = 0;
                long fileReusedBytes = 0;
                int fileNewChunks = 0;
                long fileNewBytes = 0;

                foreach (var chunk in updateFile.Chunks)
                {
                    bool inBase = baseState.Chunks.ContainsKey(chunk.Key);

                    if (inBase)
                    {
                        reusedChunksCount++;
                        reusedBytes += chunk.Length;
                        fileReusedChunks++;
                        fileReusedBytes += chunk.Length;
                        reusedBaseChunkKeys.Add(chunk.Key);
                    }
                    else
                    {
                        newChunksCount++;
                        newBytes += chunk.Length;
                        fileNewChunks++;
                        fileNewBytes += chunk.Length;
                        newUpdateChunkKeys.Add(chunk.Key);

                        if (updateUniqueChunksTrack.Add(chunk.Key))
                        {
                            newUniqueBytes += chunk.Length;
                        }
                    }
                }

                FileDiffStatus status;
                string? matchedBasePath = null;
                long baseFileSize = 0;

                if (baseFileByPath.TryGetValue(updateFile.RelativePath, out var samePathBaseFile))
                {
                    matchedBaseFiles.Add(samePathBaseFile.RelativePath);
                    baseFileSize = samePathBaseFile.Length;

                    if (updateFile.Length == samePathBaseFile.Length && fileNewBytes == 0 && fileNewChunks == 0)
                    {
                        status = FileDiffStatus.Unchanged;
                    }
                    else
                    {
                        status = FileDiffStatus.Modified;
                    }
                }
                else
                {
                    var contentKey = updateFile.GetContentKey();
                    if (fileNewBytes == 0 &&
                        baseFilesByContentHash.TryGetValue(contentKey, out var candidates) &&
                        candidates.Count > 0)
                    {
                        var candidate = candidates.FirstOrDefault(c => !matchedBaseFiles.Contains(c.RelativePath)) ?? candidates[0];
                        matchedBaseFiles.Add(candidate.RelativePath);
                        matchedBasePath = candidate.RelativePath;
                        baseFileSize = candidate.Length;
                        status = FileDiffStatus.Renamed;
                    }
                    else
                    {
                        status = FileDiffStatus.Added;
                    }
                }

                allDiffs.Add(new FileDiffInfo(
                    updateFile.RelativePath,
                    status,
                    updateFile.Length,
                    baseFileSize,
                    updateFile.Chunks.Count,
                    fileReusedChunks,
                    fileNewChunks,
                    fileReusedBytes,
                    fileNewBytes,
                    matchedBasePath));
            }

            foreach (var baseFile in baseState.Files.Values)
            {
                if (!matchedBaseFiles.Contains(baseFile.RelativePath) && !updateState.Files.ContainsKey(baseFile.RelativePath))
                {
                    allDiffs.Add(new FileDiffInfo(
                        baseFile.RelativePath,
                        FileDiffStatus.Deleted,
                        0,
                        baseFile.Length,
                        baseFile.Chunks.Count,
                        0,
                        0,
                        0,
                        0));
                }
            }

            totalStopwatch.Stop();

            long baseRetainedBytes = 0;
            foreach (var baseChunkKey in reusedBaseChunkKeys)
            {
                if (baseState.Chunks.TryGetValue(baseChunkKey, out var stat))
                {
                    baseRetainedBytes += (long)stat.Length * stat.Occurrences;
                }
            }
            long baseObsoleteBytes = Math.Max(0, baseState.TotalBytes - baseRetainedBytes);

            int unchangedCount = 0;
            long unchangedBytes = 0;
            int renamedCount = 0;
            long renamedBytes = 0;
            int modifiedCount = 0;
            long modifiedBytes = 0;
            long modifiedReusedBytes = 0;
            long modifiedNewBytes = 0;
            int addedCount = 0;
            long addedBytes = 0;
            long addedReusedBytes = 0;
            long addedNewBytes = 0;
            int deletedCount = 0;
            long deletedBytes = 0;

            foreach (var diff in allDiffs)
            {
                switch (diff.Status)
                {
                    case FileDiffStatus.Unchanged:
                        unchangedCount++;
                        unchangedBytes += diff.UpdateSize;
                        break;
                    case FileDiffStatus.Renamed:
                        renamedCount++;
                        renamedBytes += diff.UpdateSize;
                        break;
                    case FileDiffStatus.Modified:
                        modifiedCount++;
                        modifiedBytes += diff.UpdateSize;
                        modifiedReusedBytes += diff.ReusedBytes;
                        modifiedNewBytes += diff.NewBytes;
                        break;
                    case FileDiffStatus.Added:
                        addedCount++;
                        addedBytes += diff.UpdateSize;
                        addedReusedBytes += diff.ReusedBytes;
                        addedNewBytes += diff.NewBytes;
                        break;
                    case FileDiffStatus.Deleted:
                        deletedCount++;
                        deletedBytes += diff.BaseSize;
                        break;
                }
            }

            var topModified = allDiffs
                .Where(x => x.Status == FileDiffStatus.Modified)
                .OrderByDescending(x => x.NewBytes)
                .ThenByDescending(x => x.UpdateSize)
                .Take(_settings.TopModifiedFiles)
                .ToArray();

            var topReused = allDiffs
                .Where(x => x.Status == FileDiffStatus.Modified && x.ReusedBytes > 0)
                .OrderByDescending(x => x.ReusedBytes)
                .ThenByDescending(x => x.ReusabilityPercent)
                .Take(_settings.TopModifiedFiles)
                .ToArray();

            var topReusedChunks = reusedBaseChunkKeys
                .Where(k => baseState.Chunks.ContainsKey(k))
                .Select(k =>
                {
                    var stat = baseState.Chunks[k];
                    long updateOccurrences = updateState.Chunks.TryGetValue(k, out var uStat) ? uStat.Occurrences : 0;
                    return new DuplicateChunkInfo(
                        k.ToHex(),
                        stat.Length,
                        updateOccurrences,
                        updateOccurrences * stat.Length,
                        stat.FirstFile,
                        stat.FirstOffset);
                })
                .OrderByDescending(x => x.BytesSaved)
                .Take(_settings.TopDuplicates)
                .ToArray();

            int smallestChunk = Math.Min(
                baseState.TotalChunks == 0 ? int.MaxValue : baseState.SmallestChunk,
                updateState.TotalChunks == 0 ? int.MaxValue : updateState.SmallestChunk);
            if (smallestChunk == int.MaxValue) smallestChunk = 0;

            int largestChunk = Math.Max(baseState.LargestChunk, updateState.LargestChunk);
            long totalCombinedChunks = baseState.TotalChunks + updateState.TotalChunks;
            long totalCombinedBytes = baseState.TotalBytes + updateState.TotalBytes;

            return new UpdateReport
            {
                BaseFolder = baseRoot,
                UpdateFolder = updateRoot,
                Configuration = _settings,

                BaseFilesCount = baseState.FilesScanned,
                BaseEmptyFilesCount = baseState.EmptyFiles,
                BaseTotalBytes = baseState.TotalBytes,
                BaseTotalChunks = baseState.TotalChunks,
                BaseUniqueChunks = baseState.Chunks.Count,
                BaseUniqueBytes = baseState.UniqueBytes,

                UpdateFilesCount = updateState.FilesScanned,
                UpdateEmptyFilesCount = updateState.EmptyFiles,
                UpdateTotalBytes = updateState.TotalBytes,
                UpdateTotalChunks = updateState.TotalChunks,
                UpdateUniqueChunks = updateState.Chunks.Count,
                UpdateUniqueBytes = updateState.UniqueBytes,

                ReusedChunksCount = reusedChunksCount,
                ReusedBytes = reusedBytes,
                ReusedUniqueChunksCount = reusedBaseChunkKeys.Count,

                NewChunksCount = newChunksCount,
                NewBytes = newBytes,
                NewUniqueChunksCount = newUpdateChunkKeys.Count,
                NewUniqueBytes = newUniqueBytes,

                UpdateInternalDedupBytes = updateState.TotalBytes - updateState.UniqueBytes,
                BaseRetainedBytes = baseRetainedBytes,
                BaseObsoleteBytes = baseObsoleteBytes,

                UnchangedFilesCount = unchangedCount,
                UnchangedFilesBytes = unchangedBytes,
                RenamedFilesCount = renamedCount,
                RenamedFilesBytes = renamedBytes,
                ModifiedFilesCount = modifiedCount,
                ModifiedFilesBytes = modifiedBytes,
                ModifiedFilesReusedBytes = modifiedReusedBytes,
                ModifiedFilesNewBytes = modifiedNewBytes,
                AddedFilesCount = addedCount,
                AddedFilesBytes = addedBytes,
                AddedFilesReusedBytes = addedReusedBytes,
                AddedFilesNewBytes = addedNewBytes,
                DeletedFilesCount = deletedCount,
                DeletedFilesBytes = deletedBytes,

                TopModifiedFiles = topModified,
                TopReusedFiles = topReused,
                AllFilesDiff = allDiffs,
                TopReusedChunks = topReusedChunks,

                SmallestChunk = smallestChunk,
                LargestChunk = largestChunk,
                AverageActualChunkSize = totalCombinedChunks == 0 ? 0 : (double)totalCombinedBytes / totalCombinedChunks,
                ContentDefinedBoundaries = baseState.ContentDefinedBoundaries + updateState.ContentDefinedBoundaries,
                ForcedMaxBoundaries = baseState.ForcedMaxBoundaries + updateState.ForcedMaxBoundaries,
                EndOfFileChunks = baseState.EndOfFileChunks + updateState.EndOfFileChunks,

                BaseScanElapsed = baseStopwatch.Elapsed,
                UpdateScanElapsed = updateStopwatch.Elapsed,
                TotalElapsed = totalStopwatch.Elapsed
            };
        }

        private async Task<ScanState> ScanDirectoryAsync(
            string root,
            CancellationToken cancellationToken)
        {
            var state = new ScanState();
            var enumerationOptions = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.ReparsePoint,
                ReturnSpecialDirectories = false
            };

            foreach (string file in Directory.EnumerateFiles(root, "*", enumerationOptions))
            {
                cancellationToken.ThrowIfCancellationRequested();
                state.FilesScanned++;

                await AnalyzeFileAsync(root, file, state, cancellationToken);
            }

            return state;
        }

        private async Task AnalyzeFileAsync(
            string root,
            string file,
            ScanState state,
            CancellationToken cancellationToken)
        {
            string relativePath = Path.GetRelativePath(root, file);

            await using var stream = new FileStream(
                file,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 128 * 1024,
                options: FileOptions.Asynchronous | FileOptions.SequentialScan);

            long fileLength = stream.Length;

            if (fileLength == 0)
            {
                state.EmptyFiles++;
                state.Files[relativePath] = new ScannedFileInfo(relativePath, 0, []);
                return;
            }

            var fileChunks = new List<ChunkOccurrence>();
            byte[] readBuffer = ArrayPool<byte>.Shared.Rent(_settings.ReadBufferSize);
            using IncrementalHash sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            try
            {
                ulong gearHash = 0;
                int currentChunkLength = 0;
                long currentChunkOffset = 0;

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    int bytesRead = await stream.ReadAsync(
                        readBuffer.AsMemory(0, _settings.ReadBufferSize),
                        cancellationToken);

                    if (bytesRead == 0)
                        break;

                    int hashSegmentStart = 0;

                    for (int i = 0; i < bytesRead; i++)
                    {
                        byte value = readBuffer[i];
                        gearHash = RollingGearHash.Roll(gearHash, value);
                        currentChunkLength++;

                        if (!_rollingGearHash.IsBoundary(gearHash, currentChunkLength, out bool isMaximum))
                        {
                            continue;
                        }

                        int segmentLength = i - hashSegmentStart + 1;
                        if (segmentLength > 0)
                        {
                            sha256.AppendData(readBuffer, hashSegmentStart, segmentLength);
                        }

                        byte[] hash = sha256.GetHashAndReset();

                        var key = RegisterChunk(
                            relativePath,
                            currentChunkOffset,
                            currentChunkLength,
                            hash,
                            state,
                            isMaximum ? BoundaryType.Maximum : BoundaryType.Content);

                        fileChunks.Add(new ChunkOccurrence(key, currentChunkOffset, currentChunkLength));

                        currentChunkOffset += currentChunkLength;
                        currentChunkLength = 0;
                        gearHash = 0;
                        hashSegmentStart = i + 1;
                    }

                    if (hashSegmentStart < bytesRead)
                    {
                        sha256.AppendData(readBuffer, hashSegmentStart, bytesRead - hashSegmentStart);
                    }
                }

                if (currentChunkLength > 0)
                {
                    byte[] hash = sha256.GetHashAndReset();
                    var key = RegisterChunk(
                        relativePath,
                        currentChunkOffset,
                        currentChunkLength,
                        hash,
                        state,
                        BoundaryType.EndOfFile);

                    fileChunks.Add(new ChunkOccurrence(key, currentChunkOffset, currentChunkLength));
                }

                state.Files[relativePath] = new ScannedFileInfo(relativePath, fileLength, fileChunks);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(readBuffer);
            }
        }

        private static ChunkKey RegisterChunk(
            string file,
            long offset,
            int length,
            byte[] hash,
            ScanState state,
            BoundaryType boundaryType)
        {
            var key = new ChunkKey(hash, length);

            state.TotalChunks++;
            state.TotalBytes += length;

            if (length < state.SmallestChunk)
                state.SmallestChunk = length;

            if (length > state.LargestChunk)
                state.LargestChunk = length;

            switch (boundaryType)
            {
                case BoundaryType.Content:
                    state.ContentDefinedBoundaries++;
                    break;
                case BoundaryType.Maximum:
                    state.ForcedMaxBoundaries++;
                    break;
                case BoundaryType.EndOfFile:
                    state.EndOfFileChunks++;
                    break;
            }

            if (state.Chunks.TryGetValue(key, out ChunkStat? existing))
            {
                existing.Occurrences++;
                return key;
            }

            state.Chunks.Add(key, new ChunkStat
            {
                Length = length,
                Occurrences = 1,
                FirstFile = file,
                FirstOffset = offset
            });

            state.UniqueBytes += length;
            return key;
        }


        private static void ValidateSettings(Settings settings)
        {
            if (settings.MinChunkSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(settings.MinChunkSize));

            if (settings.AverageChunkSize < settings.MinChunkSize)
                throw new ArgumentException("AverageChunkSize must be >= MinChunkSize.");

            if (settings.MaxChunkSize < settings.AverageChunkSize)
                throw new ArgumentException("MaxChunkSize must be >= AverageChunkSize.");

            if (!IsPowerOfTwo(settings.AverageChunkSize))
                throw new ArgumentException("AverageChunkSize must be a power of two.");

            if (settings.Normalization is < 0 or > 8)
                throw new ArgumentOutOfRangeException(nameof(settings.Normalization));

            if (settings.ReadBufferSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(settings.ReadBufferSize));

            if (settings.TopDuplicates < 0)
                throw new ArgumentOutOfRangeException(nameof(settings.TopDuplicates));

            if (settings.TopModifiedFiles < 0)
                throw new ArgumentOutOfRangeException(nameof(settings.TopModifiedFiles));
        }

        private static bool IsPowerOfTwo(int value) =>
            value > 0 && (value & (value - 1)) == 0;


        private enum BoundaryType
        {
            Content,
            Maximum,
            EndOfFile
        }

        private sealed class ScanState
        {
            public readonly Dictionary<ChunkKey, ChunkStat> Chunks = new();
            public readonly Dictionary<string, ScannedFileInfo> Files = new(StringComparer.OrdinalIgnoreCase);

            public long FilesScanned;
            public long EmptyFiles;
            public long TotalBytes;
            public long TotalChunks;
            public long UniqueBytes;

            public int SmallestChunk = int.MaxValue;
            public int LargestChunk;

            public long ContentDefinedBoundaries;
            public long ForcedMaxBoundaries;
            public long EndOfFileChunks;
        }

        private sealed record ChunkOccurrence(ChunkKey Key, long Offset, int Length);

        private sealed class ScannedFileInfo
        {
            public string RelativePath { get; }
            public long Length { get; }
            public IReadOnlyList<ChunkOccurrence> Chunks { get; }

            public ScannedFileInfo(string relativePath, long length, IReadOnlyList<ChunkOccurrence> chunks)
            {
                RelativePath = relativePath;
                Length = length;
                Chunks = chunks;
            }

            public ChunkKeyListHash GetContentKey()
            {
                ulong hash = 0xCBF29CE484222325UL;
                foreach (var chunk in Chunks)
                {
                    hash = (hash ^ (ulong)chunk.Key.GetHashCode()) * 0x100000001B3UL;
                    hash = (hash ^ (ulong)chunk.Length) * 0x100000001B3UL;
                }
                return new ChunkKeyListHash(hash, Length, Chunks.Count);
            }
        }

        private readonly record struct ChunkKeyListHash(ulong Hash, long Length, int ChunkCount);

        private sealed class ChunkStat
        {
            public required int Length { get; init; }
            public long Occurrences { get; set; }
            public required string FirstFile { get; init; }
            public required long FirstOffset { get; init; }
        }

        public readonly struct ChunkKey : IEquatable<ChunkKey>
        {
            private readonly ulong _a;
            private readonly ulong _b;
            private readonly ulong _c;
            private readonly ulong _d;
            private readonly int _length;

            public int Length => _length;

            public ChunkKey(ReadOnlySpan<byte> hash, int length)
            {
                if (hash.Length != 32)
                {
                    throw new ArgumentException("SHA-256 must contain 32 bytes.", nameof(hash));
                }

                _a = BinaryPrimitives.ReadUInt64LittleEndian(hash[..8]);
                _b = BinaryPrimitives.ReadUInt64LittleEndian(hash.Slice(8, 8));
                _c = BinaryPrimitives.ReadUInt64LittleEndian(hash.Slice(16, 8));
                _d = BinaryPrimitives.ReadUInt64LittleEndian(hash.Slice(24, 8));
                _length = length;
            }

            public bool Equals(ChunkKey other)
            {
                return _a == other._a &&
                       _b == other._b &&
                       _c == other._c &&
                       _d == other._d &&
                       _length == other._length;
            }

            public override bool Equals(object? obj) =>
                obj is ChunkKey other && Equals(other);

            public override int GetHashCode() =>
                HashCode.Combine(_a, _b, _c, _d, _length);

            public string ToHex()
            {
                Span<byte> bytes = stackalloc byte[32];
                BinaryPrimitives.WriteUInt64LittleEndian(bytes[..8], _a);
                BinaryPrimitives.WriteUInt64LittleEndian(bytes.Slice(8, 8), _b);
                BinaryPrimitives.WriteUInt64LittleEndian(bytes.Slice(16, 8), _c);
                BinaryPrimitives.WriteUInt64LittleEndian(bytes.Slice(24, 8), _d);
                return Convert.ToHexString(bytes);
            }
        }
    }
}
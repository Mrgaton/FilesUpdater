#define Parallel

using FilesUpdaterLib;
using FilesUpdaterLib.Helper;
using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.IO.Hashing;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
namespace FilesCompiler
{
    public static class Compiler
    {
        private const int BufferSize = 1024 * 1024;
        private static readonly SemaphoreSlim CompressionThrottle = new(Math.Max(1, Environment.ProcessorCount));

        private static ECDsa SignKey;
        public static void Compile(string? path = null, string? outputPath = null, bool fast = false)
        {
            string ecdsaKeyPath = "ecdsa.key";
            if (!File.Exists(ecdsaKeyPath) && File.Exists("..\\..\\..\\ecdsa.key"))
            {
                ecdsaKeyPath = "..\\..\\..\\ecdsa.key";
            }
            string ecdsaPubKeyPath = Path.Combine(Path.GetDirectoryName(ecdsaKeyPath) ?? string.Empty, "ecdsa_key.der");

            if (!File.Exists(ecdsaKeyPath) || new FileInfo(ecdsaKeyPath).Length < 32)
            {
                SignKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                File.WriteAllBytes(ecdsaKeyPath, SignKey.ExportECPrivateKey());
                File.WriteAllBytes(ecdsaPubKeyPath, SignKey.ExportSubjectPublicKeyInfo());
            }
            else
            {
                SignKey = ECDsa.Create();
                SignKey.ImportECPrivateKey(File.ReadAllBytes(ecdsaKeyPath), out _);
                if (!File.Exists(ecdsaPubKeyPath) || new FileInfo(ecdsaPubKeyPath).Length == 0)
                {
                    File.WriteAllBytes(ecdsaPubKeyPath, SignKey.ExportSubjectPublicKeyInfo());
                }
            }

            string tarjetPath = path ?? UserConfigLoader.UserConfig.InstallPath;
            string folderName = new DirectoryInfo(tarjetPath).Name;

            outputPath ??= Path.Combine(Path.GetDirectoryName(tarjetPath) ?? string.Empty, folderName + "UPD");

            if (!Directory.Exists(outputPath))
                Directory.CreateDirectory(outputPath);

            if (OperatingSystem.IsWindows() && Directory.Exists(tarjetPath))
            {
                ExtractAndSaveIcon(tarjetPath);
            }

            if (!UserConfigLoader.Loaded)
                Utils.ThrowNullConfig();

            string structurePath = Path.Combine(outputPath, Utils.ConfigFileName);
            ConfigStructure? oldSnapshot = null;

            if (File.Exists(structurePath))
            {
                try
                {
                    using (FileStream fs = File.OpenRead(structurePath))
                    {
                        oldSnapshot = Utils.Deserialize(fs);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Warning: Could not read previous snapshot, full rebuild: " + ex.Message);
                    oldSnapshot = null;
                }
            }

            var dirFiles = Utils.GetDirFiles(tarjetPath);
            var projectProfile = RollingGearHash.AnalyzeFiles(tarjetPath, dirFiles);
            Console.WriteLine($"[CDC Profile] Project: {projectProfile.TotalBytes:N0} bytes ({projectProfile.FileCount} files). Optimal Chunks: Min={projectProfile.MinChunkSize / 1024}KB, Target={projectProfile.TargetChunkSize / 1024}KB, Max={projectProfile.MaxChunkSize / 1024}KB (16KB sector-aligned)");

            var validFiles = new HashSet<string>(dirFiles, StringComparer.OrdinalIgnoreCase)
            {
                Utils.ConfigFileName,
                Path.GetFileNameWithoutExtension(Utils.ConfigFileName)
            };

            Utils.RemoveUnmatchingFiles(outputPath, validFiles);

            ConfigStructure cs = new ConfigStructure();
            ConcurrentDictionary<string, FileStruct> filesStruct = new(StringComparer.OrdinalIgnoreCase);

            int skippedCount = 0;
            int compiledCount = 0;

#if Parallel
            Parallel.ForEach(dirFiles, new ParallelOptions() { MaxDegreeOfParallelism = Math.Min(32, Environment.ProcessorCount) }, relativePath =>
            {
#else
            foreach (string relativePath in Utils.GetDirFiles(tarjetPath))
            {
#endif
                string filePath = Path.Combine(tarjetPath, relativePath);

                if (!File.Exists(filePath))
                {
                    Console.WriteLine("Fatal error " + filePath + " not found.");
                    throw new FileNotFoundException($"Fatal error: Target file '{filePath}' not found during compilation.", filePath);
                }

                FileInfo fi = new FileInfo(filePath);
                long fileLength = fi.Length;
                long lastModified = fi.LastWriteTimeUtc.Ticks;
                long totalChunks = fileLength == 0 ? 1 : ((fileLength - 1) / Utils.ChunkSize) + 1;

                FileStruct? oldFile = null;
                string normalizedKey = relativePath.Replace('/', '\\').Trim('\\');
                bool canSkip = oldSnapshot != null
                    && (oldSnapshot.Files.TryGetValue(relativePath, out oldFile) || oldSnapshot.Files.TryGetValue(normalizedKey, out oldFile))
                    && oldFile != null
                    && oldFile.Size == fileLength
                    && (oldFile.LastModified == lastModified || oldFile.LastModified == null);

                if (canSkip)
                {
                    for (long i = 0; i < totalChunks; i++)
                    {
                        string chunkPath = CreateChunkPath(outputPath, relativePath, i);
                        if (!File.Exists(chunkPath))
                        {
                            canSkip = false;
                            break;
                        }
                    }
                }

                if (canSkip && oldFile != null)
                {
                    Interlocked.Increment(ref skippedCount);
                    filesStruct.TryAdd(relativePath, new FileStruct()
                    {
                        Hash = oldFile.Hash,
                        Size = oldFile.Size,
                        LastModified = lastModified
                    });
                }
                else
                {
                    Interlocked.Increment(ref compiledCount);
                    CompressionThrottle.Wait();
                    try
                    {
                        var (hash, size) = StreamCompressAndHashFile(filePath, outputPath, relativePath, fast);
                        filesStruct.TryAdd(relativePath, new FileStruct()
                        {
                            Hash = hash,
                            Size = size,
                            LastModified = lastModified
                        });
                    }
                    finally
                    {
                        CompressionThrottle.Release();
                    }
                }
#if Parallel
            });
#else
            }
#endif
            cs.ChunkSize = Utils.ChunkSize;
            cs.Files = filesStruct;

            if (filesStruct.Any(fs => string.IsNullOrWhiteSpace(fs.Key) || fs.Value == null))
                throw new InvalidDataException("Invalid file structure entries found.");

            using (FileStream fs = File.Create(structurePath))
            {
                Utils.Serialize(fs, cs, SignKey);
            }

            Console.WriteLine($"\nCompilation summary: {skippedCount} files unchanged (skipped), {compiledCount} files compressed.");
            Console.WriteLine(JsonSerializer.Serialize(cs, AppJsonContext.Default.ConfigStructure));
        }

        private static string CreateChunkPath(string outputPath, string relativePath, long chunkNum) =>
            Path.Combine(outputPath, Utils.OutputFolder, (relativePath + '.' + (chunkNum >= 0 ? chunkNum.ToString() : "*") + Utils.PackedExtension).ToLower());

        public static (ulong hash, long size) StreamCompressAndHashFile(string sourceFile, string outputPath, string relativePath, bool poorQuality)
        {
            var fi = new FileInfo(sourceFile);
            long fileLength = fi.Length;
            long totalChunks = fileLength == 0 ? 1 : ((fileLength - 1) / Utils.ChunkSize) + 1;
            int baseQuality = SelectQuality(fileLength, Path.GetExtension(sourceFile));
            if (poorQuality)
            {
                baseQuality = Math.Max(1, baseQuality - 10);
            }

            var hasher = new XxHash3(XXH3Hasher.Seed);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);

            try
            {
                using (FileStream fs = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan))
                {
                    for (long chunkIndex = 0; chunkIndex < totalChunks; chunkIndex++)
                    {
                        string chunkPath = CreateChunkPath(outputPath, relativePath, chunkIndex);
                        string? outputFolder = Path.GetDirectoryName(chunkPath);

                        if (!string.IsNullOrEmpty(outputFolder) && !Directory.Exists(outputFolder))
                            Directory.CreateDirectory(outputFolder);

                        long chunkBytesToRead = (chunkIndex == totalChunks - 1)
                            ? (fileLength - (chunkIndex * Utils.ChunkSize))
                            : Utils.ChunkSize;

                        if (fileLength == 0)
                            chunkBytesToRead = 0;

                        long chunkBytesRead = 0;

                        Console.WriteLine($"Compressing & Hashing [{sourceFile}] Chunk:{chunkIndex + 1}/{totalChunks} L:{baseQuality}");

                        using (FileStream compressedStream = new FileStream(chunkPath, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, FileOptions.SequentialScan))
                        using (ZstandardStream zc = new ZstandardStream(compressedStream,
                            new ZstandardCompressionOptions()
                            {
                                Quality = baseQuality,
                                AppendChecksum = true,
                                EnableLongDistanceMatching = baseQuality > 10,
                                WindowLog2 = baseQuality > 10 ? 27 : 10,
                                TargetBlockSize = 131072,
                            }, leaveOpen: false))
                        {
                            while (chunkBytesRead < chunkBytesToRead)
                            {
                                int toRead = (int)Math.Min(buffer.Length, chunkBytesToRead - chunkBytesRead);
                                int read = fs.Read(buffer, 0, toRead);
                                if (read <= 0)
                                    break;

                                hasher.Append(buffer.AsSpan(0, read));
                                zc.Write(buffer, 0, read);
                                chunkBytesRead += read;
                            }
                        }
                    }
                }

                return (hasher.GetCurrentHashAsUInt64(), fileLength);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private static readonly string[] NonCompresableExt = [".zip", ".rar", ".7z", ".gz", ".bz2", ".xz", ".tar.gz", ".tgz", ".tar.bz2", ".tbz2", ".tar.xz", ".txz", ".zst", ".br", ".jar", ".war", ".ear", ".epub", ".jpg", ".jpeg", ".webp", ".avif", ".heic", ".heif", ".jp2", ".j2k", ".mp4", ".m4v", ".mov", ".avi", ".mkv", ".webm", ".flv", ".mpg", ".mpeg", ".wmv", ".ogv", ".3gp", ".3g2", ".mp3", ".aac", ".m4a", ".ogg", ".oga", ".opus", ".flac", ".wma", ".png", ".m2ts"];
        private static int SelectQuality(long length, string ext)
        {
            if (NonCompresableExt.Contains(ext, StringComparer.OrdinalIgnoreCase))
                return 1;

            if (length > 2048L << 20) return 10;
            else if (length > 1024 << 20) return 15;
            else if (length > 512 << 20) return 17;
            else if (length > 256 << 20) return 19;
            else if (length > 128 << 20) return 20;
            else return 22;
        }

        [SupportedOSPlatform("windows")]
        private static void ExtractAndSaveIcon(string tarjetPath)
        {
            try
            {
                var allExes = Directory.GetFiles(tarjetPath, "*.exe", SearchOption.AllDirectories);
                if (allExes.Length == 0)
                    return;

                string projectName = UserConfigLoader.UserConfig?.ProyectName ?? string.Empty;
                var excludedFiles = UserConfigLoader.UserConfig?.ExcludedFiles ?? [];

                string[] helperKeywords = [
                    "crash", "handler", "helper", "setup", "install", "unins", "vcredist",
                    "dxsetup", "redist", "prereq", "patch", "report", "cef", "node", "broker",
                    "service", "elevate", "agent", "diagnostics", "tool", "updater"
                ];

                var sortedExes = allExes
                    .Where(f => PathFilterEngine.Current.ShouldIncludeFile(Path.GetRelativePath(tarjetPath, f)))
                    .Select(f =>
                    {
                        string lowerName = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                        int score = 0;

                        if (!string.IsNullOrEmpty(projectName) && lowerName.Contains(projectName.ToLowerInvariant()))
                            score += 100;

                        if (lowerName.Contains("shipping"))
                            score += 50;

                        if (lowerName.Contains("launcher") || lowerName.Contains("client") || lowerName.Contains("game"))
                            score += 20;

                        int depth = f.Substring(tarjetPath.Length).Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar);
                        score -= depth * 5;

                        if (helperKeywords.Any(k => lowerName.Contains(k)))
                            score -= 80;

                        try
                        {
                            long len = new FileInfo(f).Length;
                            if (len > 5 * 1024 * 1024) score += 10;
                        }
                        catch { }

                        return new { FilePath = f, Score = score };
                    })
                    .OrderByDescending(x => x.Score)
                    .Select(x => x.FilePath)
                    .ToList();

                foreach (var exe in sortedExes)
                {
                    byte[]? icoBytes = IconExtractor.ExtractBestIconBytes(exe);
                    if (icoBytes != null && icoBytes.Length > 0)
                    {
                        string[] potentialPaths = [
                            "..\\..\\..\\..\\FilesUpdater\\app.ico",
                            Path.Combine(AppContext.BaseDirectory, "..\\..\\..\\..\\FilesUpdater\\app.ico"),
                            "FilesUpdater\\app.ico",
                            Path.Combine(Directory.GetCurrentDirectory(), "FilesUpdater", "app.ico")
                        ];

                        bool saved = false;
                        foreach (var p in potentialPaths)
                        {
                            try
                            {
                                string full = Path.GetFullPath(p);
                                string? dir = Path.GetDirectoryName(full);
                                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                                {
                                    File.WriteAllBytes(full, icoBytes);
                                    Console.WriteLine($"[Icon] Successfully extracted ({icoBytes.Length} bytes from {Path.GetFileName(exe)}) and saved to: [{full}]");
                                    saved = true;
                                    break;
                                }
                            }
                            catch { }
                        }

                        if (!saved)
                        {
                            var searchRoots = new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() };
                            foreach (var root in searchRoots)
                            {
                                if (saved || string.IsNullOrEmpty(root))
                                    continue;

                                string? current = Path.GetFullPath(root);
                                while (!string.IsNullOrEmpty(current))
                                {
                                    string subDir = Path.Combine(current, "FilesUpdater");
                                    if (Directory.Exists(subDir))
                                    {
                                        string icoPath = Path.Combine(subDir, "app.ico");
                                        try
                                        {
                                            File.WriteAllBytes(icoPath, icoBytes);
                                            Console.WriteLine($"[Icon] Successfully extracted ({icoBytes.Length} bytes from {Path.GetFileName(exe)}) and saved to: [{icoPath}]");
                                            saved = true;
                                            break;
                                        }
                                        catch { }
                                    }
                                    current = Path.GetDirectoryName(current);
                                }
                            }
                        }

                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Icon extraction warning: " + ex.Message);
            }
        }
    }
}
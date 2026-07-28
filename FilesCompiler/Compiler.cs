#define Parallel

using FilesCompiler;
using FilesUpdaterLib.Helper;
using Microsoft.Extensions.Hosting;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace FilesUpdaterLib
{
    public static class Compiler
    {

        public static void Compile(string? path = null, bool fast = false)
        {
            try
            {
                var exe = Directory.GetFiles(path, "*.exe").FirstOrDefault();

                if (exe != null)
                {
                    var icons = IconExtractor.ExtractAll(exe);

                    if (icons.Count != 0)
                    {
                        var biggest = icons
                        .OrderByDescending(ic => ic.Width * ic.Height)
                        .First();


                        using var fsa = File.OpenWrite("..\\..\\..\\..\\FilesUpdater\\app.ico");

                        biggest.Save(fsa);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
            }


            string tarjetPath = path ?? UserConfigLoader.UserConfig.InstallPath;
            string folderName = new DirectoryInfo(tarjetPath).Name;

            string outputPath = Path.Combine(Path.GetDirectoryName(tarjetPath), folderName + "UPD");

            if (!UserConfigLoader.Loaded)
                Utils.ThrowNullConfig();

            if (!Directory.Exists(outputPath))
                Directory.CreateDirectory(outputPath);

            ConfigStructure cs = new ConfigStructure();

            Utils.RemoveUnmatchingFiles(outputPath, new(Utils.GetDirFiles(tarjetPath)));

            ConcurrentDictionary<string, FileStruct> filesStruct = [];

            string structurePath = Path.Combine(outputPath, Utils.ConfigFileName);

            ConfigStructure oldSnapshot = null;

            if (File.Exists(structurePath))
            {
                using (FileStream fs = File.OpenRead(structurePath))
                {
                    oldSnapshot = Utils.Deserialize(fs);
                }
            }

#if Parallel
            Parallel.ForEach(Utils.GetDirFiles(tarjetPath), new ParallelOptions() { MaxDegreeOfParallelism = Environment.ProcessorCount + 2 }, relativePath =>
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

                Console.WriteLine("Hashing [" + relativePath + "]");

                ulong currentHash = XXH3Hasher.Hash(filePath);

                FileStruct? fileStruct = null;

                //Console.WriteLine((oldSnapshot == null) + "||" + !oldSnapshot.Files.ContainsKey(relativePath) +"||"+ (oldSnapshot.Files.TryGetValue(relativePath, out fileStruct) && currentHash != fileStruct.Hash));

                string packedPath = Path.Combine(tarjetPath, Utils.OutputFolder, relativePath + Utils.PackedExtension).ToLower();

                bool needsToCompile = oldSnapshot == null || !oldSnapshot.Files.ContainsKey(relativePath) || currentHash != (fileStruct = oldSnapshot.Files[relativePath]).Hash;

                if (needsToCompile)
                {
                    string outputFolder = Path.GetDirectoryName(packedPath);

                    if (!Directory.Exists(outputFolder))
                        Directory.CreateDirectory(outputFolder);

                    ZStandardFile(tarjetPath, relativePath, fast);

                    /*Console.WriteLine("Brotling [" + relativePath + "]");
                    string brotliPackedPath = Path.Combine(tarjetPath, Utils.OutputFolder, relativePath + ".brotli").ToLower();
                    BrotliFile(filePath, brotliPackedPath);*/

                    fileStruct = null;
                }


                /*if (needsToCompile)
                {
                    SplitChunks(tarjetPath, relativePath, packedInfo.Length);
                }*/

                long fileLength = fileStruct != null ? fileStruct.Size : new FileInfo(filePath).Length;

                filesStruct.TryAdd(relativePath, new FileStruct()
                {
                    Hash = currentHash,
                    //CompressedSize = !needsToCompile ? fileStruct.Size : packedInfo.Length,
                    Size = fileLength
                });
#if Parallel
            });
#else
            }
#endif
            cs.ChunkSize = Utils.ChunkSize;

            cs.Files = filesStruct;

            if (filesStruct.Any(fs => string.IsNullOrWhiteSpace(fs.Key) || fs.Value == null))
                throw new InvalidDataException();

            using (FileStream fs = File.OpenWrite(structurePath))
            {
                fs.SetLength(0);

                Utils.Serialize(fs, cs);
            }

            Console.WriteLine(JsonSerializer.Serialize(cs, AppJsonContext.Default.ConfigStructure));

            //File.WriteAllBytes(structurePath, Utils.SerealizeJson(cs));
        }

        private static string CreateChunkPath(string tarjetPath, string relativePath, int chunkNum) => Path.Combine(tarjetPath, Utils.OutputFolder, relativePath + '.' + (chunkNum >= 0 ? chunkNum.ToString() : '*'.ToString()) + Utils.PackedExtension).ToLower();
        private static string CreateChunkPath(string filePath, int chunkNum) => Path.Combine(filePath + '.' + chunkNum.ToString() + Utils.PackedExtension).ToLower();
        private static void SplitChunks(string tarjetPath, string relativePath, long fileSize)
        {
            string packedPath = Path.Combine(tarjetPath, Utils.OutputFolder, relativePath + Utils.PackedExtension).ToLower();

            if (fileSize <= Utils.ChunkSize)
            {
                File.Move(packedPath, CreateChunkPath(tarjetPath, relativePath, 0), true);
                return;
            }

            string path = CreateChunkPath(tarjetPath, relativePath, -1);

            foreach (var f in Directory.GetFiles(Path.GetDirectoryName(path), Path.GetFileName(path)))
            {
                Console.WriteLine("Removing " + f);

                File.Delete(f);
            }

            using (FileStream fs = File.OpenRead(packedPath))
            {
                byte[] buffer = new byte[Utils.ChunkSize];

                int totalChunks = (int)(fileSize / Utils.ChunkSize) + (fileSize % Utils.ChunkSize > 0 ? 1 : 0);

                for (int i = 0; i < totalChunks; i++)
                {
                    var chunkPath = CreateChunkPath(tarjetPath, relativePath, i);

                    using (FileStream fw = File.OpenWrite(chunkPath))
                    {
                        int readed = fs.Read(buffer, 0, buffer.Length);

                        fw.Write(buffer, 0, readed);
                    }
                }
            }

            File.Delete(packedPath);
        }

        private const int BufferSize = 1024 * 1024; // 1 MB buffer for maximum I/O throughput

        public static void ZStandardFile(string tarjetPath, string relativePath, bool poorQuality)
        {
            var sourceFile = Path.Combine(tarjetPath, relativePath);
            long fileLength = new FileInfo(sourceFile).Length;

            long totalChunks = fileLength == 0 ? 1 : ((fileLength - 1) / Utils.ChunkSize) + 1;

            Parallel.For(0, totalChunks, (long i) =>
            {
                using (FileStream chunkStream = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan))
                {
                    using (var vstream = new ChunkedViewStream(chunkStream, i, Utils.ChunkSize, leaveOpen: true))
                    {
                        string chunkPath = CreateChunkPath(tarjetPath, relativePath, (int)i);
                        using (FileStream compressedStream = new FileStream(chunkPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, BufferSize, FileOptions.SequentialScan))
                        {
                            compressedStream.SetLength(0);

                            int quality = SelectQuality(vstream.Length, Path.GetExtension(sourceFile));

                            if (poorQuality)
                            {
                                quality -= 10;
                                quality = Math.Max(quality, 1);
                            }

                            Console.WriteLine($"Compressing [{sourceFile}] Chunk:{i} L:{quality}");

                            using (ZstandardStream zc = new ZstandardStream(compressedStream,
                                new ZstandardCompressionOptions()
                                {
                                    Quality = quality,
                                    AppendChecksum = true,
                                    EnableLongDistanceMatching = quality > 10,
                                    WindowLog = quality > 10 ? 27 : 10,
                                    TargetBlockSize = 131072,
                                }, leaveOpen: false))
                            {
                                vstream.CopyTo(zc, BufferSize);
                            }
                        }
                    }
                }
            });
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
    }
}
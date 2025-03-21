#define Parallel

using Microsoft.VisualBasic;
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Security.AccessControl;
using System.Xml.Linq;

namespace FilesUpdaterLib
{
    public static class Compiler
    {
        public static void Compile(string? path = null)
        {
            string tarjetPath = path ?? UserConfigStruct.InstallPath;
            string outputPath = Path.Combine(tarjetPath, Utils.OutputFolder);

            if (!UserConfigStruct.Loaded) Utils.ThrowNullConfig();

            if (!Directory.Exists(outputPath)) Directory.CreateDirectory(outputPath);

            ConfigStructure cs = new ConfigStructure();

            Utils.RemoveUnmatchingFiles(Utils.GetDirFiles(tarjetPath), outputPath);

            ConcurrentDictionary<string, FileStruct> filesStruct = new ConcurrentDictionary<string, FileStruct>();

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
            Parallel.ForEach(Utils.GetDirFiles(tarjetPath), new ParallelOptions() { MaxDegreeOfParallelism = Environment.ProcessorCount }, relativePath =>
            {
#else
            foreach (string relativePath in Utils.GetDirFiles(tarjetPath))
            {
#endif
                string filePath = Path.Combine(tarjetPath, relativePath);

                if (!File.Exists(filePath))
                {
                    Console.WriteLine("Fatal error " + filePath + " not found.");
                    return;
                }

                Console.WriteLine("Hashing [" + relativePath + "]");

                uint currentHash = Hasher.Hash(filePath);

                FileStruct? fileStruct = null;

                //Console.WriteLine((oldSnapshot == null) + "||" + !oldSnapshot.Files.ContainsKey(relativePath) +"||"+ (oldSnapshot.Files.TryGetValue(relativePath, out fileStruct) && currentHash != fileStruct.Hash));

                string packedPath = Path.Combine(tarjetPath, Utils.OutputFolder, relativePath + Utils.PackedExtension).ToLower();

                bool needsToCompile = oldSnapshot == null || !oldSnapshot.Files.ContainsKey(relativePath) || currentHash != (fileStruct = oldSnapshot.Files[relativePath]).Hash;

                if (needsToCompile)
                {
                    string outputFolder = Path.GetDirectoryName(packedPath);

                    if (!Directory.Exists(outputFolder)) Directory.CreateDirectory(outputFolder);

                    Console.WriteLine("Compressing [" + relativePath + "]");

                    BrotliFileAsync(filePath, packedPath);


                    /*Console.WriteLine("Brotling [" + relativePath + "]");
                    string brotliPackedPath = Path.Combine(tarjetPath, Utils.OutputFolder, relativePath + ".brotli").ToLower();
                    BrotliFile(filePath, brotliPackedPath);*/

                    fileStruct = null;
                }

                FileInfo packedInfo = new FileInfo(packedPath);

                if (needsToCompile)
                {
                    SplitChunks(tarjetPath, relativePath, packedInfo.Length);
                }

                long fileLength = fileStruct != null ? fileStruct.Size : new FileInfo(filePath).Length;

                filesStruct.TryAdd(relativePath, new FileStruct()
                {
                    Hash = currentHash,
                    CompressedSize = !needsToCompile ? fileStruct.Size : packedInfo.Length,
                    Size = fileLength
                });
#if Parallel
            });
#else
            }
#endif
            cs.ChunkSize = Utils.ChunkSize;

            cs.Files = (filesStruct);

            if (filesStruct.Any(fs => string.IsNullOrWhiteSpace(fs.Key) || fs.Value == null)) throw new InvalidDataException();

            using (FileStream fs = File.OpenWrite(structurePath))
            {
                fs.SetLength(0);

                Utils.Serialize(fs, cs);
            }

            // Console.WriteLine(JsonConvert.SerializeObject(cs));

            //File.WriteAllBytes(structurePath, Utils.SerealizeJson(cs));
        }

        private static string CreateChumkPath(string tarjetPath, string relativePath, int chunkNum) => Path.Combine(tarjetPath, Utils.OutputFolder, relativePath + '.' + (chunkNum >= 0 ? chunkNum.ToString() : '*'.ToString()) + Utils.PackedExtension).ToLower();
        private static void SplitChunks(string tarjetPath,string relativePath, long fileSize)
        {
            string packedPath = Path.Combine(tarjetPath, Utils.OutputFolder, relativePath + Utils.PackedExtension).ToLower();

            if (fileSize <= Utils.ChunkSize)
            {
                File.Move(packedPath, CreateChumkPath(tarjetPath, relativePath, 0), true);
                return;
            }

            string path = CreateChumkPath(tarjetPath, relativePath, -1);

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
                    var chunkPath = CreateChumkPath(tarjetPath, relativePath, i);

                    using (FileStream fw = File.OpenWrite(chunkPath))
                    {
                        int readed = fs.Read(buffer,0 ,buffer.Length);

                        fw.Write(buffer, 0, readed);
                    }
                }
            }

            File.Delete(packedPath);
        }
        public static void DeflateFile(string sourceFile, string destinationFile)
        {
            using (FileStream originalFileStream = new FileStream(sourceFile, FileMode.Open, FileAccess.Read))
            {
                using (FileStream compressedFileStream = new FileStream(destinationFile, FileMode.Create))
                {
                    using (DeflateStream compressionStream = new DeflateStream(compressedFileStream, new ZLibCompressionOptions() { CompressionLevel = 9, CompressionStrategy = ZLibCompressionStrategy.Default }, false))
                    {
                        originalFileStream.CopyTo(compressionStream);
                    }
                }
            }
        }
        public static void BrotliFile(string sourceFile, string destinationFile)
        {
            using (FileStream originalFileStream = new FileStream(sourceFile, FileMode.Open, FileAccess.Read))
            {
                using (FileStream compressedFileStream = new FileStream(destinationFile, FileMode.Create))
                {
                    //BrotliEncoder enc = new BrotliEncoder(11, 24);
               
                    using (BrotliStream compressionStream = new BrotliStream(compressedFileStream,  CompressionLevel.SmallestSize, leaveOpen: false))
                    {
                        originalFileStream.CopyTo(compressionStream);
                    }
                }
            }
        }
        private const int BufferSize = 81920 * 4;
        public static void BrotliFileAsync(string sourceFile, string destinationFile)
        {
            using (FileStream originalStream = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: BufferSize))
            using (FileStream compressedStream = new FileStream(destinationFile, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, bufferSize: BufferSize))
            {
                // Create the BrotliEncoder with maximum quality (11) and maximum window size (24).

                int quality = 11;

                /*if (originalStream.Length > 500 * 1024 * 1024)
                {
                    quality = 2;
                }
                else if (originalStream.Length > 250 * 1024 * 1024)
                {
                    quality = 3;
                }
                else if (originalStream.Length > 125 * 1024 * 1024)
                {
                    quality = 4;
                }
                else if (originalStream.Length > 100 * 1024 * 1024)
                {
                    quality = 5;
                }
                else if (originalStream.Length > 75 * 1024 * 1024)
                {
                    quality = 7;
                }
                else if (originalStream.Length > 55 * 1024 * 1024)
                {
                    quality = 9;
                }
                else if (originalStream.Length > 25 * 1024 * 1024)
                {
                    quality = 10;
                }*/

                //Console.WriteLine("Compressing " + sourceFile + " with quality " + quality);

                using (var encoder = new BrotliEncoder(quality, 24))
                {
                    byte[] inputBuffer = new byte[BufferSize];
                    byte[] outputBuffer = new byte[BufferSize];

                    bool endOfFile = false;

                    while (!endOfFile)
                    {
                        // Read a block from the source file.
                        int bytesRead = originalStream.Read(inputBuffer, 0, inputBuffer.Length);

                        if (bytesRead == 0)
                        {
                            endOfFile = true;
                        }

                        // Create a span for the input data.
                        ReadOnlySpan<byte> inputSpan = inputBuffer.AsSpan(0, bytesRead);

                        // Process the input until it's all consumed.
                        while (true)
                        {
                            Span<byte> outputSpan = outputBuffer.AsSpan();

                            // isFinalBlock is true when we've reached the end of file and there's no more input.
                            bool isFinalBlock = endOfFile && inputSpan.IsEmpty;

                            OperationStatus lastResult = encoder.Compress(inputSpan, outputSpan, out int bytesConsumed, out int bytesWritten, isFinalBlock);

                            // Write any produced compressed data.
                            if (bytesWritten > 0)
                            {
                                compressedStream.Write(outputBuffer, 0, bytesWritten);
                            }

                            // Handle the status.
                            if (lastResult == OperationStatus.Done)
                            {
                                // The encoder has finished processing this block.
                                break;
                            }
                            else if (lastResult == OperationStatus.NeedMoreData)
                            {
                                // Consume the bytes that have been processed and break to read more input.
                                inputSpan = inputSpan.Slice(bytesConsumed);
                                break;
                            }
                            else if (lastResult == OperationStatus.DestinationTooSmall)
                            {
                                // If the output buffer was too small, adjust the input span and continue.
                                inputSpan = inputSpan.Slice(bytesConsumed);
                                continue;
                            }
                            else
                            {
                                throw new InvalidOperationException($"Brotli compression failed with status: {lastResult}");
                            }
                        }
                    }

                    // Final flush: ensure all internal data is written out.
                    while (true)
                    {
                        Span<byte> outputSpan = outputBuffer.AsSpan();

                        OperationStatus flushStatus = encoder.Flush(outputSpan, out int bytesWritten);

                        if (bytesWritten > 0)
                        {
                            compressedStream.Write(outputBuffer, 0, bytesWritten);
                        }
                        if (flushStatus == OperationStatus.Done)
                        {
                            break;
                        }
                        else if (flushStatus != OperationStatus.DestinationTooSmall)
                        {
                            throw new InvalidOperationException($"Brotli flush failed with status: {flushStatus}");
                        }
                    }
                }
            }
        }


        /*private static FileStruct Add(string path)
        {
            currentHash = Hasher.Hash(filePath);

            string outputPath = Path.Combine(path ?? UserConfigStruct.InstallPath, Utils.OutputFolder, relativePath + Utils.PackedExtension).ToLower();

            string outputFolder = Path.GetDirectoryName(outputPath);

            if (!Directory.Exists(outputFolder)) Directory.CreateDirectory(outputFolder);

            Console.WriteLine("Compressing [" + relativePath + "]");

            CompressFile(filePath, outputPath);

            return new FileStruct()
            {
                Hash = currentHash,
                Size = fileLength
            };
        }

        public static void Compile(string? path = null)
        {
            if (!UserConfigStruct.Loaded) Utils.ThrowNullConfig();

            Console.WriteLine();

            ConfigStructure cs = new ConfigStructure();

            string tarjetFolder = Path.Combine(UserConfigStruct.InstallPath, Utils.OutputFolder);
            string outFolder = Path.GetFullPath(Path.Combine(".\\", Utils.OutputFolder));

            if (!Directory.Exists(tarjetFolder)) Directory.CreateDirectory(tarjetFolder);
            if (!Directory.Exists(outFolder)) Directory.CreateDirectory(outFolder);

            Utils.RemoveUnmatchingFiles(Utils.GetDirFiles(UserConfigStruct.InstallPath), outFolder);
            Dictionary<string, FileStruct> filesStruct = new Dictionary<string, FileStruct>();

            string structurePath = Path.Combine(outFolder, Utils.ConfigFileName);

            var oldSnapshot = File.Exists(structurePath) ? Utils.DeserealizeJson<ConfigStructure>(File.ReadAllBytes(structurePath)) : null;

            Parallel.ForEach(Utils.GetDirFiles(path), new ParallelOptions() { MaxDegreeOfParallelism = Environment.ProcessorCount }, relativePath =>
            {
                string filePath = Path.Combine(path ?? UserConfigStruct.InstallPath, relativePath);

                if (!File.Exists(filePath))
                {
                    Console.WriteLine(filePath + " not found.");
                    return;
                }

                uint currentHash = Hasher.Hash(filePath); ;

                FileStruct? fileStruct = null;

                //Console.WriteLine((oldSnapshot == null) + "||" + !oldSnapshot.Files.ContainsKey(relativePath) +"||"+ (oldSnapshot.Files.TryGetValue(relativePath, out fileStruct) && currentHash != fileStruct.Hash));

                if (oldSnapshot == null || !oldSnapshot.Files.ContainsKey(relativePath) || currentHash != oldSnapshot.Files[relativePath].Hash)
                {
                    Console.WriteLine("Hashing [" + relativePath + "]");

                    currentHash = Hasher.Hash(filePath);

                    string outputPath = Path.Combine(path ?? UserConfigStruct.InstallPath, Utils.OutputFolder, relativePath + Utils.PackedExtension).ToLower();

                    string outputFolder = Path.GetDirectoryName(outputPath);

                    if (!Directory.Exists(outputFolder)) Directory.CreateDirectory(outputFolder);

                    Console.WriteLine("Compressing [" + relativePath + "]");

                    CompressFile(filePath, outputPath);
                }

                long fileLength = fileStruct != null ? fileStruct.Size : (new FileInfo(filePath)).Length;

                filesStruct.Add(relativePath, new FileStruct()
                {
                    Hash = currentHash,
                    Size = fileLength
                });
            });

            cs.Files = filesStruct;

            if (filesStruct.Any(fs => string.IsNullOrWhiteSpace(fs.Key) || fs.Value == null)) throw new InvalidDataException();

            Console.WriteLine(JsonConvert.SerializeObject(cs));

            File.WriteAllBytes(structurePath, Utils.SerealizeJson(cs));
        }*/

        /*public static void CompressFile(string sourceFile, string destinationFile)
        {
            using (FileStream originalFileStream = new FileStream(sourceFile, FileMode.Open, FileAccess.Read))
            {
                using (FileStream compressedFileStream = new FileStream(destinationFile, FileMode.Create))
                {
                    using (DeflateStream compressionStream = new DeflateStream(compressedFileStream, CompressionLevel.Optimal))
                    {
                        originalFileStream.CopyTo(compressionStream);
                    }
                }
            }
        }*/
    }
}
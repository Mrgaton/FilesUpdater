//#define Parallel

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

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

                if (oldSnapshot == null || !oldSnapshot.Files.ContainsKey(relativePath) || currentHash != (fileStruct = oldSnapshot.Files[relativePath]).Hash)
                {
                    string packedPath = Path.Combine(tarjetPath, Utils.OutputFolder, relativePath + Utils.PackedExtension).ToLower();

                    string outputFolder = Path.GetDirectoryName(packedPath);

                    if (!Directory.Exists(outputFolder)) Directory.CreateDirectory(outputFolder);

                    Console.WriteLine("Compressing [" + relativePath + "]");

                    CompressFile(filePath, packedPath);

                    fileStruct = null;
                }

                long fileLength = fileStruct != null ? fileStruct.Size : (new FileInfo(filePath)).Length;

                filesStruct.TryAdd(relativePath, new FileStruct()
                {
                    Hash = currentHash,
                    Size = fileLength
                });
#if Parallel
            });
#else
            }
#endif
            cs.Files = new Dictionary<string, FileStruct>(filesStruct);

            if (filesStruct.Any(fs => string.IsNullOrWhiteSpace(fs.Key) || fs.Value == null)) throw new InvalidDataException();

            using (FileStream fs = File.OpenWrite(structurePath))
            {
                fs.SetLength(0);

                Utils.Serialize(fs, cs);
            }

            // Console.WriteLine(JsonConvert.SerializeObject(cs));

            //File.WriteAllBytes(structurePath, Utils.SerealizeJson(cs));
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

        public static void CompressFile(string sourceFile, string destinationFile)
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
        }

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
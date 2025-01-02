using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;

namespace FilesUpdater_Lib
{
    public static class Compiler
    {
        public static void Compile(string? path = null)
        {
            if (!UserConfigStruct.Loaded) Utils.ThrowNullConfig();

            Console.WriteLine();

            ConfigStructure cs = new ConfigStructure();

            cs.Revision++;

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

                uint currentHash = Hasher.Hash(filePath);

                FileStruct? fileStruct = null;

                //Console.WriteLine((oldSnapshot == null) + "||" + !oldSnapshot.Files.ContainsKey(relativePath) +"||"+ (oldSnapshot.Files.TryGetValue(relativePath, out fileStruct) && currentHash != fileStruct.Hash));

                if (oldSnapshot == null || !oldSnapshot.Files.ContainsKey(relativePath) || (oldSnapshot.Files.TryGetValue(relativePath, out fileStruct) && currentHash != fileStruct.Hash))
                {
                    string outputPath = Path.Combine(path ?? UserConfigStruct.InstallPath, Utils.OutputFolder, relativePath + Utils.PackedExtension).ToLower();
                    string outputFolder = Path.GetDirectoryName(outputPath);

                    if (!Directory.Exists(outputFolder)) Directory.CreateDirectory(outputFolder);

                    Console.WriteLine("Compressing [" + relativePath + "]");

                    CompressFile(filePath, outputPath);

                    Console.WriteLine("Hashing [" + relativePath + "]");
                }

                long fileLength = fileStruct != null ? fileStruct.Size : (new FileInfo(filePath)).Length;

                filesStruct.Add(relativePath, new FileStruct()
                {
                    Hash = currentHash,
                    Size = fileLength
                });
            });

            cs.Files = filesStruct;

            Console.WriteLine(JsonConvert.SerializeObject(cs));

            File.WriteAllBytes(structurePath, Utils.SerealizeJson(cs));
        }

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
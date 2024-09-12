using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;

namespace FilesUpdater
{
    internal static class Compiler
    {
        public static void Compile()
        {
            ConfigStructure cs = new ConfigStructure();

            cs.Revision++;

            string outFolder = Path.Combine(Program.CurrentPath, Utils.OutputFolder);

            if (!Directory.Exists(outFolder)) Directory.CreateDirectory(outFolder);

            Utils.RemoveUnmatchingFiles(Utils.GetDirFiles(Program.CurrentPath), outFolder);

            Dictionary<string, FileStruct> filesStruct = new Dictionary<string, FileStruct>();

            Parallel.ForEach(Utils.GetDirFiles(), new ParallelOptions() { MaxDegreeOfParallelism = Environment.ProcessorCount }, relativePath =>
            {
                string filePath = Path.Combine(Program.CurrentPath, relativePath);

                if (!File.Exists(filePath)) return;

                string outputPath = Path.Combine(Program.CurrentPath, Utils.OutputFolder, relativePath + Utils.PackedExtension).ToLower();
                string outputFolder = Path.GetDirectoryName(outputPath);

                if (!Directory.Exists(outputFolder)) Directory.CreateDirectory(outputFolder);

                Console.WriteLine("Compressing [" + relativePath + "]");

                CompressFile(filePath, outputPath);

                Console.WriteLine("Hashing [" + relativePath + "]");

                FileInfo info = new FileInfo(filePath);

                filesStruct.Add(relativePath, new FileStruct()
                {
                    Hash = Hasher.Hash(filePath),
                    Size = info.Length
                });
            });

            cs.Files = filesStruct;

            File.WriteAllBytes(Path.Combine(Program.CurrentPath, Utils.OutputFolder, Utils.ConfigFileName), Utils.SerealizeJson(cs));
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
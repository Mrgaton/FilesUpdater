using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using static AnsiHelper;

namespace FilesUpdater_Lib
{
    public static class Utils
    {
        public static readonly Assembly CurrentAssembly = Assembly.GetEntryAssembly();
        public static readonly string ExecutablePath = CurrentAssembly.Location;
        public static readonly string CurrentFileName = Path.GetFileNameWithoutExtension(ExecutablePath);
        public static readonly string CurrentPath = Path.GetDirectoryName(ExecutablePath);

        public static readonly bool DeleteEmptyDirectories = true;

        public static readonly string OutputFolder = ".upd";
        public static readonly string ConfigFileName = ".snapshot";
        public static readonly string PackedExtension = ".upack";

        public static readonly string[] StaticExcludedDirectories = [Utils.OutputFolder];

        public static readonly string[] StaticExcludedFiles = [
            ConfigFileName,
            //CurrentFileName+ ".exe",
            CurrentFileName+ ".cck",
            CurrentFileName + ".pdb"
        ]; 

        public static byte[] SerealizeJson(object ob) => Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(ob)).Compress().Transform();

        public static T DeserealizeJson<T>(byte[] dt) => JsonConvert.DeserializeObject<T>(Encoding.UTF8.GetString(dt.Transform().Decompress()));

        public static string[] GetDirFiles() => GetDirFiles(UserConfigStruct.InstallPath);

        public static string[] GetDirFiles(string dir, string? rootDir = null)
        {
            if (string.IsNullOrEmpty(dir)) return GetDirFiles();

            List<string> files = new List<string>();

            foreach (var file in Directory.EnumerateFiles(dir))
            {
                if (UserConfigStruct.ExcludedExtensions.Any(f => file.EndsWith(f, StringComparison.InvariantCultureIgnoreCase)))
                    continue;

                if (UserConfigStruct.ExcludedFiles.Any(f => file.EndsWith(f,StringComparison.InvariantCultureIgnoreCase)))
                    continue;

                string filePath = file.Replace((rootDir ?? dir), "").TrimStart('\\');

                if (filePath.EndsWith(PackedExtension, StringComparison.InvariantCultureIgnoreCase)) filePath = filePath.Substring(0, filePath.Length - Utils.PackedExtension.Length);

                files.Add(filePath);
            }

            foreach (var subdir in Directory.EnumerateDirectories(dir))
            {
                if (UserConfigStruct.ExcludedDirectories.Any(d => subdir.EndsWith(d, StringComparison.InvariantCultureIgnoreCase)))
                    continue;

                foreach (var file in GetDirFiles(subdir, (rootDir ?? dir)))
                {
                    files.Add(file);
                }
            }

            if (DeleteEmptyDirectories && files.Count == 0 && Directory.GetDirectories(dir).Length == 0)
            {
                if (!UserConfigStruct.ExcludedDirectories.Any(d => dir.EndsWith(d, StringComparison.InvariantCultureIgnoreCase)))
                {
                    Directory.Delete(dir);
                }
            }

            return files.ToArray();
        }

        public static int RemoveUnmatchingFiles(string[] paths, string directory)
        {
            int filesRemoved = 0;

            var files = GetDirFiles(directory);

            foreach (var file in files)
            {
                if (UserConfigStruct.ExcludedExtensions.Any(e => file.EndsWith(e, StringComparison.InvariantCultureIgnoreCase)))
                    continue;

                if (UserConfigStruct.ExcludedFiles.Any(f => file.EndsWith(f, StringComparison.InvariantCultureIgnoreCase)))
                    continue;

                if (!paths.Contains(file, StringComparer.InvariantCultureIgnoreCase)) //if (!paths.Any(p => string.Equals(file, p, StringComparison.InvariantCultureIgnoreCase)))
                {
                    ConsoleHelper.WriteLine(AnsiColors.Red, "Removing ",
                        AnsiColors.Silver, file);

                    File.Delete(Path.Combine(directory, file));

                    filesRemoved++;
                }
            }

            if (filesRemoved > 0) Console.WriteLine();

            return filesRemoved;
        }

        public static bool PathEqual(string a, string b)
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.InvariantCultureIgnoreCase);
        }

        public static void ThrowNullConfig() => throw new NullReferenceException(nameof(UserConfigStruct) + " is not loaded, use " + nameof(UserConfigStruct.LoadFrom) + " with valid data to load config.");
    }

    public static class ByteArrayExtensions
    {
        public static byte[] Compress(this byte[] data)
        {
            using (var compressedStream = new MemoryStream())
            {
                using (var compressionStream = new DeflateStream(compressedStream, CompressionLevel.Optimal))
                {
                    compressionStream.Write(data, 0, data.Length);
                }

                return compressedStream.ToArray();
            }
        }

        public static byte[] Decompress(this byte[] data)
        {
            using (var compressedStream = new MemoryStream(data))
            {
                using (var decompressionStream = new DeflateStream(compressedStream, CompressionMode.Decompress))
                {
                    using (var resultStream = new MemoryStream())
                    {
                        decompressionStream.CopyTo(resultStream);

                        return resultStream.ToArray();
                    }
                }
            }
        }

        private static byte[] DefaultKey = [0x9f, 0x3a, 0x19, 0x90, 0x01, 0xe1, 0x6e, 0x30, 0x44, 0xde, 0x20, 0x27, 0xec, 0xf1, 0x32, 0x0c, 0xba, 0x15, 0x56, 0x9c, 0xca, 0x4e, 0xdb, 0xe5, 0xa5, 0x85, 0x95, 0xd2, 0x35, 0x41, 0xd9, 0x83, 0xb0, 0xcf, 0x5d, 0x97, 0x73, 0x2a, 0x67, 0x5b, 0xdb, 0xea, 0x98, 0xd6, 0xcb, 0xaf, 0x93, 0x1e, 0xeb, 0x31, 0x85, 0xe1, 0x77, 0x35, 0xd8, 0xe7, 0x4d, 0x6b, 0x47, 0x92, 0x3d, 0xb7, 0xce, 0xf8, 0x1d, 0xb8, 0xd9, 0x06, 0x97, 0xb9, 0x46, 0x8c, 0x0d, 0x45, 0x20, 0xc5, 0x5c, 0x48, 0xf8, 0xea, 0x36, 0x34, 0x10, 0xca, 0xb9, 0x0c, 0x0c, 0x83];

        public static byte[] Transform(this byte[] data) => Transform(data, DefaultKey);

        public static byte[] Transform(this byte[] data, byte[] key)
        {
            byte[] result = new byte[data.Length];

            for (int i = 0; i < data.Length; i++)
            {
                result[i] = (byte)(data[i] ^ key[i % key.Length]);
            }

            return result;
        }
    }
}
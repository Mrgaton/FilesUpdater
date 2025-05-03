#define Parallel

using Microsoft.VisualBasic;
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Xml.Linq;

namespace FilesUpdaterLib
{
    public static class Compiler
    {
        static class IconExtractor
        {
            // Resource types
            static readonly IntPtr RT_GROUP_ICON = (IntPtr)14;
            static readonly IntPtr RT_ICON = (IntPtr)3;
            const uint LOAD_LIBRARY_AS_DATAFILE = 0x00000002;

            // Structures for parsing RT_GROUP_ICON
            [StructLayout(LayoutKind.Sequential, Pack = 2)]
            struct GRPICONDIR
            {
                public short reserved;   // must be 0
                public short type;       // 1 for icons
                public short count;      // number of entries
            }
            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            struct GRPICONDIRENTRY
            {
                public byte width;
                public byte height;
                public byte colorCount;
                public byte reserved;
                public short planes;
                public short bitCount;
                public int bytesInRes;
                public short id;         // resource ID
            }

            // P/Invoke declarations
            [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
            static extern IntPtr LoadLibraryEx(string lpFileName, IntPtr hFile, uint dwFlags);
            [DllImport("kernel32.dll", SetLastError = true)]
            static extern bool FreeLibrary(IntPtr hModule);
            [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
            static extern IntPtr FindResource(IntPtr hModule, IntPtr lpName, IntPtr lpType);
            [DllImport("kernel32.dll", SetLastError = true)]
            static extern IntPtr LoadResource(IntPtr hModule, IntPtr hResInfo);
            [DllImport("kernel32.dll")]
            static extern IntPtr LockResource(IntPtr hResData);
            [DllImport("kernel32.dll", SetLastError = true)]
            static extern uint SizeofResource(IntPtr hModule, IntPtr hResInfo);
            [DllImport("user32.dll")]
            static extern IntPtr CreateIconFromResourceEx(
                IntPtr presbits, uint cb, bool fIcon, uint version,
                int cxDesired, int cyDesired, uint flags);
            [DllImport("user32.dll", SetLastError = true)]
            static extern bool DestroyIcon(IntPtr hIcon);
            [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
            static extern bool EnumResourceNames(
                IntPtr hModule, IntPtr lpszType,
                EnumResNameProc lpEnumFunc, IntPtr lParam);
            delegate bool EnumResNameProc(
                IntPtr hModule, IntPtr lpszType, IntPtr lpszName, IntPtr lParam);

            public static List<Icon> ExtractAll(string exePath, int maxSize = 256)
            {
                var output = new List<Icon>();
                IntPtr hMod = LoadLibraryEx(exePath, IntPtr.Zero, LOAD_LIBRARY_AS_DATAFILE);
                if (hMod == IntPtr.Zero) return output;

                // Enumerate every RT_GROUP_ICON entry
                EnumResourceNames(hMod, RT_GROUP_ICON, (h, t, name, lparam) =>
                {
                    // Load the GROUP_ICON data
                    var hResInfo = FindResource(hMod, name, RT_GROUP_ICON);
                    var hResData = LoadResource(hMod, hResInfo);
                    var ptrDir = LockResource(hResData);

                    // Read header
                    var dir = Marshal.PtrToStructure<GRPICONDIR>(ptrDir);
                    int count = dir.count;
                    int entrySz = Marshal.SizeOf<GRPICONDIRENTRY>();

                    // Pick the entry with largest width×height
                    GRPICONDIRENTRY bestEntry = default;
                    IntPtr basePtr = ptrDir + Marshal.SizeOf<GRPICONDIR>();
                    for (int i = 0; i < count; i++)
                    {
                        var entPtr = IntPtr.Add(ptrDir, Marshal.SizeOf<GRPICONDIR>() + i * entrySz);
                        var entry = Marshal.PtrToStructure<GRPICONDIRENTRY>(entPtr);
                        if (bestEntry.id == 0
                            || entry.width * entry.height > bestEntry.width * bestEntry.height)
                        {
                            bestEntry = entry;
                        }
                    }

                    // Load the raw icon bits by resource ID
                    var hIconRes = FindResource(hMod, (IntPtr)bestEntry.id, RT_ICON);
                    var hIconData = LoadResource(hMod, hIconRes);
                    var ptrBits = LockResource(hIconData);
                    uint size = SizeofResource(hMod, hIconRes);

                    // Create an HICON (this will give you the full PNG-based image if embedded)
                    IntPtr hIcon = CreateIconFromResourceEx(
                        ptrBits, size, true, 0x00030000,
                        maxSize, maxSize, 0);

                    if (hIcon != IntPtr.Zero)
                    {
                        // Wrap in System.Drawing.Icon
                        var ico = (Icon)Icon.FromHandle(hIcon).Clone();
                        DestroyIcon(hIcon);
                        output.Add(ico);
                    }

                    return true;    // continue enumeration
                }, IntPtr.Zero);

                FreeLibrary(hMod);
                return output;
            }
        }
        public static void Compile(string? path = null)
        {
            var exe = Directory.GetFiles(path, "*.exe").FirstOrDefault();
            if (exe == null) return;

            var icons = IconExtractor.ExtractAll(exe, maxSize: 256);
            if (icons.Count == 0) return;

            var biggest = icons
                .OrderByDescending(ic => ic.Width * ic.Height)
                .First();


            // 4) Save to disk
            using var fsa = File.OpenWrite("..\\..\\..\\..\\FilesUpdater\\app.ico");
            biggest.Save(fsa);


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

                    BrotliFile(filePath, packedPath);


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
        /*public static void BrotliFile(string sourceFile, string destinationFile)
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
        }*/
        private const int BufferSize = 81920 * 4;

        /*public static void BrotliFile(string sourceFile, string destinationFile)
        {
            int quality = 11;
            
            // Configure the process start information.
            var startInfo = new ProcessStartInfo
            {
                FileName = "brotli.exe",
                Arguments = $"-Z --large_window=28 -o \"{destinationFile}\" \"{sourceFile}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using (var process = new Process { StartInfo = startInfo })
            {
                try
                {
                    process.Start();

                    string output = process.StandardOutput.ReadToEnd();

                    string error = process.StandardError.ReadToEnd();

                    // Wait for the process to exit.
                     process.WaitForExit();

                    if (process.ExitCode != 0)
                    {
                        throw new Exception($"Brotli compression failed with exit code {process.ExitCode}: {error}");
                    }
                }
                catch (Exception ex)
                {
                    // Handle any exceptions that occur during process execution.
                    throw new Exception("An error occurred while compressing the file.", ex);
                }
            }
        }*/

         public static void BrotliFile(string sourceFile, string destinationFile)
         {
             using (FileStream originalStream = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: BufferSize))
             using (FileStream compressedStream = new FileStream(destinationFile, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, bufferSize: BufferSize))
             {
                 // Create the BrotliEncoder with maximum quality (11) and maximum window size (24).

                 int quality = SelectQuality(originalStream.Length);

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
        private static int SelectQuality(long length)
        {
            if (length > 125L << 20) return 4;
            else if (length > 100L << 20) return 5;
            else if (length > 75L << 20) return 7;
            else if (length > 55L << 20) return 9;
            else if (length > 25L << 20) return 10;
            else return 11;
        }
    }
}
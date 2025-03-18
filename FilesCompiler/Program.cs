using FilesUpdaterLib;
using System.Diagnostics;
using System.IO.Compression;

namespace FilesCompiler
{
    internal class Program
    {

        static void CompressWithBrotli(string filePath)
        {
            string brotliPath = filePath + ".br";

            using (FileStream inputFile = File.OpenRead(filePath))
            using (FileStream outputFile = File.Create(brotliPath))
            using (BrotliStream brotliStream = new BrotliStream(outputFile, new BrotliCompressionOptions() { Quality = 9}))
            {
                inputFile.CopyTo(brotliStream);
            }

            Console.WriteLine("Brotli compression complete: " + brotliPath);
        }

        static void CompressWithDeflate(string filePath)
        {
            string deflatePath = filePath + ".deflate";

            using (FileStream inputFile = File.OpenRead(filePath))
            using (FileStream outputFile = File.Create(deflatePath))
            using (DeflateStream deflateStream = new DeflateStream(outputFile, CompressionLevel.SmallestSize))
            {
                inputFile.CopyTo(deflateStream);
            }

            Console.WriteLine("Deflate compression complete: " + deflatePath);
        }
        static void BenchmarkDecompression(byte[] compressedData, Func<Stream, Stream> decompressorFactory, string methodName)
        {
            Console.WriteLine($"Benchmarking {methodName} decompression...");
            long totalMilliseconds = 0;
            const int iterations = 3;

            for (int i = 0; i < iterations; i++)
            {
                using (var input = new MemoryStream(compressedData))
                using (var decompressor = decompressorFactory(input))
                using (var output = new MemoryStream())
                {
                    var sw = Stopwatch.StartNew();
                    decompressor.CopyTo(output);
                    sw.Stop();
                    Console.WriteLine($"Iteration {i + 1}: {sw.ElapsedMilliseconds} ms");
                    totalMilliseconds += sw.ElapsedMilliseconds;
                }
            }
            Console.WriteLine($"Average {methodName} decompression time: {totalMilliseconds / (double)iterations} ms");
            Console.WriteLine();
        }
        static void Main(string[] args)
        {
            byte[] deflateData = File.ReadAllBytes(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads\\SignalSetup.exe.deflate"));

            byte[] brotliNativeData = File.ReadAllBytes(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads\\SignalSetup.exe.br"));
            // Benchmark decompression for each method.
            BenchmarkDecompression(deflateData, stream => new DeflateStream(stream, CompressionMode.Decompress), "Deflate (native)");

            BenchmarkDecompression(brotliNativeData, stream => new Brotli.BrotliStream(stream, CompressionMode.Decompress), "Brotli (native)");

            BenchmarkDecompression(brotliNativeData, stream => new BrotliSharpLib.BrotliStream(stream, CompressionMode.Decompress), "BrotliSharpLib");
            BenchmarkDecompression(brotliNativeData, stream => new BrotliStream(stream, CompressionMode.Decompress), "Brotli net");

            Console.WriteLine("Benchmark complete.");


            Console.ReadLine();

            string filePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads\\SignalSetup.exe");
            if (!File.Exists(filePath))
            {
                Console.WriteLine("File not found.");
                return;
            }

            CompressWithBrotli(filePath);
            CompressWithDeflate(filePath);


            return;
            Console.WriteLine("FilesCompiler!!!!");

            args = ["compile", "..\\..\\..\\..\\FilesUpdater\\updater.config.ini", "C:\\Example\\Input"];

            Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Idle;

            if (args.Length > 0)
            {
                if (string.Equals(args[0],"compile",StringComparison.InvariantCultureIgnoreCase))
                {
                    Console.WriteLine("Ussage: compile 'configFile' 'pathToCompile'");

                    Console.WriteLine(Path.GetFullPath(args[1]));

                    UserConfigStruct.LoadFrom(File.ReadAllText(args[1]));

                    Compiler.Compile(args[2] ?? ".");
                }
                else
                {
                    Console.WriteLine("Uknown argument :c");
                }
            }
        }
    }
}

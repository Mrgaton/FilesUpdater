using FilesUpdaterLib;
using System.Diagnostics;

namespace FilesCompiler
{
    internal class Program
    {
        static async Task<int> Main(string[] args)
        {
            AnsiHelper.InitConsle();

            Console.WriteLine("=== FilesCompiler ===");

#if DEBUG
            if (args.Length == 0)
            {
                args = ["compile", "..\\..\\..\\FilesUpdater\\updater.config.json", "C:\\Example\\Input", "C:\\Example\\Output"];
            }
#endif

            bool fast = false;
            bool lowPriority = false;
            List<string> positionalArgs = [];

            foreach (var arg in args)
            {
                if (arg.Equals("-fast", StringComparison.OrdinalIgnoreCase) || arg.Equals("--fast", StringComparison.OrdinalIgnoreCase))
                {
                    fast = true;
                }
                else if (arg.Equals("--low-priority", StringComparison.OrdinalIgnoreCase) || arg.Equals("-low", StringComparison.OrdinalIgnoreCase))
                {
                    lowPriority = true;
                }
                else
                {
                    positionalArgs.Add(arg);
                }
            }

            if (lowPriority)
            {
                try
                {
                    Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
                }
                catch { }
            }

            if (positionalArgs.Count == 0)
            {
                PrintUsage();
                return 1;
            }

            string command = positionalArgs[0];

            if (string.Equals(command, "compile", StringComparison.OrdinalIgnoreCase))
            {
                if (positionalArgs.Count < 4)
                {
                    Console.Error.WriteLine("Error: Missing required arguments for 'compile'.\n");
                    PrintUsage();
                    return 1;
                }

                string configPath = Path.GetFullPath(positionalArgs[1]);
                if (!File.Exists(configPath))
                {
                    Console.Error.WriteLine($"Error: Config file not found at: {configPath}");
                    return 1;
                }

                string targetPath = Path.GetFullPath(positionalArgs[2]);
                if (!Directory.Exists(targetPath))
                {
                    Console.Error.WriteLine($"Error: Target directory not found at: {targetPath}");
                    return 1;
                }

                string outPath = Path.GetFullPath(positionalArgs[3]);

                Console.WriteLine("Config path: " + configPath);
                Console.WriteLine("Target Path: " + targetPath);
                Console.WriteLine("Output Path: " + outPath);
                if (fast) Console.WriteLine("Mode: Fast compression enabled");

                try
                {
                    await UserConfigLoader.LoadFrom(File.ReadAllText(configPath));

                    if (UserConfigLoader.UserConfig == null)
                    {
                        Console.Error.WriteLine("Error: Failed to load user configuration.");
                        return 1;
                    }

                    Compiler.Compile(targetPath, outPath, fast);
                    Console.WriteLine("\nCompilation completed successfully!");
                    return 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("\nCompilation failed with error: " + ex.Message);
                    Console.Error.WriteLine(ex.ToString());
                    return 1;
                }
            }
            else if (string.Equals(command, "analyze-cdc", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(command, "analyze", StringComparison.OrdinalIgnoreCase))
            {
                if (positionalArgs.Count < 2)
                {
                    Console.Error.WriteLine("Error: Missing directory argument(s) for 'analyze-cdc'.\n");
                    PrintUsage();
                    return 1;
                }

                try
                {
                    if (positionalArgs.Count == 2)
                    {
                        string folder = Path.GetFullPath(positionalArgs[1]);
                        Console.WriteLine($"Starting single folder CDC deduplication analysis on: {folder}...");
                        var report = await CdcDedupAnalyzer.AnalyzeFolderAsync(folder);
                        Console.WriteLine(report.ToString());
                    }
                    else
                    {
                        string baseFolder = Path.GetFullPath(positionalArgs[1]);
                        string updateFolder = Path.GetFullPath(positionalArgs[2]);
                        Console.WriteLine($"Starting two-path CDC update reusability analysis:\n  Base (V1):   {baseFolder}\n  Update (V2): {updateFolder}...\n");
                        var report = await CdcDedupAnalyzer.AnalyzeUpdateAsync(baseFolder, updateFolder);
                        Console.WriteLine(report.ToString());
                    }

                    return 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("\nAnalysis failed with error: " + ex.Message);
                    Console.Error.WriteLine(ex.ToString());
                    return 1;
                }
            }
            else
            {
                Console.Error.WriteLine($"Error: Unknown command '{command}'.\n");
                PrintUsage();
                return 1;
            }
        }

        private static void PrintUsage()
        {
            Console.WriteLine("Usage:");
            Console.WriteLine("  FilesCompiler.exe compile <configPath.json> <targetPath> <packedOutputPath> [-fast] [--low-priority]");
            Console.WriteLine("  FilesCompiler.exe analyze-cdc <folder> [--low-priority]");
            Console.WriteLine("  FilesCompiler.exe analyze-cdc <baseFolder> <updateFolder> [--low-priority]");
            Console.WriteLine("\nOptions:");
            Console.WriteLine("  -fast, --fast        Use faster compression (lower quality levels)");
            Console.WriteLine("  --low-priority       Run process with BelowNormal CPU priority");
        }
    }
}

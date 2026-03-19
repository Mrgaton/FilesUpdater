using FilesUpdaterLib;
using System.Diagnostics;

namespace FilesCompiler
{
    internal class Program
    {
        static void Main(string[] args)
        {
            Console.WriteLine("FilesCompiler!!!!");

#if DEBUG
            args = ["compile", "..\\..\\..\\..\\FilesUpdater\\updater.config.ini", "C:\\Example\\Input", "https://example.com/example/repository.git"];
            //args = ["git", "C:\\Example\\Input", "https://example.com/example/repository.git"];
#endif

            Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Idle;

            if (args.Length > 0)
            {

                if (string.Equals(args[0], "compile", StringComparison.InvariantCultureIgnoreCase))
                {
                    string path = Path.GetFullPath(args[1]);

                    Console.WriteLine("Config path: " + path);
                    UserConfigStruct.LoadFrom(File.ReadAllText(args[1]));

                    Console.WriteLine("Target Path: " + Path.GetFullPath(args[2]));
                    Compiler.Compile(args[2] ?? ".");
                }
                else
                {
                    Console.WriteLine("Uknown argument :c");
                    Ussage();
                }
            }
            else
            {
                Ussage();
            }
        }

        private static void Ussage()
        {
            Console.WriteLine("Usage:");
            Console.WriteLine("FilesCompiler.exe compile <configPath> <targetPath> <gitRepoUrl>");
            Console.WriteLine("FilesCompiler.exe git <targetPath> <gitRepoUrl>");
        }
    }
}

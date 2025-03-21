using FilesUpdaterLib;
using System.Diagnostics;
using System.IO.Compression;

namespace FilesCompiler
{
    internal class Program
    {
        static void Main(string[] args)
        {
            Console.WriteLine("FilesCompiler!!!!");

            //args = ["compile", "..\\..\\..\\..\\FilesUpdater\\updater.config.ini", "C:\\Example\\Input"];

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

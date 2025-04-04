using FilesUpdaterLib;
using System.Diagnostics;

namespace FilesCompiler
{
    internal class Program
    {
        static void Main(string[] args)
        {
            Console.WriteLine("FilesCompiler!!!!");

            //args = ["compile", "..\\..\\..\\..\\FilesUpdater\\updater.config.ini", "C:\\Example\\Input"];
            args = ["git", "C:\\Example\\Input", "https://example.com/example/repository.git"];

            Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Idle;

            if (args.Length > 0)
            {
                Console.WriteLine(@"Usage:
    compile 'configFile' 'pathToCompile'
    git  'filesDir' 'repoUrl'");

                if (string.Equals(args[0], "compile", StringComparison.InvariantCultureIgnoreCase))
                {
                    Console.WriteLine(Path.GetFullPath(args[1]));

                    UserConfigStruct.LoadFrom(File.ReadAllText(args[1]));

                    Compiler.Compile(args[2] ?? ".");
                }
                else if (string.Equals(args[0], "git", StringComparison.InvariantCultureIgnoreCase))
                {
                    string path = Path.GetFullPath(args[1]);

                    Console.WriteLine(path);

                    GitConfigure.SetupAndPushNewRepoHistory(path, args[2]);
                }
                else
                {
                    Console.WriteLine("Uknown argument :c");
                }
            }
        }
    }
}

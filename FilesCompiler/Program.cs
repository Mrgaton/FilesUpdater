using FilesUpdaterLib;
using System.Diagnostics;

namespace FilesCompiler
{
    internal class Program
    {
        static void Main(string[] args)
        {
            //Compiler.BrotliFile("C:\\Example\\sample.ucas", "C:\\Example\\sample.br");


            //return;

            Console.WriteLine("FilesCompiler!!!!");

#if DEBUG
            args = ["compile", "..\\..\\..\\..\\FilesUpdater\\updater.config.ini", "C:\\Example\\Input", "https://example.com/example/repository.git"];
            //args = ["git", "C:\\Example\\Input", "https://example.com/example/repository.git"];
#endif

            Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Idle;
             
            if (args.Length > 0)
            {
                Console.WriteLine(@"Usage:
    compile 'configFile' 'pathToCompile' 'repoUrl'
    git  'filesDir' 'repoUrl'");

                if (string.Equals(args[0], "compile", StringComparison.InvariantCultureIgnoreCase))
                {
                    string path = Path.GetFullPath(args[1]);

                    Console.WriteLine("Config path: " + path);

                    UserConfigStruct.LoadFrom(File.ReadAllText(args[1]));

                    Console.WriteLine("Target Path: " + Path.GetFullPath(args[2]));

                    Compiler.Compile(args[2] ?? ".");

                    if (args.Length >= 4 && !string.IsNullOrEmpty(args[3]))
                    {
                        GitConfigure.SetupAndPushNewRepoHistory(Path.Combine(args[2], Utils.OutputFolder), args[3]);
                    }
                }
                else if (string.Equals(args[0], "git", StringComparison.InvariantCultureIgnoreCase))
                {
                    string path = Path.GetFullPath(args[1]);

                    GitConfigure.SetupAndPushNewRepoHistory(Path.Combine(path, Utils.OutputFolder), args[2]);

                    throw new Exception("Not working now");
                }
                else
                {
                    Console.WriteLine("Uknown argument :c");
                }
            }
        }
    }
}

using FilesUpdaterLib;

namespace FilesCompiler
{
    internal class Program
    {
        static void Main(string[] args)
        {
            Console.WriteLine("FilesCompiler!!!!");

            if (args.Length > 0)
            {
                if (string.Equals(args[0],"compile",StringComparison.InvariantCultureIgnoreCase))
                {
                    Compiler.Compile(args[1] ?? ".");
                }
                else
                {
                    Console.WriteLine("Uknown argument :c");
                }
            }
        }
    }
}

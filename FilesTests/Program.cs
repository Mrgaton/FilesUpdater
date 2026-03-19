using System.Diagnostics;

namespace FilesTests
{
    internal class Program
    {
        static void Main(string[] args)
        {
            Console.WriteLine("Setting up benchmark...");

          
        }

        /// <summary>
        /// Forces Garbage Collection so memory allocations from previous 
        /// tests don't skew the results of the next test.
        /// </summary>
        private static void PrepareForBenchmark()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }
}
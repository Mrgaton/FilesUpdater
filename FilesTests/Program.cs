using Photino.NET;
using System.Diagnostics;

namespace FilesTests
{
    internal class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Console.WriteLine("Setting up benchmark...");

            var window = new PhotinoWindow()
               .SetTitle("Velocis App")
               .SetChromeless(true)
               .SetUseOsDefaultSize(false)
               .SetUseOsDefaultLocation(false)
               .SetSize(768 * 2, 512 * 2)
               .SetResizable(true)
               .SetDevToolsEnabled(true)
               .SetContextMenuEnabled(false)
               .Center()

               .Load(args.Length > 0 ? args[0] : "https://google.com/");

            window.SetLogVerbosity(0);

            window.WaitForClose();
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
using System;
using static AnsiHelper;

namespace FilesUpdater_Lib
{
    public static class ConsoleHelper
    {
        public static void WriteLine(params object[] s)
        {
            Console.WriteLine(AnsiColors.DarkGray + $"[{DateTime.Now.ToString("HH:mmmm:ss")}] " + string.Join(null, s));
        }

        public static void Write(params object[] s)
        {
            Console.Write(AnsiColors.DarkGray + $"[{DateTime.Now.ToString("HH:mmmm:ss")}] " + string.Join(null, s));
        }
    }
}
using System;

namespace FilesUpdater_Lib
{
    public static class ConsoleHelper
    {
        public static void WriteLine(params object[] s)
        {
            Console.WriteLine(AnsiColor.DarkGray + $"[{DateTime.Now.ToString("HH:mmmm:ss")}] " + string.Join(null, s));
        }

        public static void Write(params object[] s)
        {
            Console.Write(AnsiColor.DarkGray + $"[{DateTime.Now.ToString("HH:mmmm:ss")}] " + string.Join(null, s));
        }
    }

    public static class AnsiColor
    {
        public const string Black = "\x1b[30m";
        public const string Red = "\x1b[31m";
        public const string Green = "\x1b[32m";
        public const string Yellow = "\x1b[33m";
        public const string Blue = "\x1b[34m";
        public const string Magenta = "\x1b[35m";
        public const string Cyan = "\x1b[36m";
        public const string White = "\x1b[37m";
        public const string BrightBlack = "\x1b[90m";
        public const string BrightRed = "\x1b[91m";
        public const string BrightGreen = "\x1b[92m";
        public const string BrightYellow = "\x1b[93m";
        public const string BrightBlue = "\x1b[94m";
        public const string BrightMagenta = "\x1b[95m";
        public const string BrightCyan = "\x1b[96m";
        public const string BrightWhite = "\x1b[97m";
        public const string Reset = "\x1b[0m";

        public const string Orange = "\x1b[38;5;208m";
        public const string LightGray = "\x1b[38;5;250m";
        public const string DarkGray = "\x1b[38;5;240m";
        public const string LightRed = "\x1b[38;5;217m";
        public const string LightGreen = "\x1b[38;5;121m";
        public const string LightBlue = "\x1b[38;5;159m";
        public const string LightYellow = "\x1b[93m";
        public const string DarkYellow = "\x1b[33m";
        public const string LightPurple = "\x1b[95m";
        public const string DarkPurple = "\x1b[35m";
        public const string LightCyan = "\x1b[96m";
        public const string DarkCyan = "\x1b[36m";
        public const string Pink = "\x1b[38;5;200m";
        public const string Brown = "\x1b[38;5;130m";
        public const string Gold = "\x1b[38;5;172m";
        public const string Silver = "\x1b[38;5;145m";
        public const string Beige = "\x1b[38;5;230m";
        public const string Olive = "\x1b[38;5;64m";
    }
}
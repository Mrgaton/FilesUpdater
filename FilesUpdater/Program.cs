using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace FilesUpdater
{
    internal class Program
    {
        public static readonly string ExecutablePath = Assembly.GetExecutingAssembly().Location;

        public static readonly string CurrentFileName = Path.GetFileNameWithoutExtension(ExecutablePath);
        public static readonly string CurrentPath = Path.GetDirectoryName(ExecutablePath);

        //public static readonly string UserConfigPath = Path.Combine(CurrentPath, "updater.config.ini");

        public static readonly UserConfigStruct UserConfig = UserConfigStruct.LoadFrom(Encoding.UTF8.GetString(Properties.Resources.config.Decompress()));

        public static readonly string[] libs = [
            "Crc32.NET.dll",
            "Newtonsoft.Json.dll"
        ];

        /*public static UserConfigStruct GetConfig()
        {
            UserConfigStruct config;

            if (!File.Exists(UserConfigPath))
            {
                config = new UserConfigStruct();

                File.WriteAllText(UserConfigPath, JsonConvert.SerializeObject(config));
            }
            else
            {
                config = JsonConvert.DeserializeObject<UserConfigStruct>(File.ReadAllText(UserConfigPath));
            }

            return config;
        }*/

        private const int STD_OUTPUT_HANDLE = -11;

        private const uint ENABLE_VIRTUAL_TERMINAL_PROCESSING = 4;

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll")] private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

        [DllImport("kernel32.dll")] private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

        private static void Main(string[] args)
        {
            start:

            IntPtr handle = GetStdHandle(STD_OUTPUT_HANDLE);
            GetConsoleMode(handle, out uint mode);
            SetConsoleMode(handle, mode | ENABLE_VIRTUAL_TERMINAL_PROCESSING);

            //args = ["compile"];

            if (args.Length > 0)
            {
                switch (args[0])
                {
                    case "compile":
                        Compiler.Compile();
                        break;

#if DEBUG
                    case "config":
                        Console.WriteLine(string.Join("\n", Directory.GetFiles(".")));

                        var data = File.ReadAllBytes("..\\..\\updater.config.ini").Compress();

                        File.WriteAllBytes("..\\..\\Resources\\config", data);
                        break;
#endif
                }

                return;
            }

            string secureCheckPath = Path.Combine(CurrentPath, CurrentFileName + ".cck");

            bool secureCheck = File.Exists(secureCheckPath);

            bool usedDir = !secureCheck && (Directory.GetFiles(CurrentPath).Length != 1 || Directory.GetDirectories(CurrentPath).Length != 0);

            if (!secureCheck && usedDir)
            {
                WriteLine(AnsiColor.LightGray, '[', AnsiColor.Red, "Error", AnsiColor.LightGray, ']', AnsiColor.Yellow, " Installing this game here will delete all files unlinked to game resource files");
                Write(AnsiColor.LightGray, '[', AnsiColor.Red, "Error", AnsiColor.LightGray, ']', AnsiColor.Yellow, " Are you sure to install" + AnsiColor.Red + " \"" + AnsiColor.Cyan + UserConfig.ProyectName + AnsiColor.Red + '\"' + AnsiColor.Yellow + " here" + AnsiColor.Red + '?' + AnsiColor.LightGray + " (yes/no)" + AnsiColor.White + ": " + AnsiColor.DarkGray);

                if (Console.ReadLine().ToLower().Trim() == "yes")
                {
                    CreateSecureCheck(secureCheckPath);
                    Console.Clear();
                    goto start;
                }

                return;
            }
            else if (!usedDir)
            {
                CreateSecureCheck(secureCheckPath);
            }


            Write(AnsiColor.LightGray, '[', AnsiColor.Silver, "Info", AnsiColor.LightGray, ']', AnsiColor.Orange, " Fetching latest files");

            foreach (var lib in libs) CheckAndDownloadLib(lib);

            FilesChecker.Check();

            if (!string.IsNullOrWhiteSpace(UserConfig.ExecPath))
            {
                //UserConfig.ExecPath = "";

                /*if (UserConfig.Env != null)
                {
                    foreach (var kvp in UserConfig.Env)
                    {
                        Environment.SetEnvironmentVariable(kvp.Key, kvp.Value);
                    }
                }*/

                if (File.Exists(UserConfig.ExecPath))
                {
                    Process proc = Process.Start(new ProcessStartInfo()
                    {
                        FileName = UserConfig.ExecPath,
                        
                        Arguments = string.IsNullOrEmpty(UserConfig.ExecArgs) ? null : UserConfig.ExecArgs,
                        UseShellExecute = false,
                        Verb = UserConfig.Elevate ? "runas" : null,
                    });

                    proc.PriorityClass = ProcessPriorityClass.AboveNormal;
                    proc.PriorityBoostEnabled = true;
                }
            }

            Console.ForegroundColor = ConsoleColor.Yellow;
            Write(AnsiColor.LightGray, '[', AnsiColor.Silver, "Info", AnsiColor.LightGray, ']', AnsiColor.LightPurple, " Checks done launching entry point");
            Thread.Sleep(UserConfig.CloseTime);
        }

        public static void CreateSecureCheck(string secureCheckPath)
        {
            if (!File.Exists(secureCheckPath)) File.WriteAllBytes(secureCheckPath, [0]);
            File.SetAttributes(secureCheckPath,  FileAttributes.Hidden | FileAttributes.System);
        }
        public static void CheckAndDownloadLib(string libname)
        {
            string path = Path.Combine(CurrentPath, libname.ToLower());

            if (!File.Exists(path))
            {
                ServerHelper.DownloadFile(libname.ToLower(), path);
            }
        }

        public static void WriteLine(params object[] s)
        {
            Console.WriteLine(AnsiColor.DarkGray + $"[{DateTime.Now.ToString("HH:mmmm:ss")}] " + string.Join(null, s));
        }

        public static void Write(params object[] s)
        {
            Console.Write(AnsiColor.DarkGray + $"[{DateTime.Now.ToString("HH:mmmm:ss")}] " + string.Join(null, s));
        }
    }

    public class AnsiColor
    {
        public static string Black = "\x1b[30m";
        public static string Red = "\x1b[31m";
        public static string Green = "\x1b[32m";
        public static string Yellow = "\x1b[33m";
        public static string Blue = "\x1b[34m";
        public static string Magenta = "\x1b[35m";
        public static string Cyan = "\x1b[36m";
        public static string White = "\x1b[37m";
        public static string BrightBlack = "\x1b[90m";
        public static string BrightRed = "\x1b[91m";
        public static string BrightGreen = "\x1b[92m";
        public static string BrightYellow = "\x1b[93m";
        public static string BrightBlue = "\x1b[94m";
        public static string BrightMagenta = "\x1b[95m";
        public static string BrightCyan = "\x1b[96m";
        public static string BrightWhite = "\x1b[97m";
        public static string Reset = "\x1b[0m";

        public static string Orange = "\x1b[38;5;208m";
        public static string LightGray = "\x1b[38;5;250m";
        public static string DarkGray = "\x1b[38;5;240m";
        public static string LightRed = "\x1b[38;5;217m";
        public static string LightGreen = "\x1b[38;5;121m";
        public static string LightBlue = "\x1b[38;5;159m";
        public static string LightYellow = "\x1b[93m";
        public static string DarkYellow = "\x1b[33m";
        public static string LightPurple = "\x1b[95m";
        public static string DarkPurple = "\x1b[35m";
        public static string LightCyan = "\x1b[96m";
        public static string DarkCyan = "\x1b[36m";
        public static string Pink = "\x1b[38;5;200m";
        public static string Brown = "\x1b[38;5;130m";
        public static string Gold = "\x1b[38;5;172m";
        public static string Silver = "\x1b[38;5;145m";
        public static string Beige = "\x1b[38;5;230m";
        public static string Olive = "\x1b[38;5;64m";
    }
}
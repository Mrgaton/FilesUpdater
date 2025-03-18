
using FilesUpdaterLib;
using System;
using System.Activities.Statements;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace FilesUpdater
{
    internal class Program
    {

        //public static readonly string UserConfigPath = Path.Combine(CurrentPath, "updater.config.ini");

        /* public static readonly UserConfigStruct UserConfig = UserConfigStruct.LoadFrom(Encoding.UTF8.GetString(Properties.Resources.config.Decompress()));

         public static readonly string[] libs = [
             "crc32.net.dll",
             "newtonsoft.json.dll"
         ];*/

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
        [DllImport("wininet.dll")] private static extern bool InternetGetConnectedState(out int Description, int ReservedValue);

        public static bool CheckNet() => InternetGetConnectedState(out int i, 0);
        private static void Main(string[] args)
        {
            IntPtr handle = GetStdHandle(STD_OUTPUT_HANDLE);
            GetConsoleMode(handle, out uint mode);
            SetConsoleMode(handle, mode | ENABLE_VIRTUAL_TERMINAL_PROCESSING);

            if (!CheckNet())
            {
                Console.WriteLine("Waiting internet conection...");

                int time = 2000;

                while (!CheckNet())
                {
                    Thread.Sleep(time);

                    time += 50;
                }

                Console.Clear();
            }

            UserConfigStruct.LoadFrom(Properties.Resources.updater_config); // Replace("UserConfig","config")

            try
            {
                foreach (var proc in Process.GetProcessesByName(UserConfigStruct.ProyectName))
                {
                    proc.Kill();
                }
            }
            catch { }

            FilesChecker.Check();

            string execPath = Path.Combine(UserConfigStruct.InstallPath, UserConfigStruct.ProyectName + ".exe");

            if (!File.Exists(execPath))
            {
                Console.WriteLine($"Fatal error {execPath} does not exist.");
                Thread.Sleep(4000);
                return;
            }

            Console.Clear();

            Console.ResetColor();

            Process.Start(new ProcessStartInfo()
            {
                FileName = execPath,
                Arguments = "",
                UseShellExecute = false,
            });
        }

        public static void CreateSecureCheck(string secureCheckPath)
        {
            if (!File.Exists(secureCheckPath)) File.WriteAllBytes(secureCheckPath, [0]);

            File.SetAttributes(secureCheckPath, FileAttributes.Hidden | FileAttributes.System);
        }

    }
}
using FilesUpdater_Lib;
using System;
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

        public static readonly UserConfigStruct UserConfig = UserConfigStruct.LoadFrom(Encoding.UTF8.GetString(Properties.Resources.config.Decompress()));

        public static readonly string[] libs = [
            "crc32.net.dll",
            "newtonsoft.json.dll"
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

            //if (args.Length == 0 ) args = ["compile"];

            if (args.Length > 0)
            {
                switch (args[0])
                {
                    case "compile":
                        CheckAndDownloadLibs();

                        (new Compiler(UserConfig)).Compile();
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

            if (!Equals(Path.GetFullPath(Utils.CurrentPath), Path.GetFullPath(UserConfig.InstallPath)))
            {
                if (!Directory.Exists(UserConfig.InstallPath)) Directory.CreateDirectory(UserConfig.InstallPath);

                string updaterPath = Path.Combine(UserConfig.InstallPath, UserConfig.ProyectName + ".exe");

                CreateSecureCheck(Path.Combine(UserConfig.InstallPath, UserConfig.ProyectName + ".cck"));

                bool needUpdate = !File.Exists(updaterPath);

                if (!needUpdate)
                {
                    FileVersionInfo fileVersionInfo = FileVersionInfo.GetVersionInfo(updaterPath);

                    Version installedVersion = new Version(fileVersionInfo.FileVersion);

                    Version currentVersion = Utils.CurrentAssembly.GetName().Version;

                    if (installedVersion.CompareTo(currentVersion) <= 0)
                    {
                        needUpdate = true;
                    }
                }

                if (needUpdate)
                {
                    File.Copy(Utils.ExecutablePath, updaterPath, true);
                }

                Process.Start(new ProcessStartInfo()
                {
                    FileName = updaterPath,
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(updaterPath)
                });

                return;
            }

            string secureCheckPath = Path.Combine(Utils.CurrentPath, Utils.CurrentFileName + ".cck");

            bool secureCheck = File.Exists(secureCheckPath);

            bool usedDir = !secureCheck && (Directory.GetFiles(Utils.CurrentPath).Length != 1 || Directory.GetDirectories(Utils.CurrentPath).Length != 0);

            if (!secureCheck && usedDir)
            {
                ConsoleHelper.WriteLine(AnsiColor.LightGray, '[', AnsiColor.Red, "Error", AnsiColor.LightGray, ']', AnsiColor.Yellow, " Installing this game here will delete all files unlinked to game resource files");
                ConsoleHelper.Write(AnsiColor.LightGray, '[', AnsiColor.Red, "Error", AnsiColor.LightGray, ']', AnsiColor.Yellow, " Are you sure to install" + AnsiColor.Red + " \"" + AnsiColor.Cyan + UserConfig.ProyectName + AnsiColor.Red + '\"' + AnsiColor.Yellow + " here" + AnsiColor.Red + '?' + AnsiColor.LightGray + " (yes/no)" + AnsiColor.White + ": " + AnsiColor.DarkGray);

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

            ConsoleHelper.Write(AnsiColor.LightGray, '[', AnsiColor.Silver, "Info", AnsiColor.LightGray, ']', AnsiColor.Orange, " Fetching latest files");

            CheckAndDownloadLibs();

            FilesChecker checker = new FilesChecker(UserConfig);

            checker.Check();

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
                        WorkingDirectory = Utils.CurrentPath
                    });

                    proc.PriorityClass = ProcessPriorityClass.AboveNormal;
                    proc.PriorityBoostEnabled = true;

                    Console.ForegroundColor = ConsoleColor.Yellow;
                    ConsoleHelper.Write(AnsiColor.LightGray, '[', AnsiColor.Silver, "Info", AnsiColor.LightGray, ']', AnsiColor.LightPurple, " Checks done launching entry point");
                }
            }

            //Console.ReadLine();
            Thread.Sleep(UserConfig.CloseTime);
        }

        public static void CreateSecureCheck(string secureCheckPath)
        {
            if (!File.Exists(secureCheckPath)) File.WriteAllBytes(secureCheckPath, [0]);

            File.SetAttributes(secureCheckPath, FileAttributes.Hidden | FileAttributes.System);
        }

        public static void CheckAndDownloadLibs()
        {
            foreach (var lib in libs) CheckAndDownloadLib(lib);
        }

        public static void CheckAndDownloadLib(string libname)
        {
            string path = Path.Combine(Utils.CurrentPath, libname);

            if (!File.Exists(path))
            {
                ServerHelper.DownloadFile(libname, path);
            }
        }
    }
}
using FilesUpdater.Platforms;
using FilesUpdaterLib;
using Global.Properties;
using Microsoft.Win32;
using Photino.NET;
using ShellLink;
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using static AnsiHelper;
using File = System.IO.File;

namespace FilesUpdater
{
    internal static class Program
    {
        private static readonly IPlatformService Platform = PlatformFactory.Current;

        public static bool CheckNet()
        {
            if (!NetworkInterface.GetIsNetworkAvailable())
                return false;

            try
            {
                using var ping = new Ping();
                var reply = ping.Send("1.1.1.1", 1000);
                return reply != null && reply.Status == IPStatus.Success;
            }
            catch
            {
                return false;
            }
        }

        [STAThread]
        public static void Main(string[] args)
        {
            AnsiHelper.InitConsle();

            AppDomain.CurrentDomain.UnhandledException += (s, e) => Console.WriteLine($"[AppDomain Exception] {e.ExceptionObject}");
            TaskScheduler.UnobservedTaskException += (s, e) => Console.WriteLine($"[Task Exception] {e.Exception}");

#if DEBUG
            if (args.Length > 0 && args[0] == "config")
            {
                Console.WriteLine(string.Join("\n", Directory.GetFiles(".")));
                var lib = File.ReadAllBytes("FilesUpdaterLib.dll").Compress();
                File.WriteAllBytes("..\\..\\Resources\\lib", lib);

                var data = Encoding.UTF8.GetBytes(string.Join("\n", File.ReadAllLines("..\\..\\updater.config.ini").Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()))).Compress();
                File.WriteAllBytes("..\\..\\Resources\\config", data);
                return;
            }
#endif

        checkNet:

            Task.Factory.StartNew(async () =>
            {
                try
                {
                    await UserConfigLoader.LoadFrom(Encoding.UTF8.GetString(Resources.updater_config));

                    if (UserConfigLoader.UserConfig == null)
                    {
                        Console.Error.WriteLine("Fatal: Failed to load configuration.");
                        return;
                    }

                    IPlatformService platform = Platform;

                    if (args.Length > 0)
                    {
                        switch (args[0].ToLower())
                        {
                            case "uninstall":
                                var result = MessageBox.Show("Do you want to uninstall this software?", UserConfigLoader.UserConfig.ProyectName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question);

                            retry:
                                try
                                {
                                    if (result == DialogResult.OK)
                                    {
                                        platform.UnregisterApplication(UserConfigLoader.UserConfig.ProyectName);
                                        RemoveRecursive(UserConfigLoader.UserConfig.InstallPath);
                                    }

                                    MessageBox.Show("All files removed successfully, remaining files will be deleted at next reboot.", UserConfigLoader.UserConfig.ProyectName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                                }
                                catch (Exception ex)
                                {
                                    result = MessageBox.Show(ex.ToString(), UserConfigLoader.UserConfig.ProyectName, MessageBoxButtons.RetryCancel, MessageBoxIcon.Error);

                                    if (result == DialogResult.Retry)
                                        goto retry;
                                }

                                return;
                        }
                    }

                    // Delegate .NET Runtime check & installation entirely to platform service
                    if (!string.IsNullOrEmpty(UserConfigLoader.UserConfig.NetRuntime) && !platform.IsRuntimeInstalled(UserConfigLoader.UserConfig.NetRuntime))
                    {
                        await platform.InstallRuntimeAsync(UserConfigLoader.UserConfig.NetRuntime);
                    }

                    try
                    {
                        await FilesChecker.Check(new Progress<(long filesDownloaded, long downloadingIndex, long aproxToDownload, long bytesDownloaded, long bytesToDownload)>(e =>
                        {

                            if (WebUi.Progress == null)
                                return;

                            WebUi.Progress!.Report(new WebUi.ProgressReport()
                            {
                                aproxToDownload = e.aproxToDownload,
                                bytesDownloaded = e.bytesDownloaded,
                                bytesToDownload = e.bytesToDownload,
                                downloadingIndex = e.downloadingIndex,
                                filesDownloaded = e.filesDownloaded
                            });
                        }));
                    }
                    catch (Exception ex)
                    {
                        Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine();
                        Console.WriteLine(ex.ToString());

                        Thread.Sleep(5000);
                    }

                    string updaterFile = Path.Combine(UserConfigLoader.UserConfig.InstallPath, Utils.GetUpdaterFileName());
                  
                    // Self-updating the updater
                    if (UserConfigLoader.UserConfig.UpdaterFile)
                    {
                        if (!File.Exists(updaterFile))
                        {
                            try
                            {
                                File.Copy(Utils.GetExecutablePath(), updaterFile, true);
                            }
                            catch { }
                        }

#if !DEBUG
                        if (File.Exists(updaterFile) && !File.ReadAllBytes(Utils.ExecutablePath).SequenceEqual(File.ReadAllBytes(updaterFile)))
                        {
                            ConsoleHelper.WriteLine(AnsiColors.LightGray + "[" + AnsiColors.Silver + "Info" + AnsiColors.LightGray + "]" + AnsiColors.Pink + " Updating updater");

                            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                            {
                                Process.Start(new ProcessStartInfo
                                {
                                    FileName = "cmd",
                                    Arguments = $"/c taskkill /F /IM \"{Process.GetCurrentProcess().ProcessName}.exe\" & copy /Y \"{updaterFile}\" \"{Utils.ExecutablePath}\" & cls & \"{Utils.ExecutablePath}\"",
                                    UseShellExecute = false
                                });
                            }
                            else
                            {
                                Process.Start(new ProcessStartInfo
                                {
                                    FileName = "/bin/sh",
                                    Arguments = $"-c \"sleep 1 && cp -f \\\"{updaterFile}\\\" \\\"{Utils.ExecutablePath}\\\" && chmod +x \\\"{Utils.ExecutablePath}\\\" && \\\"{Utils.ExecutablePath}\\\"\"",
                                    UseShellExecute = false,
                                    CreateNoWindow = true
                                });
                            }

                            Environment.Exit(0);
                        }
#endif
                    }


                    string execName = platform.GetExecutableName(UserConfigLoader.UserConfig.ProyectName);
                    string execPath = Path.Combine(UserConfigLoader.UserConfig.InstallPath, execName);

                    if (!File.Exists(execPath) && Directory.Exists(UserConfigLoader.UserConfig.InstallPath))
                    {
                        string searchPattern = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "*.exe" : "*";
                        var matches = Directory.GetFiles(UserConfigLoader.UserConfig.InstallPath, searchPattern, SearchOption.AllDirectories);

                        var excludedFiles = UserConfigLoader.UserConfig.ExcludedFiles ?? [];
                        var validMatches = matches.Where(f => excludedFiles.All(sf =>
                            !f.EndsWith(sf, StringComparison.OrdinalIgnoreCase))).ToArray();

                        if (validMatches.Length > 0)
                        {
                            execPath = validMatches
                                .OrderByDescending(f => f.Contains("Shipping", StringComparison.OrdinalIgnoreCase))
                                .ThenBy(f => f.Contains("Launcher", StringComparison.OrdinalIgnoreCase))
                                .First();

                            goto start;
                        }

                        ConsoleHelper.WriteLine(AnsiColors.Red + $"Fatal error: {execPath} does not exist.");
                        Thread.Sleep(5000);
                        return;
                    }


                start:

                    if (UserConfigLoader.UserConfig.Shortcut)
                    {
                        platform.RegisterApplication(UserConfigLoader.UserConfig.ProyectName, execPath, UserConfigLoader.UserConfig.UpdaterFile ? updaterFile : execPath);
                        platform.CreateShortcut(UserConfigLoader.UserConfig.ProyectName, UserConfigLoader.UserConfig.UpdaterFile ? updaterFile : execPath);
                    }

                    if (!File.Exists(execPath))
                    {
                        throw new FileNotFoundException($"Target path to launch was not found: {execPath}");
                    }

                    ConsoleHelper.WriteLine(AnsiColors.Green + $"Launching application: {execPath}");
                    try {
                        Console.Clear();
                        Console.ResetColor();
                    } catch { }

                    try
                    {
                        int cPid = 0;
                        foreach (var proc in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(execPath)))
                        {
                            if (cPid == 0)
                                cPid = Process.GetCurrentProcess().Id;

                            if (proc.Id == cPid)
                                continue;

                            proc.Kill();
                        }
                    }
                    catch { }

                    string launchArgs = UserConfigLoader.UserConfig.UpdaterFile ? execPath + " -updater_check" : null;
                    platform.Launch(execPath, launchArgs, UserConfigLoader.UserConfig.InstallPath);
                    Environment.Exit(0);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex.ToString());
                }
            });

            try
            {
                WebUi.Init();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(AnsiColors.Red + ex.ToString());
                Thread.Sleep(-1);
            }
        }

        private static bool IsDotNetRuntimeInstalled(string version)
        {
            var output = RunCommand("dotnet", "--list-runtimes");

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return !string.IsNullOrEmpty(output) && output.Contains($"Microsoft.NETCore.App {version}") && output.Contains($"Microsoft.WindowsDesktop.App {version}");
            }

            return !string.IsNullOrEmpty(output) && output.Contains($"Microsoft.NETCore.App {version}");
        }

        private static string RunCommand(string command, string args, bool read = true)
        {
            try
            {
                var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = command,
                        Arguments = args,
                        Verb = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "runas" : null,
                        RedirectStandardOutput = read,
                        UseShellExecute = false,
                        CreateNoWindow = false
                    }
                };

                process.Start();
                process.OutputDataReceived += (object sender, DataReceivedEventArgs e) => Console.WriteLine(e.Data);
                process.WaitForExit();

                return process.StandardOutput.ReadToEnd();
            }
            catch
            {
                return null;
            }
        }

        private static void RemoveRecursive(string path)
        {
            if (!Directory.Exists(path)) return;

            foreach (var dir in Directory.GetDirectories(path))
                RemoveRecursive(dir);

            bool error = false;

            foreach (var file in Directory.GetFiles(path))
            {
                try
                {
                    File.Delete(file);
                }
                catch
                {
                    Platform.RemoveOnReboot(file);
                    error = true;
                }
            }

            if (!error)
            {
                try
                {
                    Directory.Delete(path, true);
                }
                catch
                {
                    Platform.RemoveOnReboot(path);
                }
            }
            else
            {
                Platform.RemoveOnReboot(path);
            }
        }
    }
}

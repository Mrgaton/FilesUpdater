using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static AnsiHelper;

namespace FilesUpdater_Lib
{
    public static class FilesChecker
    {
        private static string LocalConfigFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FilesUpdaterData");
        private static string LocalConfigPath { get => Path.Combine(LocalConfigFolder, RemoveInvalidChars(UserConfigStruct.ProyectName) + ".snapshot"); }

        public static string RemoveInvalidChars(string filename)
        {
            return string.Concat(filename.Split(Path.GetInvalidFileNameChars()));
        }

        private static int RetryTime = 4;

        //private static Random rand = new Random();

        public static void Check()
        {
            if (!UserConfigStruct.Loaded) Utils.ThrowNullConfig();

            if (!Directory.Exists(LocalConfigFolder)) Directory.CreateDirectory(LocalConfigFolder);
            if (!Directory.Exists(UserConfigStruct.InstallPath)) Directory.CreateDirectory(UserConfigStruct.InstallPath);

            //string updaterPath = Path.Combine(UserConfigStruct.InstallPath, UserConfigStruct.UpdaterFile);

            //ConfigStructure config = JsonConvert.DeserializeObject<ConfigStructure>(File.ReadAllText(Path.Combine(UserConfig.InstallPath, Helper.OutputFolder, Helper.ConfigFileName)));
            ConsoleHelper.WriteLine(AnsiColors.LightGray, '[', AnsiColors.Silver, "Info", AnsiColors.LightGray, ']', AnsiColors.Cyan, " Fetching");

            ConfigStructure config = ServerHelper.FetchConfig();

            Console.SetCursorPosition(0, Console.CursorTop);
            ConsoleHelper.WriteLine(AnsiColors.LightGray, '[', AnsiColors.Silver, "Info", AnsiColors.LightGray, ']', AnsiColors.Orange, " Starting checks\t\n");

            LocalConfigStructure localConfig;

            try
            {
                localConfig = File.Exists(LocalConfigPath) ? Utils.DeserealizeJson<LocalConfigStructure>(File.ReadAllBytes(LocalConfigPath)) : new LocalConfigStructure();
            }
            catch
            {
                if (File.Exists(LocalConfigPath)) File.Delete(LocalConfigPath);

                localConfig = new LocalConfigStructure();
            }

            if (localConfig.Files == null) localConfig.Files = [];

            if (Utils.RemoveUnmatchingFiles(config.Files.Select(kvp => kvp.Key).ToArray(), UserConfigStruct.InstallPath) > 0)
            {
                Utils.GetDirFiles();
            }

            var filesToFix = GetFilesToFix(config, localConfig);

            int fileCount = filesToFix.Length;

            int index = 0;

            Parallel.ForEach(filesToFix, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, file =>
            {
                index++;

            retry:

                try
                {
                    string filePath = Path.Combine(UserConfigStruct.InstallPath, file.Key);

                    FileInfo info = File.Exists(filePath) ? new FileInfo(filePath) : null;

                    ConsoleHelper.WriteLine(AnsiColors.Yellow, "Fixing ",
                        AnsiColors.LightGray, '[',
                        AnsiColors.BrightGreen, Math.Round((index / (double)fileCount) * 100, 1).ToString("0.0"), '%',
                        AnsiColors.LightGray, "] ",
                        AnsiColors.Silver, file.Key);

                    ServerHelper.DownloadFile(file.Key, filePath, file.Value.Size);


                    if (info == null)
                    {
                        info = new FileInfo(filePath);
                    }
                    else
                    {
                        info.Refresh();
                    }

                    FileStruct remoteData = config.Files[file.Key];
                    FileStruct localData = new FileStruct()
                    {
                        LastModified = info.LastWriteTime.Ticks,
                        Size = info.Length,
                        Hash = remoteData.Hash
                    };

                    localConfig.Files[file.Key] = localData;
                }
                catch (AggregateException ex)
                {
                    Exception innerEx = ex.InnerException;

                    while (innerEx != null)
                    {
                        Console.WriteLine(AnsiColors.Red + $"Inner exception: {innerEx.Message}");
                        innerEx = innerEx.InnerException;
                    }

                    Console.ForegroundColor = ConsoleColor.DarkCyan;
                    Thread.Sleep(RetryTime * 1000);
                }
                catch (Exception ex)
                {
                    Console.WriteLine(AnsiColors.Red + "\nSomething went wrong retrying in " + (RetryTime++) + " seconds");
                    Console.WriteLine(ex.ToString());
                    Console.ForegroundColor = ConsoleColor.DarkCyan;
                    Thread.Sleep(RetryTime * 1000);

                    goto retry;
                }
            });

            if (index > 0)
            {
                Console.WriteLine();
            }

            File.WriteAllBytes(LocalConfigPath, Utils.SerealizeJson(localConfig));
        }

        public static KeyValuePair<string, FileStruct>[] GetFilesToFix(ConfigStructure serverConfig, LocalConfigStructure localConfig)
        {
            List<KeyValuePair<string, FileStruct>> filesToFix = [];

            bool checkedFiles = false;

#if DEBUG
            Console.WriteLine(JsonConvert.SerializeObject(serverConfig));
#endif

            Parallel.ForEach(serverConfig.Files.OrderByDescending(c => c.Value.Size), new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Math.Min(Environment.ProcessorCount, 8)) }, keyPair =>
            {
                string file = keyPair.Key;

                string filePath = Path.Combine(UserConfigStruct.InstallPath, file);
                bool fileExist = File.Exists(filePath);

                FileInfo? info = fileExist ? new FileInfo(filePath) : null;

                FileStruct remoteData = serverConfig.Files[file];
                FileStruct localData = null;

                bool localExist = localConfig.Files.TryGetValue(file, out localData);

                if (!localExist) localData = new FileStruct();

                bool modifiedSure = !localExist || info == null || remoteData.Hash != localData.Hash || info.Length != remoteData.Size;

                if (modifiedSure || info.LastWriteTime.Ticks != localData.LastModified)
                {
                    if (fileExist)
                    {
                        checkedFiles = true;

                        ConsoleHelper.WriteLine(AnsiColors.LightBlue, "Checking ", AnsiColors.LightGray, file);

                        uint hash = Hasher.Hash(filePath);

                        if (hash == remoteData.Hash)
                        {
                            localData.LastModified = info.LastWriteTime.Ticks;
                            localData.Size = info.Length;
                            localData.Hash = remoteData.Hash;
                            localConfig.Files[file] = localData;
                            return;
                        }
                    }

                    filesToFix.Add(keyPair);
                }
            });

            if (checkedFiles) Console.WriteLine();

            return filesToFix.ToArray();
        }
    }
}
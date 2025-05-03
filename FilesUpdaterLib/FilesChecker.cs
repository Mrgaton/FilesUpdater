using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static AnsiHelper;

namespace FilesUpdaterLib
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
            //if (!UserConfigStruct.Loaded) Utils.ThrowNullConfig();

            if (!Directory.Exists(LocalConfigFolder)) Directory.CreateDirectory(LocalConfigFolder);
            if (!Directory.Exists(UserConfigStruct.InstallPath))
                Directory.CreateDirectory(UserConfigStruct.InstallPath);

            //string updaterPath = Path.Combine(UserConfigStruct.InstallPath, UserConfigStruct.UpdaterFile);

            //ConfigStructure config = JsonConvert.DeserializeObject<ConfigStructure>(File.ReadAllText(Path.Combine(UserConfig.InstallPath, Helper.OutputFolder, Helper.ConfigFileName)));
            ConsoleHelper.WriteLine(AnsiColors.LightGray, '[', AnsiColors.Silver, "Info", AnsiColors.LightGray, ']', AnsiColors.Cyan, " Fetching");

            ConfigStructure config = ServerHelper.FetchConfig();

            Console.SetCursorPosition(0, Console.CursorTop);
            ConsoleHelper.WriteLine(AnsiColors.LightGray, '[', AnsiColors.Silver, "Info", AnsiColors.LightGray, ']', AnsiColors.Orange, " Starting checks\t\n");

            ConfigStructure localConfig = new ConfigStructure();

            bool configExist = File.Exists(LocalConfigPath);

            try
            {
                if (configExist)
                {
                    using (FileStream fs = File.Open(LocalConfigPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        localConfig = Utils.Deserialize(fs);
                    }
                }
            }
            catch
            {
                if (File.Exists(LocalConfigPath)) File.Delete(LocalConfigPath);
            }

            if (localConfig.Files == null) localConfig.Files = [];

            if (Utils.RemoveUnmatchingFiles(config.Files.Select(kvp => kvp.Key), UserConfigStruct.InstallPath) > 0)
            {
                Utils.GetDirFiles();
            }

            var filesToFix = GetFilesToFix(config, localConfig);

            int fileCount = filesToFix.Length;

#if DEBUG
            int threads = 1;
#else
            int threads = Math.Min(Environment.ProcessorCount * 2, 32 * 2);
#endif

            if (filesToFix.Length > 0)
            {
                int index = 0;

                Parallel.ForEach(Utils.InterleaveDictionary(filesToFix, Math.Max(filesToFix.Length / Environment.ProcessorCount, 4)), new ParallelOptions { MaxDegreeOfParallelism = threads }, file =>
                {
                    string filePath = Path.Combine(UserConfigStruct.InstallPath, file.Key);

                retry:

                    try
                    {
                        FileStruct remoteFile = config.Files[file.Key];

                        FileInfo info = new FileInfo(filePath);

                        if (!info.Exists || file.Value.Hash != remoteFile.Hash)
                        {
                            index++;

                            ConsoleHelper.WriteLine(AnsiColors.Yellow, "Fixing ",
                                AnsiColors.LightGray, '[',
                                AnsiColors.BrightGreen, Math.Round((index / (double)fileCount) * 100, 1).ToString("0.0"), '%',
                                AnsiColors.LightGray, "] ",
                                AnsiColors.Silver, file.Key);

                            ServerHelper.DownloadFile(file.Key, filePath, file.Value, config.ChunkSize);
                        }

                        info.Refresh();

                        FileStruct localData = new FileStruct()
                        {
                            LastModified = info.LastWriteTimeUtc.Ticks,
                            Size = info.Length,
                            Hash = remoteFile.Hash
                        };

                        localConfig.Files[file.Key] = localData;
                    }
                    catch (Exception ex)
                    {
                        index--;

                        if (ex is AggregateException)
                        {
                            Exception innerEx = ex.InnerException;

                            while (innerEx != null)
                            {
                                Console.WriteLine(AnsiColors.Red + $"Inner exception: {innerEx.Message}");
                                innerEx = innerEx.InnerException;
                            }
                        }
                        else
                        {
                            Console.WriteLine(AnsiColors.Red + "\nSomething went wrong retrying in " + (RetryTime++) + " seconds");
                            Console.WriteLine(ex.ToString());
                        }

                        Console.ForegroundColor = ConsoleColor.DarkCyan;
                        Thread.Sleep(RetryTime * 1000);

                        goto retry;
                    }
                });

                if (index > 0)
                {
                    Console.WriteLine();
                }
            }

            if (!configExist || filesToFix.Length > 0)
            {
                using (FileStream fs = File.Open(LocalConfigPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite))
                {
                    fs.SetLength(0);

                    Utils.Serialize(fs, localConfig);
                }
            }
        }

        public static KeyValuePair<string, FileStruct>[] GetFilesToFix(ConfigStructure serverConfig, ConfigStructure localConfig)
        {
            ConcurrentBag<KeyValuePair<string, FileStruct>> filesToFix = [];

            bool checkedFiles = false;

#if DEBUG
            //Console.WriteLine(JsonConvert.SerializeObject(serverConfig));
#endif

            Parallel.ForEach(serverConfig.Files, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 16)}, keyPair =>
            {
                string file = keyPair.Key;

                string filePath = Path.Combine(UserConfigStruct.InstallPath, file);

                FileInfo info = new FileInfo(filePath);

                FileStruct remoteData = serverConfig.Files[file];
                FileStruct localData = null;

                bool lcExist = localConfig.Files.TryGetValue(file, out localData);

                if (!lcExist) localData = new FileStruct();

                bool modifiedSure = !lcExist || !info.Exists || remoteData.Hash != localData.Hash || info.Length != remoteData.Size;

                if (modifiedSure || info.LastWriteTimeUtc.Ticks != localData.LastModified)
                {
                    if (info.Exists)
                    {
                        checkedFiles = true;

                        ConsoleHelper.WriteLine(AnsiColors.LightBlue, "Checking ", AnsiColors.LightGray, file);

                        uint hash = Hasher.Hash(filePath);

                        if (hash == remoteData.Hash)
                        {
                            keyPair.Value.LastModified = info.LastWriteTimeUtc.Ticks;
                            keyPair.Value.Size = info.Length;
                            keyPair.Value.Hash = hash;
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
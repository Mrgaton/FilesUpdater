using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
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

        private static ConfigStructure LocalConfig = new ConfigStructure();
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
            ConsoleHelper.WriteLine(AnsiColors.LightGray + '[' + AnsiColors.Silver + "Info" + AnsiColors.LightGray + ']' + AnsiColors.Cyan + " Fetching");


            ConfigStructure config = ServerHelper.FetchConfig();

            Console.SetCursorPosition(0, Console.CursorTop);
            ConsoleHelper.WriteLine(AnsiColors.LightGray+ '['+ AnsiColors.Silver+ "Info"+ AnsiColors.LightGray+ ']'+ AnsiColors.Orange+ " Starting checks\t\n");



            bool configExist = File.Exists(LocalConfigPath);

            try
            {
                if (configExist)
                {
                    using (FileStream fs = File.Open(LocalConfigPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        LocalConfig = Utils.Deserialize(fs);
                    }
                }
            }
            catch
            {
                if (configExist) 
                    File.Delete(LocalConfigPath);
            }

            if (LocalConfig.Files == null) 
                LocalConfig.Files = [];

            if (Utils.RemoveUnmatchingFiles(config.Files.Select(kvp => kvp.Key), UserConfigStruct.InstallPath) > 0)
            {
                Utils.GetDirFiles();
            }


         

            var filesToFix = GetFilesToFix(config);

            int fileCount = filesToFix.Length;

#if DEBUG
            int threads = 1;
#else
            int threads = Math.Min(1 + (Environment.ProcessorCount * 2), (32 * 2) + 4);
#endif

            if (fileCount > 0)
            {
                int index = 0;

                var ftf = filesToFix.OrderByDescending(f => f.Value.Size).ToArray(); 

                //Parallel.ForEach(Utils.InterleaveDictionary(filesToFix, Math.Max(filesToFix.Length / Environment.ProcessorCount, 4)), new ParallelOptions { MaxDegreeOfParallelism = threads }, file =>
                Parallel.ForEach(ftf, new ParallelOptions { MaxDegreeOfParallelism = threads }, file =>
                {
                    string filePath = Path.Combine(UserConfigStruct.InstallPath, file.Key);

                    if (string.Equals(file.Key, UserConfigStruct.UpdaterFile, StringComparison.OrdinalIgnoreCase) && string.Equals(filePath, Utils.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                    {
                        string tempPath = Path.GetTempFileName();
                        File.Move(Utils.ExecutablePath, tempPath, true);
                        Utils.RemoveOnBoot(tempPath);
                    }

                retry:

                    try
                    {
                        FileStruct remoteFile = config.Files[file.Key];
                        FileInfo info = new FileInfo(filePath);

                        index++;

                        ConsoleHelper.WriteLine(AnsiColors.Yellow+ "Fixing "+
                            AnsiColors.LightGray+ '['+
                            AnsiColors.BrightGreen+ Math.Round((index / (double)fileCount) * 100, 1).ToString("0.0")+ '%'+
                            AnsiColors.LightGray+ "] "+
                            AnsiColors.Silver+ file.Key);

                        ServerHelper.DownloadFile(file.Key, filePath, file.Value, config.ChunkSize);

                        info.Refresh();

                        FileStruct localData = new()
                        {
                            LastModified = info.LastWriteTimeUtc.Ticks,
                            Size = info.Length,
                            Hash = remoteFile.Hash
                        };

                        LocalConfig.Files[file.Key] = localData;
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

                    Utils.Serialize(fs, LocalConfig);
                }
            }
        }

        /*public static KeyValuePair<string, FileStruct>[] GetFilesToFix(ConfigStructure serverConfig)
        {
            // Copy to array so we only enumerate once
            var allFiles = serverConfig.Files.ToArray();

            bool anyChecked = false;

            // Process in parallel via PLINQ
            var toFix = allFiles
                .AsParallel()
                .WithDegreeOfParallelism(Math.Min(Environment.ProcessorCount, 16))
                .SelectMany(kvp =>
                {
                    var list = new List<KeyValuePair<string, FileStruct>>();

                    string fileKey = kvp.Key;
                    string fullPath = Path.Combine(UserConfigStruct.InstallPath, fileKey);

                    var info = new FileInfo(fullPath);

                    serverConfig.Files.TryGetValue(fileKey, out var remoteData);
                    LocalConfig.Files.TryGetValue(fileKey, out var localData);
                    localData ??= new FileStruct();

                    bool needsHashCheck =
                        !info.Exists ||
                        remoteData.Hash != localData.Hash ||
                        info.Length != remoteData.Size ||
                        info.LastWriteTimeUtc.Ticks != localData.LastModified;

                    if (needsHashCheck)
                    {
                        anyChecked = true;

                        ConsoleHelper.WriteLine(AnsiColors.LightBlue, "Checking ", AnsiColors.LightGray, fileKey);

                        if (info.Exists)
                        {
                            uint hash = Hasher.Hash(fullPath);

                            if (hash == remoteData.Hash)
                            {
                                // If size mismatch, truncate or pad locally
                                if (info.Length != remoteData.Size)
                                {
                                    if (info.Length > remoteData.Size)
                                        File.Delete(fullPath);
                                    else
                                        using (var fs = File.OpenWrite(fullPath))
                                            fs.SetLength(remoteData.Size);

                                    info.Refresh();
                                }

                                // Update local record
                                var updated = new FileStruct
                                {
                                    Hash = hash,
                                    Size = info.Length,
                                    LastModified = info.LastWriteTimeUtc.Ticks
                                };

                                LocalConfig.Files[fileKey] = updated;

                                return list; // this file is up-to-date now
                            }
                        }

                        // If we get here, file really needs fixing
                        list.Add(kvp);
                    }

                    return list;
                })
                .ToArray();

            if (anyChecked)
                Console.WriteLine();

            return toFix;
        }*/


        public static KeyValuePair<string, FileStruct>[] GetFilesToFix(ConfigStructure serverConfig)
        {
            ConcurrentBag<KeyValuePair<string, FileStruct>> filesToFix = [];

            bool checkedFiles = false;

#if DEBUG
            //Console.WriteLine(JsonConvert.SerializeObject(serverConfig));
#endif

            var files = serverConfig.Files.ToArray();

            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 16) }, keyPair =>
            {
                string file = keyPair.Key;

                string filePath = Path.Combine(UserConfigStruct.InstallPath, file);

                FileInfo info = new FileInfo(filePath);

                FileStruct remoteData = serverConfig.Files[file];
                FileStruct localData = null;

                bool lcExist = LocalConfig.Files.TryGetValue(file, out localData);

                if (!lcExist) 
                     localData = new FileStruct();

                bool modifiedSure = !lcExist || !info.Exists || remoteData.Hash != localData.Hash || info.Length != remoteData.Size;

                if (modifiedSure || info.LastWriteTimeUtc.Ticks != localData.LastModified)
                {
                    if (info.Exists)
                    {
                        checkedFiles = true;

                        ConsoleHelper.WriteLine(AnsiColors.LightBlue + "Checking " + AnsiColors.LightGray + file);

                        uint hash = Hasher.Hash(filePath);

                        if (hash == remoteData.Hash)
                        {
                            if (info.Length != remoteData.Size)
                            {
                                if (info.Length > remoteData.Size)
                                {
                                    File.Delete(filePath);
                                }
                                else
                                {
                                    using (FileStream fs = File.OpenWrite(filePath))
                                    {
                                        fs.SetLength(remoteData.Size);
                                    }

                                    info.Refresh();
                                }
                            }

                            keyPair.Value.LastModified = info.LastWriteTimeUtc.Ticks;
                            keyPair.Value.Size = info.Length;
                            keyPair.Value.Hash = hash;

                            LocalConfig.Files[keyPair.Key] = keyPair.Value;
                            return;
                        }
                        //else throw new InvalidDataException("WTF downloaded data doesnt match expected one in " + file);
                    }

                    filesToFix.Add(keyPair);
                }
            });

            if (checkedFiles) 
                Console.WriteLine();

            return filesToFix.ToArray();
        }
    }
}
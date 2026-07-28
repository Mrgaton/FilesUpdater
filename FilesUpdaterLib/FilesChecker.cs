using FilesUpdaterLib.Helper;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Threading;
using System.Threading.Tasks;
using static AnsiHelper;

namespace FilesUpdaterLib
{
    public static class FilesChecker
    {
        private static string LocalConfigFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FilesUpdaterData");
        private static string LocalConfigPath { get => Path.Combine(LocalConfigFolder, RemoveInvalidChars(UserConfigLoader.UserConfig.ProyectName) + ".snapshot"); }

        private static ConfigStructure LocalConfig = new ConfigStructure();
        public static string RemoveInvalidChars(string filename)
        {
            return string.Concat(filename.Split(Path.GetInvalidFileNameChars()));
        }


        
        //private static Random rand = new Random();
        private static long lastTitleUpdate = 0;
        private static void UpdateTitle(long downloaded = 0, long total = 0, bool force = false)
        {
            try
            {
                long now = Environment.TickCount64;

                if (!force && now - lastTitleUpdate < 200)
                    return;

                lastTitleUpdate = now;

                if (total > 0)
                {
                    Console.Title = UserConfigLoader.UserConfig.ProyectName + "Updater downloaded " + Utils.ByteSizeToString(downloaded) + " / " + Utils.ByteSizeToString(total);
                }
                else
                {
                    Console.Title = UserConfigLoader.UserConfig.ProyectName + "Updater starting";
                }
            }
            catch { }
        }

        private static long TotalToDownload = 0;
        private static long Downloaded = 0;

        private static long AproxFileCount = 0;
        private static int DownloadingIndex = 0;
        private static int DownloadedIndex = 0;

        private static int ConfigDirty = 0;
        public static async Task Check(IProgress<(long filesDownloaded, long downloadingIndex, long aproxToDownload, long bytesDownloaded, long bytesToDownload)> externalProgress)
        {
            //if (!UserConfigLoader.UserConfig.Loaded) Utils.ThrowNullConfig();

            UpdateTitle(0, 0, true);

            if (!Directory.Exists(LocalConfigFolder))
                Directory.CreateDirectory(LocalConfigFolder);

            if (!Directory.Exists(UserConfigLoader.UserConfig.InstallPath))
                Directory.CreateDirectory(UserConfigLoader.UserConfig.InstallPath);

           //string updaterPath = Path.Combine(UserConfigLoader.UserConfig.InstallPath, UserConfigLoader.UserConfig.UpdaterFile);

            //ConfigStructure config = JsonConvert.DeserializeObject<ConfigStructure>(File.ReadAllText(Path.Combine(UserConfig.InstallPath, Helper.OutputFolder, Helper.ConfigFileName)));
            ConsoleHelper.WriteLine(AnsiColors.LightGray + '[' + AnsiColors.Silver + "Info" + AnsiColors.LightGray + ']' + AnsiColors.Cyan + " Fetching");


            var config = await ServerHelper.FetchConfig();

            Utils.ChunkSize = config.ChunkSize;

            try { Console.SetCursorPosition(0, Console.CursorTop); } catch { }
            ConsoleHelper.WriteLine(AnsiColors.LightGray + '[' + AnsiColors.Silver + "Info" + AnsiColors.LightGray + ']' + AnsiColors.Orange + " Starting checks\n");

            bool configExist = File.Exists(LocalConfigPath);

            try
            {
                if (configExist)
                {
                    using (FileStream fs = File.Open(LocalConfigPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        LocalConfig = Utils.Deserialize(fs);

                        configExist = LocalConfig.Files.Count > 0;
                    }
                }
            }
            catch
            {
                if (configExist)
                    File.Delete(LocalConfigPath);

                configExist = false;
            }

            if (LocalConfig.Files == null)
                LocalConfig.Files = new ConcurrentDictionary<string, FileStruct>();

            Utils.RemoveUnmatchingFiles(UserConfigLoader.UserConfig.InstallPath, new(config.Files.Select(kvp => kvp.Key), StringComparer.OrdinalIgnoreCase));
            Utils.DeleteEmptyDirectories(UserConfigLoader.UserConfig.InstallPath);

            /*if (Utils.RemoveUnmatchingFiles(config.Files.Select(kvp => kvp.Key), UserConfigLoader.UserConfig.InstallPath) > 0)
            {
                Utils.GetDirFiles();
            }*/

            Stopwatch sw = new Stopwatch();


#if DEBUG
            int threads = 1;
#else
            int threads = Math.Max(Environment.ProcessorCount * 2, 8);
#endif

            UpdateTitle(Downloaded, TotalToDownload, true);

            TotalToDownload = config.Files.Values.Sum(f => f.Size);

            AproxFileCount = config.Files.Count;

            long netBytesRequired = 0;
            foreach (var keyPair in config.Files)
            {
                string filePath = Path.Combine(UserConfigLoader.UserConfig.InstallPath, keyPair.Key);
                FileInfo fi = new FileInfo(filePath);
                if (!fi.Exists)
                {
                    netBytesRequired += keyPair.Value.Size;
                }
                else if (fi.Length < keyPair.Value.Size)
                {
                    netBytesRequired += (keyPair.Value.Size - fi.Length);
                }
            }

            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(UserConfigLoader.UserConfig.InstallPath));
                if (!string.IsNullOrEmpty(root))
                {
                    DriveInfo drive = new DriveInfo(root);
                    if (drive.AvailableFreeSpace < netBytesRequired)
                    {
                        throw new IOException($"Espacio insuficiente en disco. Se requieren {Utils.ByteSizeToString(netBytesRequired)} adicionales, pero solo hay {Utils.ByteSizeToString(drive.AvailableFreeSpace)} libres en el disco.");
                    }
                }
            }
            catch (ArgumentException) { }

            using var autoSaveCts = new CancellationTokenSource();
            Task autoSaveTask = AutoSaveLoopAsync(autoSaveCts.Token);

            KeyValuePair<string, FileStruct>[] filesArray = config.Files.ToArray();
            Array.Sort(filesArray, (a, b) => b.Value.Size.CompareTo(a.Value.Size));

            await Parallel.ForEachAsync(filesArray, new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = CancellationToken.None }, async (keyPair, ct) =>
            {
                string file = keyPair.Key;
                string filePath = Path.Combine(UserConfigLoader.UserConfig.InstallPath, file);

                FileInfo info = new FileInfo(filePath);

                FileStruct remoteData = keyPair.Value;
                FileStruct localData = null;

                bool lcExist = LocalConfig.Files.TryGetValue(file, out localData);

                if (!lcExist)
                    localData = new FileStruct();

                bool fileExists = info.Exists;
                
                bool needsCheck = !lcExist || !fileExists || remoteData.Hash != localData.Hash || info.Length != remoteData.Size || info.LastWriteTimeUtc.Ticks != localData.LastModified;
                
                if (!needsCheck)
                {
                    Interlocked.Decrement(ref AproxFileCount);
                    Interlocked.Add(ref TotalToDownload, -remoteData.Size);

                    externalProgress.Report((DownloadedIndex, DownloadingIndex, AproxFileCount, Downloaded, TotalToDownload));
                    return; 
                }

                if (fileExists && needsCheck)
                {
                    ConsoleHelper.WriteLine(AnsiColors.LightBlue + "Checking " + AnsiColors.LightGray + file);

                    if (info.Exists && info.Length == remoteData.Size)
                    {
                        ulong hash = XXH3Hasher.Hash(filePath, remoteData.Size);

                        if (hash == remoteData.Hash)
                        {
                            keyPair.Value.LastModified = info.LastWriteTimeUtc.Ticks;
                            keyPair.Value.Size = info.Length;
                            keyPair.Value.Hash = hash;

                            LocalConfig.Files[keyPair.Key] = keyPair.Value;
                            Interlocked.Decrement(ref AproxFileCount);
                            Interlocked.Exchange(ref ConfigDirty, 1);
                            Interlocked.Add(ref TotalToDownload, -remoteData.Size);
                            return;
                        }
                    }


                    //else throw new InvalidDataException("WTF downloaded data doesnt match expected one in " + file);
                }

                //Interlocked.Add(ref TotalToDownload, remoteData.Size);

                bool isUpdaterFile = string.Equals(file, Utils.GetUpdaterFileName(), StringComparison.OrdinalIgnoreCase);

                bool updaterOnInstallPath = isUpdaterFile && string.Equals(Path.GetFullPath(filePath), Path.GetFullPath(Utils.ExecutablePath), StringComparison.OrdinalIgnoreCase);

                if (isUpdaterFile)
                {
                    if (updaterOnInstallPath)
                    {
                        string tempPath = Path.GetTempFileName();
                        File.Move(Utils.ExecutablePath, tempPath, true);
                        Utils.RemoveOnBoot(tempPath);
                    }
                }

                int retryTimeSeconds = 4;

            retry:

                long tryDownload = 0;

                try
                {
                    Progress<long> progress = new Progress<long>((long downloadedDelta) => {
                        Interlocked.Add(ref Downloaded, downloadedDelta);
                        tryDownload += downloadedDelta;

                        UpdateTitle(Downloaded, TotalToDownload);

                        externalProgress.Report((DownloadedIndex, DownloadingIndex, AproxFileCount, Downloaded, TotalToDownload));
                    });

                    string filePercent = Math.Round(AproxFileCount > 0 ? (DownloadingIndex / (double)AproxFileCount) * 100 : 100, 1).ToString("0.0");

                    Interlocked.Increment(ref DownloadingIndex);

                    ConsoleHelper.WriteLine(AnsiColors.Yellow + "Fixing " +
                        AnsiColors.LightGray + '[' +
                        AnsiColors.BrightYellow + filePercent + '%' +
                        AnsiColors.LightGray + "] " +
                        AnsiColors.Silver + file);

                    externalProgress.Report((DownloadedIndex, DownloadingIndex, AproxFileCount, Downloaded, TotalToDownload));

                    if (info.Exists && info.Length > remoteData.Size)
                    {
                        using (FileStream fs = File.Open(filePath, FileMode.Open, FileAccess.Write))
                        {
                            fs.SetLength(remoteData.Size);
                        }
                    }

                    if (remoteData.Size > config.ChunkSize)
                    {
                        await ServerHelper.DownloadFileAsync(file, filePath, remoteData, config.ChunkSize, progress, ct);
                    }
                    else
                    {
                        await ServerHelper.DownloadFileAsync(file, filePath, remoteData, config.ChunkSize, progress, ct);
                    }

                    UpdateTitle(Downloaded, TotalToDownload);


                    if (isUpdaterFile)
                    {
                        if (!updaterOnInstallPath)
                         {
                            string tempPath = Path.GetTempFileName();
                            string currentPath = Utils.ExecutablePath;

                            try
                            {
                                File.Move(currentPath, tempPath, true);
                                File.Copy(filePath, currentPath);
                                Utils.RemoveOnBoot(tempPath);
                            }
                            catch
                            {
                                try
                                {
                                    if (!File.Exists(currentPath) && File.Exists(tempPath))
                                    {
                                        File.Move(tempPath, currentPath);
                                    }
                                }
                                catch
                                {
                                    throw new Exception("Fatal error updating the updater.");
                                }
                            }
                        }
                    }

                    info.Refresh();

                    localData = new()
                    {
                        LastModified = info.LastWriteTimeUtc.Ticks,
                        Size = info.Length,
                        Hash = remoteData.Hash
                    };

                    LocalConfig.Files[file] = localData;
                    Interlocked.Exchange(ref ConfigDirty, 1);
                    Interlocked.Increment(ref DownloadedIndex);

                    externalProgress.Report((DownloadedIndex, DownloadingIndex, AproxFileCount, Downloaded, TotalToDownload));

                    ConsoleHelper.WriteLine(AnsiColors.Green + "Fixed " +
                        AnsiColors.LightGray + '[' +
                        AnsiColors.BrightGreen + Math.Round(AproxFileCount > 0 ? (Downloaded / (double)TotalToDownload) * 100 : 100, 1).ToString("0.0") + '%' +
                        AnsiColors.LightGray + "] " +
                        AnsiColors.Silver + file);
                }
                catch (Exception ex)
                {
                    Interlocked.Add(ref Downloaded, tryDownload * -1);
                    Interlocked.Decrement(ref DownloadingIndex);

                    Console.WriteLine(AnsiColors.Red + "\nSomething went wrong retrying in " + (retryTimeSeconds++) + " seconds:");

                    if (ex is AggregateException)
                    {
                        Exception innerEx = ex.InnerException;

                        while (innerEx != null)
                        {
                            Console.WriteLine(AnsiColors.Red + $"\n\nInner exception:\n" + innerEx.ToString());

                            innerEx = innerEx.InnerException;
                        }
                    }
                    else
                    {
                        Console.WriteLine(ex.ToString());
                    }

                    await Task.Delay(retryTimeSeconds * 1000);
                    goto retry;
                }
            });

            autoSaveCts.Cancel();
            await autoSaveTask;

            if (DownloadingIndex > 0)
            {
                Console.WriteLine();
            }

            if (!configExist || TotalToDownload > 0)
            {
                SaveConfigSnapshot();
            }
        }
        private static void SaveConfigSnapshot()
        {
            try
            {       
                using (FileStream fs = File.Open(LocalConfigPath + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    Utils.Serialize(fs, LocalConfig);
                }

                File.Move(LocalConfigPath + ".tmp", LocalConfigPath, overwrite: true);
            }
            catch { }
        }

        private static async Task AutoSaveLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(10 * 1000, ct);
                }
                catch (TaskCanceledException) { break; }

                if (Interlocked.Exchange(ref ConfigDirty, 0) == 1)
                {
                    SaveConfigSnapshot();
                }
            }
        }

    }
}
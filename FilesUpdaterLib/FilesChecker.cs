#nullable enable
using FilesUpdaterLib.Helper;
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
        private static readonly string LocalConfigFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FilesUpdaterData");
        private static string LocalConfigPath => Path.Combine(LocalConfigFolder, RemoveInvalidChars(UserConfigLoader.UserConfig.ProyectName) + ".snapshot");

        private static ConfigStructure LocalConfig = new ConfigStructure();
        private static readonly object SnapshotLock = new object();
        private static int ConfigDirty = 0;

        private static long TotalToDownload = 0;
        private static long Downloaded = 0;
        private static long AproxFileCount = 0;
        private static int DownloadingIndex = 0;
        private static int DownloadedIndex = 0;
        private static long _lastTitleUpdate = 0;

        public static string RemoveInvalidChars(string filename)
        {
            return string.Concat(filename.Split(Path.GetInvalidFileNameChars()));
        }

        private static void UpdateTitle(long downloaded = 0, long total = 0, bool force = false)
        {
            try
            {
                long now = Environment.TickCount64;
                if (!force && now - _lastTitleUpdate < 200)
                    return;

                _lastTitleUpdate = now;

                if (total > 0)
                {
                    Console.Title = $"{UserConfigLoader.UserConfig.ProyectName}Updater downloaded {Utils.ByteSizeToString(downloaded)} / {Utils.ByteSizeToString(total)}";
                }
                else
                {
                    Console.Title = $"{UserConfigLoader.UserConfig.ProyectName}Updater starting";
                }
            }
            catch { }
        }

        public static async Task Check(IProgress<(long filesDownloaded, long downloadingIndex, long aproxToDownload, long bytesDownloaded, long bytesToDownload)>? externalProgress)
        {
            UpdateTitle(0, 0, true);

            if (!Directory.Exists(LocalConfigFolder))
                Directory.CreateDirectory(LocalConfigFolder);

            if (!Directory.Exists(UserConfigLoader.UserConfig.InstallPath))
                Directory.CreateDirectory(UserConfigLoader.UserConfig.InstallPath);

            ConsoleHelper.WriteLine(AnsiColors.LightGray + '[' + AnsiColors.Silver + "Info" + AnsiColors.LightGray + ']' + AnsiColors.Cyan + " Fetching");

            var config = await ServerHelper.FetchConfig();
            Utils.ChunkSize = config.ChunkSize;

            try { Console.SetCursorPosition(0, Console.CursorTop); } catch { }
            ConsoleHelper.WriteLine(AnsiColors.LightGray + '[' + AnsiColors.Silver + "Info" + AnsiColors.LightGray + ']' + AnsiColors.Orange + " Starting checks\n");

            bool configExist = LoadLocalConfig();

            Utils.RemoveUnmatchingFiles(UserConfigLoader.UserConfig.InstallPath, new(config.Files.Select(kvp => kvp.Key), StringComparer.OrdinalIgnoreCase));
            Utils.DeleteEmptyDirectories(UserConfigLoader.UserConfig.InstallPath);

#if DEBUG
            int threads = 3;
#else
            int threads = Math.Max(Environment.ProcessorCount * 2, 8);
#endif

            UpdateTitle(Downloaded, TotalToDownload, true);
            TotalToDownload = config.Files.Values.Sum(f => f.Size);
            AproxFileCount = config.Files.Count;

            ValidateDiskSpace(config);

            using var autoSaveCts = new CancellationTokenSource();
            Task autoSaveTask = AutoSaveLoopAsync(autoSaveCts.Token);

            var scheduler = new DynamicFileScheduler(config.Files, threads, config.ChunkSize);

            await Parallel.ForEachAsync(scheduler.GetStream(), new ParallelOptions
            {
                MaxDegreeOfParallelism = threads,
                CancellationToken = CancellationToken.None
            }, async (entry, ct) =>
            {
                try
                {
                    await ProcessFileAsync(entry.KeyPair, config, externalProgress, ct);
                }
                finally
                {
                    scheduler.OnItemCompleted(entry.IsBig);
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

        private static bool LoadLocalConfig()
        {
            bool configExist = File.Exists(LocalConfigPath);
            try
            {
                if (configExist)
                {
                    using FileStream fs = File.Open(LocalConfigPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    LocalConfig = Utils.Deserialize(fs);
                    configExist = LocalConfig?.Files != null && LocalConfig.Files.Count > 0;
                }
            }
            catch
            {
                if (configExist)
                    File.Delete(LocalConfigPath);
                configExist = false;
            }

            LocalConfig ??= new ConfigStructure();
            LocalConfig.Files ??= new ConcurrentDictionary<string, FileStruct>();

            return configExist;
        }

        private static void ValidateDiskSpace(ConfigStructure config)
        {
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
        }

        private static async Task ProcessFileAsync(
            KeyValuePair<string, FileStruct> keyPair,
            ConfigStructure config,
            IProgress<(long filesDownloaded, long downloadingIndex, long aproxToDownload, long bytesDownloaded, long bytesToDownload)>? externalProgress,
            CancellationToken ct)
        {
            string file = keyPair.Key;
            string filePath = Path.Combine(UserConfigLoader.UserConfig.InstallPath, file);
            FileInfo info = new FileInfo(filePath);

            FileStruct remoteData = keyPair.Value;
            bool lcExist = LocalConfig.Files.TryGetValue(file, out FileStruct? localData);
            if (!lcExist || localData == null)
                localData = new FileStruct();

            bool fileExists = info.Exists;
            bool needsCheck = !lcExist || !fileExists || remoteData.Hash != localData.Hash || info.Length != remoteData.Size || info.LastWriteTimeUtc.Ticks != localData.LastModified;

            if (!needsCheck)
            {
                Interlocked.Decrement(ref AproxFileCount);
                Interlocked.Add(ref TotalToDownload, -remoteData.Size);
                externalProgress?.Report((DownloadedIndex, DownloadingIndex, AproxFileCount, Downloaded, TotalToDownload));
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
            }

            bool isUpdaterFile = string.Equals(file, Utils.GetUpdaterFileName(), StringComparison.OrdinalIgnoreCase);
            bool updaterOnInstallPath = isUpdaterFile && string.Equals(Path.GetFullPath(filePath), Path.GetFullPath(Utils.ExecutablePath), StringComparison.OrdinalIgnoreCase);

            if (isUpdaterFile && updaterOnInstallPath)
            {
                string tempPath = Path.GetTempFileName();
                File.Move(Utils.ExecutablePath, tempPath, true);
                Utils.RemoveOnBoot(tempPath);
            }

            await DownloadFileWithRetryAsync(file, filePath, info, remoteData, config, externalProgress, isUpdaterFile, updaterOnInstallPath, ct);
        }

        private static async Task DownloadFileWithRetryAsync(
            string file,
            string filePath,
            FileInfo info,
            FileStruct remoteData,
            ConfigStructure config,
            IProgress<(long filesDownloaded, long downloadingIndex, long aproxToDownload, long bytesDownloaded, long bytesToDownload)>? externalProgress,
            bool isUpdaterFile,
            bool updaterOnInstallPath,
            CancellationToken ct)
        {
            int retryTimeSeconds = 4;

        retry:
            long tryDownload = 0;

            try
            {
                Progress<long> progress = new Progress<long>((long downloadedDelta) =>
                {
                    Interlocked.Add(ref Downloaded, downloadedDelta);
                    tryDownload += downloadedDelta;

                    UpdateTitle(Downloaded, TotalToDownload);
                    externalProgress?.Report((DownloadedIndex, DownloadingIndex, AproxFileCount, Downloaded, TotalToDownload));
                });

                string filePercent = Math.Round(AproxFileCount > 0 ? (DownloadingIndex / (double)AproxFileCount) * 100 : 100, 1).ToString("0.0");
                Interlocked.Increment(ref DownloadingIndex);

                ConsoleHelper.WriteLine(AnsiColors.Yellow + "Fixing " +
                    AnsiColors.LightGray + '[' +
                    AnsiColors.BrightYellow + filePercent + '%' +
                    AnsiColors.LightGray + "] " +
                    AnsiColors.Silver + file);

                externalProgress?.Report((DownloadedIndex, DownloadingIndex, AproxFileCount, Downloaded, TotalToDownload));

                if (info.Exists && info.Length > remoteData.Size)
                {
                    using FileStream fs = File.Open(filePath, FileMode.Open, FileAccess.Write);
                    fs.SetLength(remoteData.Size);
                }

                await ServerHelper.DownloadFileAsync(file, filePath, remoteData, config.ChunkSize, progress, ct);
                UpdateTitle(Downloaded, TotalToDownload);

                if (isUpdaterFile && !updaterOnInstallPath)
                {
                    HandleUpdaterFileReplacement(filePath);
                }

                info.Refresh();

                LocalConfig.Files[file] = new FileStruct
                {
                    LastModified = info.LastWriteTimeUtc.Ticks,
                    Size = info.Length,
                    Hash = remoteData.Hash
                };

                Interlocked.Exchange(ref ConfigDirty, 1);
                Interlocked.Increment(ref DownloadedIndex);

                externalProgress?.Report((DownloadedIndex, DownloadingIndex, AproxFileCount, Downloaded, TotalToDownload));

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

                if (ex is AggregateException agg)
                {
                    Exception? innerEx = agg.InnerException;
                    while (innerEx != null)
                    {
                        Console.WriteLine(AnsiColors.Red + "\n\nInner exception:\n" + innerEx);
                        innerEx = innerEx.InnerException;
                    }
                }
                else
                {
                    Console.WriteLine(ex.ToString());
                }

                await Task.Delay(retryTimeSeconds * 1000, ct);
                goto retry;
            }
        }

        private static void HandleUpdaterFileReplacement(string filePath)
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

        private static void SaveConfigSnapshot()
        {
            lock (SnapshotLock)
            {
                try
                {
                    using (FileStream fs = File.Open(LocalConfigPath + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        Utils.Serialize(fs, LocalConfig, null);
                    }

                    File.Move(LocalConfigPath + ".tmp", LocalConfigPath, overwrite: true);
                }
                catch { }
            }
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

        private sealed class DynamicFileScheduler
        {
            private readonly Queue<KeyValuePair<string, FileStruct>> _bigQueue;
            private readonly Queue<KeyValuePair<string, FileStruct>> _smallQueue;
            private readonly int _targetBig;
            private readonly int _targetSmall;
            private readonly object _lock = new object();

            private int _activeBig = 0;
            private int _activeSmall = 0;
            private int _completedBig = 0;
            private int _completedSmall = 0;

            public int CompletedBig => _completedBig;
            public int CompletedSmall => _completedSmall;

            public DynamicFileScheduler(IReadOnlyDictionary<string, FileStruct> files, int threads, int chunkSize)
            {
                var sortedFiles = files.ToArray();
                Array.Sort(sortedFiles, (a, b) => a.Value.Size.CompareTo(b.Value.Size));

                int threshold = chunkSize > 0 ? chunkSize : 1024 * 1024;
                var bigList = sortedFiles.Where(f => f.Value.Size >= threshold).OrderByDescending(f => f.Value.Size).ToList();
                var smallList = sortedFiles.Where(f => f.Value.Size < threshold).OrderBy(f => f.Value.Size).ToList();

                if (bigList.Count == 0 || smallList.Count == 0)
                {
                    int splitIndex = sortedFiles.Length / 2;
                    smallList = sortedFiles.Take(splitIndex).OrderBy(f => f.Value.Size).ToList();
                    bigList = sortedFiles.Skip(splitIndex).OrderByDescending(f => f.Value.Size).ToList();
                }

                _smallQueue = new Queue<KeyValuePair<string, FileStruct>>(smallList);
                _bigQueue = new Queue<KeyValuePair<string, FileStruct>>(bigList);

                _targetBig = threads > 1
                    ? Math.Clamp((int)Math.Round(threads * 0.75), 1, threads - 1)
                    : 1;
                _targetSmall = Math.Max(threads > 1 ? 1 : 0, threads - _targetBig);
            }

            public IEnumerable<(KeyValuePair<string, FileStruct> KeyPair, bool IsBig)> GetStream()
            {
                while (true)
                {
                    (KeyValuePair<string, FileStruct> KeyPair, bool IsBig) item;
                    lock (_lock)
                    {
                        if (_bigQueue.Count == 0 && _smallQueue.Count == 0)
                        {
                            yield break;
                        }

                        bool pickBig;
                        if (_bigQueue.Count > 0 && _smallQueue.Count > 0)
                        {
                            if (_activeBig < _targetBig)
                            {
                                pickBig = true;
                            }
                            else if (_activeSmall < _targetSmall)
                            {
                                pickBig = false;
                            }
                            else
                            {
                                pickBig = (_activeBig <= _activeSmall);
                            }
                        }
                        else
                        {
                            pickBig = _bigQueue.Count > 0;
                        }

                        if (pickBig)
                        {
                            var pair = _bigQueue.Dequeue();
                            _activeBig++;
                            item = (pair, true);
                        }
                        else
                        {
                            var pair = _smallQueue.Dequeue();
                            _activeSmall++;
                            item = (pair, false);
                        }
                    }

                    yield return item;
                }
            }

            public void OnItemCompleted(bool isBig)
            {
                lock (_lock)
                {
                    if (isBig)
                    {
                        _activeBig--;
                        _completedBig++;
                    }
                    else
                    {
                        _activeSmall--;
                        _completedSmall++;
                    }
                }
            }
        }
    }
}
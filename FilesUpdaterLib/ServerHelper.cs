using FilesUpdaterLib.Helper;
using Microsoft.Win32.SafeHandles;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using static AnsiHelper;
using static FilesUpdaterLib.WofCompresion;

namespace FilesUpdaterLib
{
    public static class ServerHelper
    {
        public static HttpClient client = new HttpClient(new SocketsHttpHandler()
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(15),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = 256,


            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true,
            SslOptions = new() {
                EnabledSslProtocols = SslProtocols.Tls13,
                AllowTlsResume = true,
                EncryptionPolicy = System.Net.Security.EncryptionPolicy.RequireEncryption,
                RemoteCertificateValidationCallback = (sender, cert, chain, sslPolicyErrors) =>
               {
                   using var certificate = new X509Certificate2(cert);

                   var valid = sslPolicyErrors == System.Net.Security.SslPolicyErrors.None && certificate.Verify();

                   if (!valid)
                   {
                       Console.WriteLine();
                       Console.WriteLine(AnsiColors.BrightRed + "=== Wrong Certificate Information ===" + AnsiColors.LightRed);
                       Console.WriteLine($"Subject: {certificate.Subject}");
                       Console.WriteLine($"Issuer: {certificate.Issuer}");
                       Console.WriteLine($"Serial Number: {certificate.SerialNumber}");
                       Console.WriteLine($"Thumbprint: {certificate.Thumbprint}");
                       Console.WriteLine($"Not Before: {certificate.NotBefore}");
                       Console.WriteLine($"Not After: {certificate.NotAfter}");
                       Console.WriteLine($"Friendly Name: {certificate.FriendlyName}");
                       Console.WriteLine($"Version: {certificate.Version}");
                   }

                   return valid;
               }
            },

            EnableMultipleHttp3Connections = true,
            EnableMultipleHttp2Connections = true,

            MaxAutomaticRedirections = 2,

            UseProxy = false,
            UseCookies = false,

            MeterFactory = null,
            //CookieContainer = null,
            DefaultProxyCredentials = null,
            PreAuthenticate = false,
            Proxy = null,
            Credentials = null,
            CookieContainer = null
        })
        {
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
            DefaultRequestHeaders = { },
            Timeout = TimeSpan.FromMinutes(10),
        };

        /*public static HttpClient client = new HttpClient(new HttpClientHandler()
        {
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true,
            SslProtocols = System.Security.Authentication.SslProtocols.Tls13,
            MaxAutomaticRedirections = 2,
            ServerCertificateCustomValidationCallback = (sender, cert, chain, sslPolicyErrors) =>
            {
                using var certificate = new X509Certificate2(cert);

                var valid = sslPolicyErrors == System.Net.Security.SslPolicyErrors.None && certificate.Verify();

                if (!valid)
                {
                    Console.WriteLine();
                    Console.WriteLine(AnsiColors.BrightRed + "=== Wrong Certificate Information ===" + AnsiColors.LightRed);
                    Console.WriteLine($"Subject: {certificate.Subject}");
                    Console.WriteLine($"Issuer: {certificate.Issuer}");
                    Console.WriteLine($"Serial Number: {certificate.SerialNumber}");
                    Console.WriteLine($"Thumbprint: {certificate.Thumbprint}");
                    Console.WriteLine($"Not Before: {certificate.NotBefore}");
                    Console.WriteLine($"Not After: {certificate.NotAfter}");
                    Console.WriteLine($"Friendly Name: {certificate.FriendlyName}");
                    Console.WriteLine($"Version: {certificate.Version}");
                }

                return valid;
            },

            UseProxy = false,
            MaxConnectionsPerServer = int.MaxValue,
            MeterFactory = null,
            CheckCertificateRevocationList = false,
            ClientCertificateOptions = ClientCertificateOption.Manual,
            //CookieContainer = null,
            DefaultProxyCredentials = null,
            PreAuthenticate = false,
            UseCookies = false,
            UseDefaultCredentials = false,
            Proxy = null,
            Credentials = null
        })
        {
            DefaultRequestVersion = HttpVersion.Version30,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
            DefaultRequestHeaders = { },
            Timeout = TimeSpan.FromMinutes(10),
        };*/

        private static string BaseUrl = UserConfigLoader.UserConfig.ServerEndpoint.TrimEnd('/') + '/';


        public static async Task<ConfigStructure> FetchConfig()
        {
            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + Utils.ConfigFileName))
            {
                using (HttpResponseMessage res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead))
                {
#if DEBUG
                    byte[] data = await res.Content.ReadAsByteArrayAsync();

                    ConsoleHelper.WriteLine('\n' + AnsiColors.Pink + System.Text.Encoding.UTF8.GetString(data) + '\n');
                    ConsoleHelper.WriteLine('\n' + AnsiColors.Pink + System.Text.Encoding.UTF8.GetString(ByteArrayExtensions.Decompress(data)) + '\n');

                    ConsoleHelper.WriteLine($"{AnsiColors.Pink}Compressed{AnsiColors.DarkGray}:{AnsiColors.Silver} " +  + data.Length);
                    ConsoleHelper.WriteLine($"{AnsiColors.Pink}ReCompressed{AnsiColors.DarkGray}:{AnsiColors.Silver} " + ByteArrayExtensions.Compress(data).Length);
                    ConsoleHelper.WriteLine($"{AnsiColors.Pink}DeCompressed{AnsiColors.DarkGray}:{AnsiColors.Silver} " + ByteArrayExtensions.Decompress(data).Length);
#endif

                    if (res.StatusCode != HttpStatusCode.OK)
                        throw new InvalidDataException("Server response is vomit");

                    using (var s = await res.Content.ReadAsStreamAsync())
                    {
                        return Utils.Deserialize(s);
                    }
                }
            }
        }

        public static async Task<Stream> GetStream(string baseUrl, string relativePath, int chunk, CancellationToken ct = default)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, baseUrl + relativePath.Replace('\\', '/').Trim('/').ToLower() + '.' + chunk.ToString() + Utils.PackedExtension))
            {
                HttpResponseMessage res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

                res.EnsureSuccessStatusCode();

                if (res.Content.Headers.ContentLength == 0)
                    throw new InvalidDataException("Received empty response from server for " + relativePath + " chunk " + chunk);

                return await res.Content.ReadAsStreamAsync(ct);
            }
        }
     

        private const int BufferSize = 81920 * 4;
        private const int FileBufferSize = 8 * 1024 * 1024;

        public static async Task DownloadFileAsync(string relativePath, string outPath, FileStruct fs, int chunkSize, IProgress<long> progress = null, CancellationToken ct = default)
        {
            string directory = Path.GetDirectoryName(outPath);
            string progressPath = outPath + Utils.ProgressExtension;

            if (!Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            try
            {
                int totalChunks = (int)(fs.Size / chunkSize) + (fs.Size % chunkSize > 0 ? 1 : 0);

                if (totalChunks <= 1)
                {
                    using (FileStream fileStream = new FileStream(outPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, FileBufferSize, FileOptions.SequentialScan))
                    //using (MemoryStream fileStream = new MemoryStream())
                    using (ZstandardStream compressionStream = new ZstandardStream(await GetStream(BaseUrl, relativePath, 0, ct), CompressionMode.Decompress, false))
                    {
                        fileStream.SetLength(fs.Size);

                        await compressionStream.CopyToAsync(fileStream, BufferSize, ct);
                        progress?.Report(fs.Size);
                        //await SaveStream(fileStream);
                    }
                }
                else
                {
                    using (SemaphoreSlim saveLock = new SemaphoreSlim(1, 1))
                    using (FileStream fileStream = new FileStream(outPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 0, FileOptions.Asynchronous | FileOptions.RandomAccess))
                    //using (MemoryStream fileStream = new MemoryStream())
                    {
                        fileStream.SetLength(fs.Size);

                        HashSet<int> pendingChunks = new(File.Exists(progressPath) ? BitMapStorage.LoadIndices(progressPath) : Enumerable.Range(0, totalChunks));

                        int chunksAlreadyDone = totalChunks - pendingChunks.Count;

                        if (chunksAlreadyDone > 0)
                        {
                            progress?.Report(Math.Min((long)chunksAlreadyDone * chunkSize, fs.Size));
                        }

#if DEBUG
                        ConsoleHelper.WriteLine($"{AnsiColors.DarkPurple}Downloading Chunks{AnsiColors.DarkGray}: {AnsiColors.White}" + string.Join($"{AnsiColors.DarkGray}, {AnsiColors.White}", pendingChunks));
#endif

                        var parallelOptions = new ParallelOptions
                        {
                            MaxDegreeOfParallelism = Math.Max(6, Environment.ProcessorCount),
                        };

                        List<int> chunksToDownload = pendingChunks.ToList();

                        await Parallel.ForEachAsync(chunksToDownload, parallelOptions, async (i, ct) =>
                        {
                            long currentActualChunkSize = (i == totalChunks - 1) ? (fs.Size - ((long)i * chunkSize)) : chunkSize; //If last chunk get last chunk size if not return chunk size
                            long chunkOffset = (long)i * chunkSize;

                            using (Stream networkStream = await GetStream(BaseUrl, relativePath, i, ct))
                            {
                                //await networkStream.CopyToAsync(fileStream);
                                await DecompressedChunkAsync(fileStream.SafeFileHandle, networkStream, chunkOffset, currentActualChunkSize, ct);
                            }

                            progress?.Report(currentActualChunkSize);

                            await saveLock.WaitAsync(ct);

                            try
                            {
                                pendingChunks.Remove(i);

                                BitMapStorage.SaveProgress(progressPath, totalChunks, pendingChunks);
                            }
                            finally
                            {
                                saveLock.Release();
                            }
                        });

                        //await SaveStream(fileStream);
                    }
                }
            }
            catch
            {
                try
                {
                    if (File.Exists(outPath))
                        File.Delete(outPath);
                }
                catch { }

                Console.WriteLine(AnsiColors.Red + "\nSomething went wrong while decoding data on " + relativePath);

                throw;
            }
        }
        private static async Task DecompressedChunkAsync(SafeFileHandle fileHandle, Stream compressedChunkStream, long chunkOffset, long expectedChunkSize, CancellationToken ct)
        {
            using ZstandardStream decompressedStream = new ZstandardStream(compressedChunkStream, CompressionMode.Decompress, leaveOpen: false);
            byte[] rented = ArrayPool<byte>.Shared.Rent(BufferSize);
            long written = 0;

            try
            {
                while (true)
                {
                    int bytesRead = await decompressedStream.ReadAsync(rented.AsMemory(0, rented.Length), ct);

                    if (bytesRead <= 0)
                        break;

                    long remaining = expectedChunkSize - written;

                    if (bytesRead > remaining)
                        throw new InvalidDataException($"Chunk exceeded expected size. Offset={chunkOffset}, expected={expectedChunkSize}, written={written}, read={bytesRead}.");

                    await RandomAccess.WriteAsync(fileHandle, rented.AsMemory(0, bytesRead), chunkOffset + written, ct);
                    written += bytesRead;
                }

                if (written != expectedChunkSize)
                    throw new InvalidDataException($"Chunk decompressed size mismatch. Offset={chunkOffset}, expected={expectedChunkSize}, actual={written}.");
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);

                RandomAccess.FlushToDisk(fileHandle);
            }
        }
        /* private static CompressionAlgorithm GetAlg(long size)
         {
             if (UserConfigLoader.UserConfig.HighCompression)
             {
                 if (size < 20 * 1024 * 1024) //LZX for files smaller than 15 mb
                 {
                     return CompressionAlgorithm.LZX;
                 }
                 else if (size < 50 * 1024 * 1024) //XPRESS16K for files smaller than 75 mb
                 {
                     return CompressionAlgorithm.XPRESS16K;
                 }
                 else if (size < 100 * 1024 * 1024) //XPRESS8K for files smaller than 225 mb
                 {
                     return CompressionAlgorithm.XPRESS8K;
                 }
                 else if (size < 500 * 1024 * 1024)
                 {
                     return CompressionAlgorithm.XPRESS4K; //XPRESS4K for the rest of the files
                 }
                 else
                 {
                     return CompressionAlgorithm.NONE;
                 }
             }
             else
             {
                 if (size < 10 * 1024 * 1024) //LZX for files smaller than 15 mb
                 {
                     return CompressionAlgorithm.LZX;
                 }
                 else if (size < 100 * 1024 * 1024) //XPRESS16K for files smaller than 75 mb
                 {
                     return CompressionAlgorithm.XPRESS16K;
                 }
                 else if (size < 200 * 1024 * 1024) //XPRESS8K for files smaller than 225 mb
                 {
                     return CompressionAlgorithm.XPRESS8K;
                 }
                 else if (size < 1000 * 1024 * 1024)
                 {
                     return CompressionAlgorithm.XPRESS4K; //XPRESS4K for the rest of the files
                 }
                 else
                 {
                     return CompressionAlgorithm.NONE;
                 }
             }

            private static async Task SaveStream(FileStream fileStream)
         { 
             //debug check due to extreme rare exception
             return;
             await fileStream.FlushAsync();

             WOFCompressFile(fileStream.SafeFileHandle.DangerousGetHandle(), GetAlg(fileStream.Length));
         }
        */
    }
}


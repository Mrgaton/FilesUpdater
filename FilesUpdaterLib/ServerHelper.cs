using FilesUpdaterLib.Helper;
using Microsoft.Win32.SafeHandles;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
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
            InitialHttp2StreamWindowSize = 8 * 1024 * 1024,
            KeepAlivePingDelay = TimeSpan.FromSeconds(30),
            KeepAlivePingTimeout = TimeSpan.FromSeconds(15),
            ConnectTimeout = TimeSpan.FromSeconds(15),

            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true,
            SslOptions = new()
            {
                EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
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
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrHigher,
            DefaultRequestHeaders =
            {
                { "User-Agent", "FilesUpdater/1.0" },
                { "Accept-Encoding", "identity" }
            },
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

                    var deCompressed = ByteArrayExtensions.Decompress(data);
                    var reCompressed = ByteArrayExtensions.Compress(deCompressed);

                    ConsoleHelper.WriteLine('\n' + AnsiColors.Pink + System.Text.Encoding.UTF8.GetString(data) + '\n');
                    ConsoleHelper.WriteLine('\n' + AnsiColors.Pink + System.Text.Encoding.UTF8.GetString(deCompressed) + '\n');

                    ConsoleHelper.WriteLine($"{AnsiColors.Pink}Compressed{AnsiColors.DarkGray}:{AnsiColors.Silver} " + data.Length);
                    ConsoleHelper.WriteLine($"{AnsiColors.Pink}ReCompressed{AnsiColors.DarkGray}:{AnsiColors.Silver} " + reCompressed.Length);
                    ConsoleHelper.WriteLine($"{AnsiColors.Pink}DeCompressed{AnsiColors.DarkGray}:{AnsiColors.Silver} " + deCompressed.Length);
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
            string url = $"{baseUrl}{relativePath.Replace('\\', '/').Trim('/')}.{chunk}{Utils.PackedExtension}".ToLower();
            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                HttpResponseMessage res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

                res.EnsureSuccessStatusCode();

                if (res.Content.Headers.ContentLength == 0)
                    throw new InvalidDataException("Received empty response from server for " + relativePath + " chunk " + chunk);

                return await res.Content.ReadAsStreamAsync(ct);
            }
        }


        private const int BufferSize = 81920 * 4;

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
                    using (Stream networkStream = await GetStream(BaseUrl, relativePath, 0, ct))
                    using (ZstandardStream decompressedStream = new ZstandardStream(networkStream, CompressionMode.Decompress, leaveOpen: false))
                    using (FileStream fileStream = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.Read, BufferSize, useAsync: true))
                    {
                        fileStream.SetLength(fs.Size);

                        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                        try
                        {
                            long totalRead = 0;

                            while (totalRead < fs.Size)
                            {
                                int bufferFilled = 0;
                                int bytesToRead = (int)Math.Min(BufferSize, fs.Size - totalRead);

                                while (bufferFilled < bytesToRead)
                                {
                                    int readed = await decompressedStream.ReadAsync(
                                        new Memory<byte>(buffer, bufferFilled, bytesToRead - bufferFilled), ct).ConfigureAwait(false);

                                    if (readed == 0)
                                        break;

                                    bufferFilled += readed;
                                }

                                if (bufferFilled == 0)
                                    break;

                                await fileStream.WriteAsync(new ReadOnlyMemory<byte>(buffer, 0, bufferFilled), ct).ConfigureAwait(false);

                                totalRead += bufferFilled;
                                progress?.Report(bufferFilled);
                            }
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(buffer);
                        }
                    }
                }
                else
                {
                    HashSet<int> pendingChunks = File.Exists(progressPath) ? BitMapStorage.LoadIndices(progressPath) : new(Enumerable.Range(0, totalChunks));

                    int chunksAlreadyDone = totalChunks - pendingChunks.Count;

                    if (chunksAlreadyDone > 0)
                    {
                        progress?.Report(Math.Min((long)chunksAlreadyDone * chunkSize, fs.Size));
                    }

#if DEBUG
                    ConsoleHelper.WriteLine($"{AnsiColors.DarkPurple}Downloading Chunks{AnsiColors.DarkGray}: {AnsiColors.White}" + PrettifyChunks(pendingChunks));
#endif

                    using (var fileStream = new FileStream(outPath, new FileStreamOptions
                    {
                        Mode = FileMode.OpenOrCreate,
                        Access = FileAccess.Write,
                        Share = FileShare.Read,
                        Options = FileOptions.Asynchronous | FileOptions.RandomAccess
                    }))
                    using (ChunkedWriterHelper cwh = new ChunkedWriterHelper(fileStream, progressPath, pendingChunks, chunkSize, fs.Size))
                    {
                        fileStream.SetLength(fs.Size);

                        var parallelOptions = new ParallelOptions
                        {
                            MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount),
                            CancellationToken = ct
                        };

                        List<int> chunksToDownload = pendingChunks.ToList();

                        var downloaderTask = Parallel.ForEachAsync(chunksToDownload, parallelOptions, async (index, ct) =>
                        {
                            long currentActualChunkSize = (index == totalChunks - 1) ? (fs.Size - ((long)index * chunkSize)) : chunkSize;
                            long chunkOffset = (long)index * chunkSize;

                            using (Stream networkStream = await GetStream(BaseUrl, relativePath, index, ct))
                            using (ZstandardStream decompressedStream = new ZstandardStream(networkStream, CompressionMode.Decompress, leaveOpen: false))
                            {
                                int totalRead = 0;

                                while (totalRead < currentActualChunkSize)
                                {
                                    byte[] chunkBuffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                                    int bytesToRead = (int)Math.Min(BufferSize, currentActualChunkSize - totalRead);
                                    int bufferFilled = 0;

                                    try
                                    {
                                        while (bufferFilled < bytesToRead)
                                        {
                                            int readed = await decompressedStream.ReadAsync(chunkBuffer, bufferFilled, bytesToRead - bufferFilled, ct);

                                            if (readed <= 0)
                                                break;

                                            bufferFilled += readed;
                                        }

                                        if (bufferFilled <= 0)
                                        {
                                            ArrayPool<byte>.Shared.Return(chunkBuffer);
                                            break;
                                        }

                                        await cwh.WriteChunk(new ChunkedWriterHelper.ChunkPayload()
                                        {
                                            Buffer = chunkBuffer,
                                            ChunkLength = currentActualChunkSize,
                                            Index = index,
                                            Length = bufferFilled,
                                            Offset = totalRead
                                        });

                                        totalRead += bufferFilled;
                                        progress?.Report(bufferFilled);
                                    }
                                    catch
                                    {
                                        ArrayPool<byte>.Shared.Return(chunkBuffer);
                                        throw;
                                    }
                                }
                            }

                        });

                        var writerTask = cwh.StartWriter(downloaderTask, ct);

                        try
                        {
                            await downloaderTask;
                        }
                        finally
                        {
                            cwh.Complete();
                            await writerTask;
                        }
                    }
                }


                try
                {
                    if (File.Exists(progressPath))
                        File.Delete(progressPath);
                }
                catch { }
            }
            catch (Exception ex)
            {
                ConsoleHelper.WriteLine(AnsiColors.Red + "\nError downloading data on " + relativePath + ": " + ex.Message);
                throw;
            }
        }


        private static string PrettifyChunks(HashSet<int> chunks)
        {
            if (chunks.Count == 0)
                return string.Empty;

            var ordered = chunks.OrderBy(x => x).ToArray();
            var sb = new StringBuilder();

            int start = ordered[0];
            int end = ordered[0];

            for (int i = 1; i < ordered.Length; i++)
            {
                if (ordered[i] == end + 1)
                {
                    end = ordered[i];
                }
                else
                {
                    if (sb.Length > 0)
                        sb.Append($"{AnsiColors.DarkGray}, {AnsiColors.White}");

                    sb.Append(start == end ? $"{AnsiColors.Silver}{start.ToString()}" : $"{AnsiColors.Silver}{start}{AnsiColors.DarkGray}-{AnsiColors.Silver}{end}");
                    start = end = ordered[i];
                }
            }

            if (sb.Length > 0)
                sb.Append($"{AnsiColors.DarkGray}, {AnsiColors.White}");

            sb.Append(start == end ? $"{AnsiColors.Silver}{start.ToString()}" : $"{AnsiColors.Silver}{start}{AnsiColors.DarkGray}-{AnsiColors.Silver}{end}");

            return sb.ToString();
        }

  
        /* 
         * private static async Task SaveStream(FileStream fileStream)
             { 
                 //debug check due to extreme rare exception
                 return;
                 await fileStream.FlushAsync();

                 WOFCompressFile(fileStream.SafeFileHandle.DangerousGetHandle(), GetAlg(fileStream.Length));
             }
        */
    }
}

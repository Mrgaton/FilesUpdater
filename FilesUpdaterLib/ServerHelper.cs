using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using static AnsiHelper;
using static FilesUpdaterLib.WofCompresion;

namespace FilesUpdaterLib
{
    public static class ServerHelper
    {
        private static HttpClient client = new HttpClient(new HttpClientHandler()
        {
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true,
            SslProtocols = System.Security.Authentication.SslProtocols.Tls13 | System.Security.Authentication.SslProtocols.Tls12,
            MaxAutomaticRedirections = 3,
            ServerCertificateCustomValidationCallback = (sender, cert, chain, sslPolicyErrors) =>
            {
                var certificate = new X509Certificate2(cert);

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

        })
        {
            DefaultRequestVersion = HttpVersion.Version30,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
            DefaultRequestHeaders = { },
        };

        private static string BaseUrl = UserConfigStruct.ServerEndpoint.TrimEnd('/') + '/';

        public static ConfigStructure FetchConfig()
        {
            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + Utils.ConfigFileName))
            {
                using (HttpResponseMessage res = client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).Result)
                {
#if DEBUG
                    byte[] data = res.Content.ReadAsByteArrayAsync().Result;

                    Console.WriteLine(System.Text.Encoding.UTF8.GetString(data));
#endif

                if (res.StatusCode != HttpStatusCode.OK)
                        throw new InvalidDataException("Server data is vomit");

                    //return Utils.DeserealizeJson<ConfigStructure>(data);
                    //return Utils.Deserialize(new MemoryStream(data));

                    using (var s = res.Content.ReadAsStreamAsync().Result)
                    {
                        return Utils.Deserialize(s);
                    }
                }
            }
        }

        public static Stream GetStream(string baseUrl, string relativePath, int chunk)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, baseUrl + relativePath.Replace('\\', '/').Trim('/').ToLower() + '.' + chunk.ToString() + Utils.PackedExtension))
            {
                HttpResponseMessage res = client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).Result;

                return res.Content.ReadAsStreamAsync(CancellationToken.None).Result;
            }
        }
        private static void SaveStream(FileStream fileStream, FileStruct fs)
        {
            if (fs.Size > 0)
                fileStream.SetLength(fs.Size);

            fileStream.Flush();

            WofCompresion.WOFCompressFile(fileStream.SafeFileHandle.DangerousGetHandle(), GetAlg(fileStream.Length));
        }

        private const int BufferSize = 81920 * 4;
        private const int FileBufferSize = 8 * 1024 * 1024;

        public static void DownloadFile(string relativePath, string outPath, FileStruct fs, int chunkSize)
        {
            string directory = Path.GetDirectoryName(outPath);

            if (!Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            string tempPath = string.Empty;

            try
            {
                int totalChunks = (int)(fs.Size / chunkSize) + (fs.Size % chunkSize > 0 ? 1 : 0);

                if (totalChunks <= 1)
                {
                    using (FileStream fileStream = new FileStream(outPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, FileBufferSize))
                    using (BrotliStream compressionStream = new BrotliStream(GetStream(BaseUrl, relativePath, 0), CompressionMode.Decompress, false))
                    {
                        compressionStream.CopyTo(fileStream, BufferSize);

                        SaveStream(fileStream, fs);
                    }
                }
                else
                {
                    using (FileStream fileStream = new FileStream(outPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, FileBufferSize))
                    using (ConcatenatedStream concatenatedStream = new ConcatenatedStream(relativePath, totalChunks))
                    using (BrotliStream compressionStream = new BrotliStream(concatenatedStream, CompressionMode.Decompress, false))
                    {
                        compressionStream.CopyTo(fileStream, BufferSize);

                        SaveStream(fileStream, fs);
                    }

                    //TODO: Not use temp file and write directly to ouutput

                    /*tempPath = Path.GetTempFileName();

                    using (FileStream temporalStream = File.Open(tempPath,FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        temporalStream.SetLength(fs.CompressedSize);

                        for (int i = 0; i < totalChunks; i++)
                        {
                            var chunk = GetStream(relativePath, i);

                            chunk.CopyTo(temporalStream);
                        }


                        temporalStream.Position = 0;

                        using (FileStream fileStream = new FileStream(outPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                        {
                            using (BrotliStream compressionStream = new BrotliStream(temporalStream, CompressionMode.Decompress, false))
                            {
                                compressionStream.CopyTo(fileStream, BufferSize);
                            }

                            SaveStream(fileStream, fs);
                        }
                    }*/
                }
            }
            catch (Exception ex)
            {
                try
                {
                    File.Delete(outPath);
                }
                catch { }

                Console.WriteLine(AnsiColors.Red + "\nSomething went wrong while decoding data on " + relativePath);
                //Console.WriteLine(res.Content.ReadAsStringAsync().Result);

                Console.WriteLine();

                Console.WriteLine(ex.ToString());
                Console.ForegroundColor = ConsoleColor.DarkCyan;
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempPath) && File.Exists(tempPath))
                {
                    try
                    {
                        File.Delete(tempPath);
                    }
                    catch { }
                }
            }
        }
        private static CompressionAlgorithm GetAlg(long size)
        {
            return CompressionAlgorithm.NONE;

            if (false && UserConfigStruct.HighCompression)
            {
                if (size < 30 * 1024 * 1024) //LZX for files smaller than 15 mb
                {
                    return CompressionAlgorithm.LZX;
                }
                else if (size < 150 * 1024 * 1024) //XPRESS16K for files smaller than 75 mb
                {
                    return CompressionAlgorithm.XPRESS16K;
                }
                else if (size < 450 * 1024 * 1024) //XPRESS8K for files smaller than 225 mb
                {
                    return CompressionAlgorithm.XPRESS8K;
                }
                else if (size < 1024 * 1024 * 1024)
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
                if (size < 15 * 1024 * 1024) //LZX for files smaller than 15 mb
                {
                    return CompressionAlgorithm.LZX;
                }
                else if (size < 75 * 1024 * 1024) //XPRESS16K for files smaller than 75 mb
                {
                    return CompressionAlgorithm.XPRESS16K;
                }
                else if (size < 225 * 1024 * 1024) //XPRESS8K for files smaller than 225 mb
                {
                    return CompressionAlgorithm.XPRESS8K;
                }
                else if (size < 512 * 1024 * 1024)
                {
                    return CompressionAlgorithm.XPRESS4K; //XPRESS4K for the rest of the files
                }
                else
                {
                    return CompressionAlgorithm.NONE;
                }
            }
        }

        public class ConcatenatedStream : Stream
        {
            private readonly string _streamsPath;
            private readonly int _streamCount;

            private Stream _currentStream;
            private int _currentIndex = 0;

            public ConcatenatedStream(string relativePath, int count)
            {
                if (count <= 1)
                    throw new ArgumentNullException(nameof(count));

                _streamCount = count;
                _streamsPath = relativePath;
                _currentStream = GetNextStream();
            }

            private Task<Stream> _prefetchTask;

            private Stream GetNextStream()
            {
                if (_prefetchTask != null)
                {
                    var next = _prefetchTask.Result;

                    _prefetchTask = null;

                    return next;
                }

                return _currentIndex < _streamCount ? GetStream(BaseUrl, _streamsPath, _currentIndex++) : null;
            }

            private void PrefetchNextStream()
            {
                if (_prefetchTask == null && _currentIndex < _streamCount)
                {
                    _prefetchTask = Task.Run(() => GetStream(BaseUrl, _streamsPath, _currentIndex++));
                }
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_currentStream == null) return 0;

                int bytesRead = _currentStream.Read(buffer, offset, count);

                if (bytesRead > 0)
                {
                    PrefetchNextStream(); // Start prefetching while still consuming

                    return bytesRead;
                }

                _currentStream.Dispose();
                _currentStream = GetNextStream();

                return Read(buffer, offset, count); // Recursive read continues seamlessly
            }
            // Other required members throw or return defaults, since this stream is read-only and non-seekable.
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _currentStream?.Dispose();
                }

                base.Dispose(disposing);
            }
        }
    }
}
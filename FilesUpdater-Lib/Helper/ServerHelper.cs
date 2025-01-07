using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using static AnsiHelper;

namespace FilesUpdater_Lib
{
    public static class ServerHelper
    {
        private static HttpClient client = new HttpClient(new HttpClientHandler()
        {
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            AllowAutoRedirect = true,
            SslProtocols = System.Security.Authentication.SslProtocols.Tls12,
        });

        private static string BaseUrl = UserConfigStruct.ServerEndpoint.TrimEnd('/') + '/';

        public static ConfigStructure FetchConfig()
        {
            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + Utils.ConfigFileName))
            {
                using (HttpResponseMessage res = client.SendAsync(req).Result)
                {
                    byte[] data = res.Content.ReadAsByteArrayAsync().Result;

                    return Utils.DeserealizeJson<ConfigStructure>(data);
                }
            }
        }

        public static void DownloadFile(string relativePath, string outPath)
        {
            string directory = Path.GetDirectoryName(outPath);

            if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);

            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + relativePath.Replace('\\', '/').Trim('/').ToLower() + Utils.PackedExtension))
            {
                using (HttpResponseMessage res = client.SendAsync(req).Result)
                {
                    try
                    {
                        Stream stream = res.Content.ReadAsStreamAsync().Result;

                        //long length = stream.Length;

                        using (FileStream fileStream = new FileStream(outPath, FileMode.OpenOrCreate, FileAccess.ReadWrite))
                        {
                            using (DeflateStream compressionStream = new DeflateStream(stream, CompressionMode.Decompress))
                            {
                                compressionStream.CopyTo(fileStream, 81920 * 8);
                            }

                            fileStream.Flush();

                            //WinCompresion.WOFCompressFile(fileStream.SafeFileHandle.DangerousGetHandle(), length < 100 * 1024 * 1024 ? WinCompresion.CompressionAlgorithm.LZX : WinCompresion.CompressionAlgorithm.XPRESS8K);
                        }

                        File.SetAttributes(outPath, FileAttributes.Compressed);
                    }
                    catch (Exception ex)
                    {
                        try
                        {
                            File.Delete(outPath);
                        }
                        catch { }

                        Console.WriteLine(AnsiColors.Red + "\nSomething went wrong while decoding data on " + relativePath);
                        Console.WriteLine(res.Content.ReadAsStringAsync().Result);

                        Console.WriteLine();

                        Console.WriteLine(ex.ToString());
                        Console.ForegroundColor = ConsoleColor.DarkCyan;
                    }
                }
            }
        }
    }
}
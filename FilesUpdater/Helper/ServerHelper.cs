using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Threading;

namespace FilesUpdater
{
    internal static class ServerHelper
    {
        private static HttpClient client = new HttpClient(new HttpClientHandler()
        {
            AutomaticDecompression = System.Net.DecompressionMethods.None
        });

        private static string BaseUrl = Program.UserConfig.ServerEndpoint.TrimEnd('/') + '/';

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

            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + relativePath.Replace('\\', '/').Trim('/') + Utils.PackedExtension))
            {
                using (HttpResponseMessage res = client.SendAsync(req).Result)
                {
                    try
                    {

                        Stream stream = res.Content.ReadAsStreamAsync().Result;

                        using (FileStream fileStream = new FileStream(outPath, FileMode.OpenOrCreate, FileAccess.ReadWrite))
                        {
                            using (DeflateStream compressionStream = new DeflateStream(stream, CompressionMode.Decompress))
                            {
                                compressionStream.CopyTo(fileStream, 81920 * 4);
                            }
                        }
                    }
                    catch( Exception ex)
                    {
                        Console.WriteLine(AnsiColor.Red + "\nSomething went wrong while decoding data");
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
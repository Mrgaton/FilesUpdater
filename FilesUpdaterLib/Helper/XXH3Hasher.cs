using System;
using System.Buffers;
using System.IO;
using System.IO.Hashing;

namespace FilesUpdaterLib.Helper
{
    public static class XXH3Hasher
    {
        public const int BufferSize = 256 * 1024;

        public const long Seed = 99284874345879;
        public static ulong Hash(string filePath, long fileSize = -1)
        {
            long size = fileSize >= 0 ? fileSize : (File.Exists(filePath) ? new FileInfo(filePath).Length : -1);

            if (size >= 0 && size <= 4 * 1024 * 1024)
            {
                byte[] bytes = File.ReadAllBytes(filePath);
                return XxHash3.HashToUInt64(bytes, Seed);
            }

            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan | FileOptions.Asynchronous))
            {
                return Hash(fs);
            }
        }
        public static ulong Hash(byte[] buffer) => XxHash3.HashToUInt64(buffer, Seed);
        public static ulong Hash(Stream fs, bool keepOpen = true)
        {
            int readed = 0;
            var hasher = new XxHash3(Seed);

            byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);

            try
            {
                while ((readed = fs.Read(buffer.AsSpan(0, BufferSize))) > 0)
                {
                    hasher.Append(buffer.AsSpan(0, readed));
                }

                return hasher.GetCurrentHashAsUInt64();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);

                if (!keepOpen)
                {
                    fs.Dispose();
                }
            }
        }
    }
}

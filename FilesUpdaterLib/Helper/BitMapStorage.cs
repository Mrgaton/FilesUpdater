using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace FilesUpdaterLib.Helper
{
    public static class BitMapStorage
    {
        public static void SaveProgress(string filePath, int totalItems, IEnumerable<int> completedIndices)
        {
            int byteCount = (totalItems + 7) >>> 3;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(byteCount);

            try
            {
                Array.Clear(buffer, 0, byteCount);

                if (completedIndices is HashSet<int> hashSet)
                {
                    foreach (int index in hashSet)
                    {
                        if ((uint)index < (uint)totalItems)
                        {
                            buffer[index >>> 3] |= (byte)(1 << (index & 7));
                        }
                    }
                }
                else if (completedIndices is IList<int> list)
                {
                    int count = list.Count;
                    for (int i = 0; i < count; i++)
                    {
                        int index = list[i];
                        if ((uint)index < (uint)totalItems)
                        {
                            buffer[index >>> 3] |= (byte)(1 << (index & 7));
                        }
                    }
                }
                else
                {
                    foreach (int index in completedIndices)
                    {
                        if ((uint)index < (uint)totalItems)
                        {
                            buffer[index >>> 3] |= (byte)(1 << (index & 7));
                        }
                    }
                }

                SaveProgressRaw(filePath, buffer, byteCount);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        public static void SaveProgressRaw(string filePath, byte[] buffer, int length)
        {
            string tempPath = filePath + ".tmp";
            using (FileStream fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.SequentialScan))
            {
                fs.Write(buffer, 0, length);
            }
            File.Move(tempPath, filePath, overwrite: true);
        }

        public static HashSet<int> LoadIndices(string filePath)
        {
            if (!File.Exists(filePath))
                return new HashSet<int>();

            byte[] fileBytes = File.ReadAllBytes(filePath);
            int length = fileBytes.Length;
            int ulongCount = length / 8;

            int totalSetBits = 0;
            for (int i = 0; i < ulongCount; i++)
            {
                ulong word = Unsafe.ReadUnaligned<ulong>(ref fileBytes[i * 8]);
                totalSetBits += BitOperations.PopCount(word);
            }
            int processedBytes = ulongCount * 8;
            for (int i = processedBytes; i < length; i++)
            {
                totalSetBits += BitOperations.PopCount(fileBytes[i]);
            }

            HashSet<int> result = new HashSet<int>(totalSetBits);

            for (int i = 0; i < ulongCount; i++)
            {
                ulong currentWord = Unsafe.ReadUnaligned<ulong>(ref fileBytes[i * 8]);
                if (currentWord == 0) continue;

                int baseIndex = i * 64;
                while (currentWord != 0)
                {
                    int trailingZeros = BitOperations.TrailingZeroCount(currentWord);
                    result.Add(baseIndex + trailingZeros);
                    currentWord &= (currentWord - 1);
                }
            }

            for (int i = processedBytes; i < length; i++)
            {
                byte currentByte = fileBytes[i];
                if (currentByte == 0) continue;

                int baseIndex = i * 8;
                while (currentByte != 0)
                {
                    int trailingZeros = BitOperations.TrailingZeroCount(currentByte);
                    result.Add(baseIndex + trailingZeros);
                    currentByte &= (byte)(currentByte - 1);
                }
            }

            return result;
        }
    }
}

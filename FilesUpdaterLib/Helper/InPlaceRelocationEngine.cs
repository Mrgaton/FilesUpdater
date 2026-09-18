#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FilesUpdaterLib.Helper
{
    public readonly record struct ChunkMove(long SourceOffset, long TargetOffset, long Length);
    public readonly record struct ChunkWrite(long TargetOffset, ReadOnlyMemory<byte> Data);

    public static class InPlaceRelocationEngine
    {
        private const int DefaultBufferSize = 4 * 1024 * 1024;

        public static void Relocate(
            string filePath,
            ReadOnlySpan<ChunkMove> moves,
            ReadOnlySpan<ChunkWrite> newWrites,
            long newLength,
            int bufferSize = DefaultBufferSize)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            using var file = File.Open(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Relocate(file.SafeFileHandle, moves, newWrites, newLength, bufferSize);
        }

        public static void Relocate(
            SafeFileHandle handle,
            ReadOnlySpan<ChunkMove> moves,
            ReadOnlySpan<ChunkWrite> newWrites,
            long newLength,
            int bufferSize = DefaultBufferSize)
        {
            ArgumentNullException.ThrowIfNull(handle);
            if (newLength < 0) throw new ArgumentOutOfRangeException(nameof(newLength));

            long oldLength = RandomAccess.GetLength(handle);

            if (newLength > oldLength)
            {
                RandomAccess.SetLength(handle, newLength);
            }

            var activeMoves = new List<ChunkMove>(moves.Length);
            for (int i = 0; i < moves.Length; i++)
            {
                var m = moves[i];
                if (m.Length <= 0) continue;
                if (m.SourceOffset == m.TargetOffset) continue;
                activeMoves.Add(m);
            }

            int n = activeMoves.Count;
            if (n > 0)
            {
                var evacuated = new bool[n];
                var inDegree = new int[n];
                var adj = new List<int>[n];

                for (int i = 0; i < n; i++)
                {
                    adj[i] = [];
                }

                for (int i = 0; i < n; i++)
                {
                    var mi = activeMoves[i];
                    long dStart = mi.TargetOffset;
                    long dEnd = dStart + mi.Length;

                    if (Overlaps(dStart, mi.Length, mi.SourceOffset, mi.Length))
                    {
                        evacuated[i] = true;
                        continue;
                    }

                    for (int j = 0; j < n; j++)
                    {
                        if (i == j) continue;
                        var mj = activeMoves[j];
                        long sStart = mj.SourceOffset;
                        long sEnd = sStart + mj.Length;

                        if (Overlaps(dStart, mi.Length, sStart, mj.Length))
                        {
                            adj[j].Add(i);
                            inDegree[i]++;
                        }
                    }
                }

                var queue = new Queue<int>();
                for (int i = 0; i < n; i++)
                {
                    if (!evacuated[i] && inDegree[i] == 0)
                    {
                        queue.Enqueue(i);
                    }
                }

                var scheduledOrder = new List<int>(n);

                while (scheduledOrder.Count + CountTrue(evacuated) < n)
                {
                    if (queue.Count > 0)
                    {
                        int curr = queue.Dequeue();
                        scheduledOrder.Add(curr);

                        foreach (int next in adj[curr])
                        {
                            if (evacuated[next]) continue;
                            inDegree[next]--;
                            if (inDegree[next] == 0)
                            {
                                queue.Enqueue(next);
                            }
                        }
                    }
                    else
                    {
                        int candidate = -1;
                        int maxDeg = -1;

                        for (int i = 0; i < n; i++)
                        {
                            if (!evacuated[i] && inDegree[i] > maxDeg)
                            {
                                maxDeg = inDegree[i];
                                candidate = i;
                            }
                        }

                        if (candidate == -1) break;

                        evacuated[candidate] = true;

                        foreach (int next in adj[candidate])
                        {
                            if (evacuated[next]) continue;
                            inDegree[next]--;
                            if (inDegree[next] == 0)
                            {
                                queue.Enqueue(next);
                            }
                        }
                    }
                }

                var evacuatedBuffers = new Dictionary<int, byte[]>();
                try
                {
                    for (int i = 0; i < n; i++)
                    {
                        if (!evacuated[i]) continue;
                        var m = activeMoves[i];
                        byte[] buf = ArrayPool<byte>.Shared.Rent((int)m.Length);
                        ReadExact(handle, buf.AsSpan(0, (int)m.Length), m.SourceOffset);
                        evacuatedBuffers[i] = buf;
                    }

                    int bufLen = Math.Clamp(bufferSize, 4096, 16 * 1024 * 1024);
                    byte[] transferBuffer = ArrayPool<byte>.Shared.Rent(bufLen);
                    try
                    {
                        foreach (int idx in scheduledOrder)
                        {
                            var m = activeMoves[idx];
                            long remaining = m.Length;
                            long src = m.SourceOffset;
                            long dst = m.TargetOffset;

                            while (remaining > 0)
                            {
                                int toRead = (int)Math.Min(bufLen, remaining);
                                ReadExact(handle, transferBuffer.AsSpan(0, toRead), src);
                                RandomAccess.Write(handle, transferBuffer.AsSpan(0, toRead), dst);

                                src += toRead;
                                dst += toRead;
                                remaining -= toRead;
                            }
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(transferBuffer);
                    }

                    foreach (var (idx, buf) in evacuatedBuffers)
                    {
                        var m = activeMoves[idx];
                        RandomAccess.Write(handle, buf.AsSpan(0, (int)m.Length), m.TargetOffset);
                    }
                }
                finally
                {
                    foreach (var (_, buf) in evacuatedBuffers)
                    {
                        ArrayPool<byte>.Shared.Return(buf);
                    }
                }
            }

            for (int i = 0; i < newWrites.Length; i++)
            {
                var w = newWrites[i];
                if (w.Data.Length == 0) continue;
                RandomAccess.Write(handle, w.Data.Span, w.TargetOffset);
            }

            if (newLength < oldLength)
            {
                RandomAccess.SetLength(handle, newLength);
            }
        }

        private static bool Overlaps(long aStart, long aLen, long bStart, long bLen)
        {
            return aStart < bStart + bLen && bStart < aStart + aLen;
        }

        private static int CountTrue(bool[] array)
        {
            int count = 0;
            for (int i = 0; i < array.Length; i++)
            {
                if (array[i]) count++;
            }
            return count;
        }

        private static void ReadExact(SafeFileHandle handle, Span<byte> buffer, long offset)
        {
            while (!buffer.IsEmpty)
            {
                int read = RandomAccess.Read(handle, buffer, offset);
                if (read == 0) throw new EndOfStreamException();
                buffer = buffer.Slice(read);
                offset += read;
            }
        }
    }
}

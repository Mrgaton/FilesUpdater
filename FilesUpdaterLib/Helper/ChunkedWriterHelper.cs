using Microsoft.Extensions.Logging;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace FilesUpdaterLib.Helper
{
    internal class ChunkedWriterHelper : IDisposable
    {
        private Stream _stream;
        private int _chunks;
        private long _chunkSize;
        private const long MemoryLimit = 256 * 1024 * 1024;
        private int _channelCapacity;
        private HashSet<int> _pendingChunks;
        private string _progressPath;
        private  Channel<ChunkPayload> _channel;
        private bool _disposed;
        private bool _leaveOpen;
        public readonly record struct ChunkPayload(int Index, long Offset, byte[] Buffer, int Length, long ChunkLength);
        public ChunkedWriterHelper(Stream stream, string progressPath, HashSet<int> pendingChunks, long chunkSize, long totalSize, bool leaveOpen = false)
        {
            _stream = stream;
            _progressPath = progressPath;
            _chunks = (int)Math.Ceiling((double)totalSize / chunkSize);
            _chunkSize = chunkSize;
            _pendingChunks = pendingChunks;
            _channelCapacity = Math.Max((int)(MemoryLimit / chunkSize), 1);
            _leaveOpen = leaveOpen;

            _channel = Channel.CreateBounded<ChunkPayload>(new BoundedChannelOptions(_channelCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            });
        }

        public async Task WriteChunk(ChunkPayload cp )
        {
            ThrowIfDisposed();

            await _channel.Writer.WriteAsync(cp);
        }
        public async Task StartWriter(Task downloaderTask, CancellationToken ct = default)
        {
            ThrowIfDisposed();

            if (downloaderTask is null)
                throw new ArgumentNullException(nameof(downloaderTask));

            await foreach (ChunkPayload chunk in _channel.Reader.ReadAllAsync(ct))
            {
                try
                {
                    _stream.Seek((chunk.Index * _chunkSize) + chunk.Offset, SeekOrigin.Begin);
                    await _stream.WriteAsync(chunk.Buffer.AsMemory(0, chunk.Length), ct);

                    if (chunk.Offset + chunk.Length >= chunk.ChunkLength)
                    {
                        await _stream.FlushAsync();
                        _pendingChunks.Remove(chunk.Index);
                        BitMapStorage.SaveProgress(_progressPath, _chunks, _pendingChunks);
                    }
                }

                finally
                {
                    ArrayPool<byte>.Shared.Return(chunk.Buffer);
                }
            }
        }
        public void Complete() => _channel.Writer.TryComplete();

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (!_leaveOpen)
                _stream.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;

            if (!_leaveOpen)
            {
                if (_stream is IAsyncDisposable asyncDisposable)
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                else
                    _stream.Dispose();
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(ChunkedWriterHelper));
        }
    }
}

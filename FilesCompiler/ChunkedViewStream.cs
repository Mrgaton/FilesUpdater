using System;
using System.IO;

namespace FilesCompiler
{
    public class ChunkedViewStream : Stream
    {
        private readonly Stream _rootStream;
        private readonly long _absoluteStart;
        private readonly long _effectiveLength;
        private readonly bool _leaveOpen;
        private long _localPos;

        public ChunkedViewStream(Stream rootStream, long chunkIndex, long chunkSizeBytes, bool leaveOpen = true)
        {
            if (rootStream == null) throw new ArgumentNullException(nameof(rootStream));
            if (!rootStream.CanSeek) throw new ArgumentException("Root stream must support Seeking.", nameof(rootStream));
            if (chunkIndex < 0) throw new ArgumentOutOfRangeException(nameof(chunkIndex), "Chunk index cannot be negative.");
            if (chunkSizeBytes <= 0) throw new ArgumentOutOfRangeException(nameof(chunkSizeBytes), "Chunk size must be positive.");

            _rootStream = rootStream;
            _absoluteStart = chunkIndex * chunkSizeBytes;
            _localPos = 0;
            _leaveOpen = leaveOpen;

            long rootLength = rootStream.Length;
            if (_absoluteStart >= rootLength)
            {
                _effectiveLength = 0;
            }
            else
            {
                _effectiveLength = Math.Min(chunkSizeBytes, rootLength - _absoluteStart);
            }
        }

        public override bool CanRead => _rootStream.CanRead;
        public override bool CanSeek => _rootStream.CanSeek;
        public override bool CanWrite => _rootStream.CanWrite;
        public override long Length => _effectiveLength;

        public override long Position
        {
            get => _localPos;
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(value), "Position cannot be negative.");
                if (value > _effectiveLength) value = _effectiveLength;
                _localPos = value;
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            if (_localPos >= _effectiveLength) return 0;

            long remaining = _effectiveLength - _localPos;
            int bytesToRead = (int)Math.Min(buffer.Length, remaining);

            lock (_rootStream)
            {
                _rootStream.Seek(_absoluteStart + _localPos, SeekOrigin.Begin);
                int bytesRead = _rootStream.Read(buffer.Slice(0, bytesToRead));
                _localPos += bytesRead;
                return bytesRead;
            }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Write(buffer.AsSpan(offset, count));
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_localPos >= _effectiveLength)
                throw new IOException("Cannot write past the end of the chunk.");

            long remaining = _effectiveLength - _localPos;
            int bytesToWrite = (int)Math.Min(buffer.Length, remaining);

            lock (_rootStream)
            {
                _rootStream.Seek(_absoluteStart + _localPos, SeekOrigin.Begin);
                _rootStream.Write(buffer.Slice(0, bytesToWrite));
                _localPos += bytesToWrite;
            }
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long newPos;
            switch (origin)
            {
                case SeekOrigin.Begin:
                    newPos = offset;
                    break;
                case SeekOrigin.Current:
                    newPos = _localPos + offset;
                    break;
                case SeekOrigin.End:
                    newPos = _effectiveLength + offset;
                    break;
                default:
                    throw new ArgumentException("Invalid SeekOrigin");
            }

            Position = newPos;
            return _localPos;
        }

        public override void Flush()
        {
            lock (_rootStream)
            {
                _rootStream.Flush();
            }
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException("Resizing a specific chunk view is not supported. Size is fixed.");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_leaveOpen)
            {
                _rootStream.Close();
            }

            base.Dispose(disposing);
        }
    }
}

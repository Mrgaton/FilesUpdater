using System;
using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FilesUpdaterLib.Helper
{
    public static partial class FileBlockEngine
    {
        public const int SectorSize = 4096;
        private const int DefaultBufferSize = 4 * 1024 * 1024;

        private const int FALLOC_FL_KEEP_SIZE = 0x01;
        private const int FALLOC_FL_PUNCH_HOLE = 0x02;
        private const int FALLOC_FL_COLLAPSE_RANGE = 0x08;
        private const int FALLOC_FL_ZERO_RANGE = 0x10;
        private const int FALLOC_FL_INSERT_RANGE = 0x20;

        private const uint FSCTL_DUPLICATE_EXTENTS_TO_FILE = 0x00098344;
        private const uint FSCTL_SET_SPARSE = 0x000900C4;
        private const uint FSCTL_SET_ZERO_DATA = 0x000980C8;

        [StructLayout(LayoutKind.Sequential)]
        private struct DUPLICATE_EXTENTS_DATA
        {
            public IntPtr FileHandle;
            public long SourceFileOffset;
            public long TargetFileOffset;
            public long ByteCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FILE_ZERO_DATA_INFORMATION
        {
            public long FileOffset;
            public long BeyondFinalZero;
        }

        [LibraryImport("libc", EntryPoint = "fallocate", SetLastError = true)]
        private static partial int LinuxFallocate(int fd, int mode, long offset, long len);

        [LibraryImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            in DUPLICATE_EXTENTS_DATA lpInBuffer,
            int nInBufferSize,
            IntPtr lpOutBuffer,
            int nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [LibraryImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool DeviceIoControlZero(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            in FILE_ZERO_DATA_INFORMATION lpInBuffer,
            int nInBufferSize,
            IntPtr lpOutBuffer,
            int nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [LibraryImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool DeviceIoControlNoBuffer(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            int nInBufferSize,
            IntPtr lpOutBuffer,
            int nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        public static bool IsAligned(long offset, long length, int alignment = SectorSize)
        {
            return (offset % alignment == 0) && (length % alignment == 0);
        }

        public static void InsertRange(string filePath, long offset, long length, int bufferSize = DefaultBufferSize)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            using var file = File.Open(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            InsertRange(file.SafeFileHandle, offset, length, bufferSize);
        }

        public static void InsertRange(SafeFileHandle handle, long offset, long length, int bufferSize = DefaultBufferSize)
        {
            ArgumentNullException.ThrowIfNull(handle);
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (length <= 0) throw new ArgumentOutOfRangeException(nameof(length));

            long oldLength = RandomAccess.GetLength(handle);
            if (offset > oldLength) throw new ArgumentOutOfRangeException(nameof(offset));

            if (OperatingSystem.IsLinux() && IsAligned(offset, length))
            {
                int fd = handle.DangerousGetHandle().ToInt32();
                if (LinuxFallocate(fd, FALLOC_FL_INSERT_RANGE, offset, length) == 0)
                {
                    return;
                }
            }

            long newLength = oldLength + length;
            RandomAccess.SetLength(handle, newLength);

            long remaining = oldLength - offset;
            if (remaining == 0)
            {
                return;
            }

            int bufLen = Math.Clamp(bufferSize, SectorSize, 16 * 1024 * 1024);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(bufLen);

            try
            {
                while (remaining > 0)
                {
                    int toRead = (int)Math.Min(bufLen, remaining);
                    long readOffset = offset + remaining - toRead;
                    long writeOffset = readOffset + length;

                    ReadExact(handle, buffer.AsSpan(0, toRead), readOffset);
                    RandomAccess.Write(handle, buffer.AsSpan(0, toRead), writeOffset);

                    remaining -= toRead;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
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

        public static void CollapseRange(string filePath, long offset, long length, int bufferSize = DefaultBufferSize)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            using var file = File.Open(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            CollapseRange(file.SafeFileHandle, offset, length, bufferSize);
        }

        public static void CollapseRange(SafeFileHandle handle, long offset, long length, int bufferSize = DefaultBufferSize)
        {
            ArgumentNullException.ThrowIfNull(handle);
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (length <= 0) throw new ArgumentOutOfRangeException(nameof(length));

            long oldLength = RandomAccess.GetLength(handle);
            if (offset + length > oldLength) throw new ArgumentOutOfRangeException(nameof(length));

            if (OperatingSystem.IsLinux() && IsAligned(offset, length))
            {
                int fd = handle.DangerousGetHandle().ToInt32();
                if (LinuxFallocate(fd, FALLOC_FL_COLLAPSE_RANGE, offset, length) == 0)
                {
                    return;
                }
            }

            long remaining = oldLength - (offset + length);
            long newLength = oldLength - length;

            if (remaining > 0)
            {
                int bufLen = Math.Clamp(bufferSize, SectorSize, 16 * 1024 * 1024);
                byte[] buffer = ArrayPool<byte>.Shared.Rent(bufLen);

                try
                {
                    long currentReadOffset = offset + length;
                    long currentWriteOffset = offset;

                    while (remaining > 0)
                    {
                        int toRead = (int)Math.Min(bufLen, remaining);

                        ReadExact(handle, buffer.AsSpan(0, toRead), currentReadOffset);
                        RandomAccess.Write(handle, buffer.AsSpan(0, toRead), currentWriteOffset);

                        currentReadOffset += toRead;
                        currentWriteOffset += toRead;
                        remaining -= toRead;
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }

            RandomAccess.SetLength(handle, newLength);
        }

        public static bool ZeroRange(SafeFileHandle handle, long offset, long length)
        {
            ArgumentNullException.ThrowIfNull(handle);
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (length <= 0) throw new ArgumentOutOfRangeException(nameof(length));

            if (OperatingSystem.IsLinux())
            {
                int fd = handle.DangerousGetHandle().ToInt32();
                if (LinuxFallocate(fd, FALLOC_FL_ZERO_RANGE, offset, length) == 0)
                {
                    return true;
                }
                if (LinuxFallocate(fd, FALLOC_FL_PUNCH_HOLE | FALLOC_FL_KEEP_SIZE, offset, length) == 0)
                {
                    return true;
                }
            }
            else if (OperatingSystem.IsWindows() && IsAligned(offset, length))
            {
                DeviceIoControlNoBuffer(handle, FSCTL_SET_SPARSE, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);

                var zeroInfo = new FILE_ZERO_DATA_INFORMATION
                {
                    FileOffset = offset,
                    BeyondFinalZero = offset + length
                };

                if (DeviceIoControlZero(handle, FSCTL_SET_ZERO_DATA, in zeroInfo, Marshal.SizeOf<FILE_ZERO_DATA_INFORMATION>(), IntPtr.Zero, 0, out _, IntPtr.Zero))
                {
                    return true;
                }
            }

            byte[] zeros = ArrayPool<byte>.Shared.Rent(DefaultBufferSize);
            Array.Clear(zeros, 0, zeros.Length);

            try
            {
                long remaining = length;
                long curOffset = offset;
                while (remaining > 0)
                {
                    int toWrite = (int)Math.Min(zeros.Length, remaining);
                    RandomAccess.Write(handle, zeros.AsSpan(0, toWrite), curOffset);
                    curOffset += toWrite;
                    remaining -= toWrite;
                }
                return true;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(zeros);
            }
        }

        public static bool DuplicateExtents(SafeFileHandle sourceHandle, long sourceOffset, SafeFileHandle targetHandle, long targetOffset, long length)
        {
            ArgumentNullException.ThrowIfNull(sourceHandle);
            ArgumentNullException.ThrowIfNull(targetHandle);
            if (sourceOffset < 0 || targetOffset < 0 || length <= 0) return false;

            if (OperatingSystem.IsWindows() && IsAligned(sourceOffset, length) && IsAligned(targetOffset, length))
            {
                var extents = new DUPLICATE_EXTENTS_DATA
                {
                    FileHandle = sourceHandle.DangerousGetHandle(),
                    SourceFileOffset = sourceOffset,
                    TargetFileOffset = targetOffset,
                    ByteCount = length
                };

                if (DeviceIoControl(targetHandle, FSCTL_DUPLICATE_EXTENTS_TO_FILE, in extents, Marshal.SizeOf<DUPLICATE_EXTENTS_DATA>(), IntPtr.Zero, 0, out _, IntPtr.Zero))
                {
                    return true;
                }
            }

            return false;
        }
    }
}

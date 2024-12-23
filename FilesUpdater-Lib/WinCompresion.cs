using System;
using System.IO;
using System.Runtime.InteropServices;

namespace FilesUpdater_Lib
{
    internal class WinCompresion
    {
        [DllImport("WofUtil.dll")]
        private static extern int WofSetFileDataLocation(
            IntPtr FileHandle,
            ulong Provider,
            IntPtr ExternalFileInfo,
            ulong Length
        );

        public enum CompressionAlgorithm
        {
            XPRESS4K = 0,
            XPRESS8K = 1,
            XPRESS16K = 2,
            LZX = 3,
        }

        public struct WOF_FILE_COMPRESSION_INFO_V1
        {
            public CompressionAlgorithm Algorithm;
            public ulong Flags;
        }

        private const ulong WOF_PROVIDER_WIM = 2;

        public static int WOFCompressFile(string path, CompressionAlgorithm alg = CompressionAlgorithm.LZX)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                IntPtr hFile = fs.SafeFileHandle.DangerousGetHandle();

                return WOFCompressFile(hFile, alg);
            }
        }

        public static int WOFCompressFile(IntPtr hFile, CompressionAlgorithm alg)
        {
            WOF_FILE_COMPRESSION_INFO_V1 externalFileInfo = new WOF_FILE_COMPRESSION_INFO_V1
            {
                Algorithm = alg,
                Flags = 0
            };

            IntPtr externalFileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf(externalFileInfo));
            Marshal.StructureToPtr(externalFileInfo, externalFileInfoPtr, false);

            try
            {
                int res = WofSetFileDataLocation(hFile, WOF_PROVIDER_WIM, externalFileInfoPtr, (ulong)Marshal.SizeOf(externalFileInfo));

                if (res != 0)
                {
                    //Console.WriteLine("WofSetFileDataLocation returned " + res);

                    //throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                }

                Marshal.FreeHGlobal(hFile);

                return res;
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.ToString());
                return -1;
            }
            finally
            {
                if (externalFileInfoPtr != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(externalFileInfoPtr);
                }
            }
        }
    }
}
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FilesCompiler
{
    [SupportedOSPlatform("windows")]
    internal static class IconExtractor
    {
        private static readonly IntPtr RT_ICON = (IntPtr)3;
        private static readonly IntPtr RT_GROUP_ICON = (IntPtr)14;
        private const uint LOAD_LIBRARY_AS_DATAFILE = 0x00000002;
        private const uint LOAD_LIBRARY_AS_IMAGE_RESOURCE = 0x00000020;

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct GRPICONDIR
        {
            public ushort idReserved;
            public ushort idType;
            public ushort idCount;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct GRPICONDIRENTRY
        {
            public byte bWidth;
            public byte bHeight;
            public byte bColorCount;
            public byte bReserved;
            public ushort wPlanes;
            public ushort wBitCount;
            public uint dwBytesInRes;
            public ushort nID;
        }

        private struct ICONDIRENTRY
        {
            public byte bWidth;
            public byte bHeight;
            public byte bColorCount;
            public byte bReserved;
            public ushort wPlanes;
            public ushort wBitCount;
            public uint dwBytesInRes;
            public uint dwImageOffset;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern IntPtr LoadLibraryEx(string lpFileName, IntPtr hFile, uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr hModule);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr FindResource(IntPtr hModule, IntPtr lpName, IntPtr lpType);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LoadResource(IntPtr hModule, IntPtr hResInfo);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LockResource(IntPtr hResData);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint SizeofResource(IntPtr hModule, IntPtr hResInfo);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        private static extern bool EnumResourceNames(IntPtr hModule, IntPtr lpszType, EnumResNameProc lpEnumFunc, IntPtr lParam);

        private delegate bool EnumResNameProc(IntPtr hModule, IntPtr lpszType, IntPtr lpszName, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern uint PrivateExtractIcons(
            string lpszFile,
            int nIconIndex,
            int cxIcon,
            int cyIcon,
            IntPtr[] phicon,
            uint[] piconid,
            uint nIcons,
            uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public static byte[]? ExtractBestIconBytes(string exePath)
        {
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                return null;

            try
            {
                IntPtr hMod = LoadLibraryEx(exePath, IntPtr.Zero, LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE);
                if (hMod != IntPtr.Zero)
                {
                    try
                    {
                        List<byte[]> extractedIcoFiles = [];
                        List<int> maxResolutions = [];

                        EnumResNameProc proc = (h, t, name, lparam) =>
                        {
                            try
                            {
                                byte[]? icoBytes = ExtractGroupIconAsIcoFile(hMod, name, out int maxRes);
                                if (icoBytes != null && icoBytes.Length > 0)
                                {
                                    extractedIcoFiles.Add(icoBytes);
                                    maxResolutions.Add(maxRes);
                                }
                            }
                            catch { }

                            return true;
                        };

                        EnumResourceNames(hMod, RT_GROUP_ICON, proc, IntPtr.Zero);

                        if (extractedIcoFiles.Count > 0)
                        {
                            int bestIndex = 0;
                            int highestRes = -1;
                            for (int i = 0; i < extractedIcoFiles.Count; i++)
                            {
                                if (maxResolutions[i] > highestRes)
                                {
                                    highestRes = maxResolutions[i];
                                    bestIndex = i;
                                }
                            }

                            return extractedIcoFiles[bestIndex];
                        }
                    }
                    finally
                    {
                        FreeLibrary(hMod);
                    }
                }
            }
            catch { }

            try
            {
                IntPtr[] phicon = new IntPtr[1];
                uint[] piconid = new uint[1];
                uint count = PrivateExtractIcons(exePath, 0, 256, 256, phicon, piconid, 1, 0);
                if (count > 0 && phicon[0] != IntPtr.Zero)
                {
                    try
                    {
                        using var ico = Icon.FromHandle(phicon[0]);
                        using var ms = new MemoryStream();
                        ico.Save(ms);
                        return ms.ToArray();
                    }
                    finally
                    {
                        DestroyIcon(phicon[0]);
                    }
                }
            }
            catch { }

            try
            {
                using var assocIcon = Icon.ExtractAssociatedIcon(exePath);
                if (assocIcon != null)
                {
                    using var ms = new MemoryStream();
                    assocIcon.Save(ms);
                    return ms.ToArray();
                }
            }
            catch { }

            return null;
        }

        private static byte[]? ExtractGroupIconAsIcoFile(IntPtr hMod, IntPtr groupName, out int maxResolution)
        {
            maxResolution = 0;
            IntPtr hResInfo = FindResource(hMod, groupName, RT_GROUP_ICON);
            if (hResInfo == IntPtr.Zero)
                return null;

            IntPtr hResData = LoadResource(hMod, hResInfo);
            if (hResData == IntPtr.Zero)
                return null;

            IntPtr pDir = LockResource(hResData);
            if (pDir == IntPtr.Zero)
                return null;

            var dir = Marshal.PtrToStructure<GRPICONDIR>(pDir);
            if (dir.idCount <= 0)
                return null;

            int entrySz = Marshal.SizeOf<GRPICONDIRENTRY>();
            List<GRPICONDIRENTRY> grpEntries = [];

            for (int i = 0; i < dir.idCount; i++)
            {
                IntPtr entPtr = IntPtr.Add(pDir, Marshal.SizeOf<GRPICONDIR>() + i * entrySz);
                var entry = Marshal.PtrToStructure<GRPICONDIRENTRY>(entPtr);
                grpEntries.Add(entry);

                int w = (entry.bWidth == 0) ? 256 : entry.bWidth;
                int h = (entry.bHeight == 0) ? 256 : entry.bHeight;
                if (w * h > maxResolution)
                {
                    maxResolution = w * h;
                }
            }

            List<byte[]> imageBuffers = [];
            List<ICONDIRENTRY> icoEntries = [];

            uint headerSize = (uint)(6 + (16 * grpEntries.Count));
            uint currentImageOffset = headerSize;

            foreach (var grpEntry in grpEntries)
            {
                IntPtr hIconRes = FindResource(hMod, (IntPtr)grpEntry.nID, RT_ICON);
                if (hIconRes == IntPtr.Zero)
                    return null;

                IntPtr hIconData = LoadResource(hMod, hIconRes);
                if (hIconData == IntPtr.Zero)
                    return null;

                IntPtr pBits = LockResource(hIconData);
                if (pBits == IntPtr.Zero)
                    return null;

                uint size = (grpEntry.dwBytesInRes > 0) ? grpEntry.dwBytesInRes : SizeofResource(hMod, hIconRes);
                if (size == 0)
                    return null;

                byte[] imageBytes = new byte[size];
                Marshal.Copy(pBits, imageBytes, 0, (int)size);
                imageBuffers.Add(imageBytes);

                icoEntries.Add(new ICONDIRENTRY
                {
                    bWidth = grpEntry.bWidth,
                    bHeight = grpEntry.bHeight,
                    bColorCount = grpEntry.bColorCount,
                    bReserved = grpEntry.bReserved,
                    wPlanes = grpEntry.wPlanes,
                    wBitCount = grpEntry.wBitCount,
                    dwBytesInRes = size,
                    dwImageOffset = currentImageOffset
                });

                currentImageOffset += size;
            }

            using var ms = new MemoryStream((int)currentImageOffset);
            using var bw = new BinaryWriter(ms);

            bw.Write((ushort)0);
            bw.Write((ushort)1);
            bw.Write((ushort)icoEntries.Count);

            foreach (var entry in icoEntries)
            {
                bw.Write(entry.bWidth);
                bw.Write(entry.bHeight);
                bw.Write(entry.bColorCount);
                bw.Write(entry.bReserved);
                bw.Write(entry.wPlanes);
                bw.Write(entry.wBitCount);
                bw.Write(entry.dwBytesInRes);
                bw.Write(entry.dwImageOffset);
            }

            foreach (var buffer in imageBuffers)
            {
                bw.Write(buffer);
            }

            bw.Flush();
            return ms.ToArray();
        }
    }
}

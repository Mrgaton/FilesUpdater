using System.Drawing;
using System.Runtime.InteropServices;

namespace FilesCompiler
{
    internal static class IconExtractor
    {
        // Resource types
        static readonly IntPtr RT_GROUP_ICON = (IntPtr)14;
        static readonly IntPtr RT_ICON = (IntPtr)3;
        const uint LOAD_LIBRARY_AS_DATAFILE = 0x00000002;

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        struct GRPICONDIR
        {
            public short reserved;   // must be 0
            public short type;       // 1 for icons
            public short count;      // number of entries
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct GRPICONDIRENTRY
        {
            public byte width;
            public byte height;
            public byte colorCount;
            public byte reserved;
            public short planes;
            public short bitCount;
            public int bytesInRes;
            public short id;         // resource ID (MAKEINTRESOURCE)
        }

        // P/Invoke
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        static extern IntPtr LoadLibraryEx(string lpFileName, IntPtr hFile, uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool FreeLibrary(IntPtr hModule);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        static extern IntPtr FindResource(IntPtr hModule, IntPtr lpName, IntPtr lpType);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr LoadResource(IntPtr hModule, IntPtr hResInfo);

        [DllImport("kernel32.dll")]
        static extern IntPtr LockResource(IntPtr hResData);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint SizeofResource(IntPtr hModule, IntPtr hResInfo);

        [DllImport("user32.dll")]
        static extern IntPtr CreateIconFromResourceEx(IntPtr presbits, uint cb, bool fIcon, uint version, int cxDesired, int cyDesired, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        static extern bool EnumResourceNames(IntPtr hModule, IntPtr lpszType, EnumResNameProc lpEnumFunc, IntPtr lParam);

        delegate bool EnumResNameProc(IntPtr hModule, IntPtr lpszType, IntPtr lpszName, IntPtr lParam);

        public static List<Icon> ExtractAll(string exePath, int desiredSize = 256)
        {
            List<Icon> output = [];

            IntPtr hMod = LoadLibraryEx(exePath, IntPtr.Zero, LOAD_LIBRARY_AS_DATAFILE);

            if (hMod == IntPtr.Zero)
                return output;

            try
            {
                EnumResNameProc proc = (h, t, name, lparam) =>
                {
                    try
                    {
                        IntPtr hResInfo = FindResource(hMod, name, RT_GROUP_ICON);

                        if (hResInfo == IntPtr.Zero)
                            return true;

                        IntPtr hResData = LoadResource(hMod, hResInfo);

                        if (hResData == IntPtr.Zero)
                            return true;

                        IntPtr pDir = LockResource(hResData);

                        if (pDir == IntPtr.Zero)
                            return true;

                        var dir = Marshal.PtrToStructure<GRPICONDIR>(pDir);

                        if (dir.count <= 0)
                            return true;

                        int entrySz = Marshal.SizeOf<GRPICONDIRENTRY>();
                        GRPICONDIRENTRY best = default;
                        long bestArea = -1;

                        for (int i = 0; i < dir.count; i++)
                        {
                            IntPtr entPtr = IntPtr.Add(pDir, Marshal.SizeOf<GRPICONDIR>() + i * entrySz);
                            var entry = Marshal.PtrToStructure<GRPICONDIRENTRY>(entPtr);

                            int w = (entry.width == 0) ? 256 : entry.width;
                            int hgt = (entry.height == 0) ? 256 : entry.height;
                            long area = (long)w * hgt;

                            if (bestArea < area || (bestArea == area && entry.bitCount > best.bitCount))
                            {
                                best = entry;
                                bestArea = area;
                            }
                        }

                        if (best.id == 0)
                            return true;

                        IntPtr hIconRes = FindResource(hMod, (IntPtr)best.id, RT_ICON);

                        if (hIconRes == IntPtr.Zero)
                            return true;

                        IntPtr hIconData = LoadResource(hMod, hIconRes);

                        if (hIconData == IntPtr.Zero)
                            return true;

                        IntPtr pBits = LockResource(hIconData);

                        if (pBits == IntPtr.Zero)
                            return true;

                        uint size = (best.bytesInRes > 0) ? (uint)best.bytesInRes : SizeofResource(hMod, hIconRes);

                        if (size == 0)
                            return true;

                        IntPtr hIcon = CreateIconFromResourceEx(pBits, size, true, 0x00030000, desiredSize, desiredSize, 0);

                        if (hIcon != IntPtr.Zero)
                        {
                            using (Icon temp = Icon.FromHandle(hIcon))
                            {
                                var ico = (Icon)temp.Clone();

                                output.Add(ico);
                            }

                            DestroyIcon(hIcon);
                        }
                    }
                    catch
                    {
                        // swallow errors for this entry and continue enumeration
                    }

                    return true; // continue
                };

                EnumResourceNames(hMod, RT_GROUP_ICON, proc, IntPtr.Zero);
            }
            finally
            {
                FreeLibrary(hMod);
            }

            return output;
        }
    }
}


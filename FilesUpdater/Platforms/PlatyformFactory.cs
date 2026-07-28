using System;
using System.Runtime.InteropServices;

namespace FilesUpdater.Platforms;

public static class PlatformFactory
{
    private static IPlatformService? _instance;

    public static IPlatformService Current => _instance ??= Create();

    public static IPlatformService Service => Current;

    public static IPlatformService GetPlatformService() => Current;

    private static IPlatformService Create()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return new WindowsPlatformService();

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            return new LinuxPlatformService();

        throw new PlatformNotSupportedException(
            RuntimeInformation.OSDescription);
    }
}
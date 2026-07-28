using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading.Tasks;
using Microsoft.Win32;
using ShellLink;

namespace FilesUpdater.Platforms;

public sealed class WindowsPlatformService : IPlatformService
{
    public bool IsAdministrator()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        WindowsPrincipal principal = new(identity);

        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public bool IsRuntimeInstalled(string version)
    {
        string? output = RunCommand("dotnet", "--list-runtimes");

        if (string.IsNullOrWhiteSpace(output))
            return false;

        return output.Contains($"Microsoft.NETCore.App {version}")
            && output.Contains($"Microsoft.WindowsDesktop.App {version}");
    }

    public async Task InstallRuntimeAsync(string version)
    {
        await Task.Run(() =>
        {
            if (RunCommand("winget", "-v") == null)
            {
                string powershellScript = "Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force; Install-PackageProvider -Name NuGet -Force | Out-Null; Install-Module -Name Microsoft.WinGet.Client -Force -Repository PSGallery | Out-Null; Repair-WinGetPackageManager;";
                RunCommand("powershell.exe", $"-NoProfile -NoLogo -ExecutionPolicy Bypass -Command \"{powershellScript}\"", false);
            }

            RunCommand("winget", $"install --id Microsoft.DotNet.DesktopRuntime.{version.Split('.')[0]} -e --accept-source-agreements", false);
        });
    }

    public void RegisterApplication(
        string appName,
        string executable,
        string updaterExecutable)
    {
        string keyName =
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + appName;

        RegistryKey? key = null;
        try
        {
            if (IsAdministrator())
            {
                key = Registry.LocalMachine.CreateSubKey(keyName);
            }
        }
        catch { }

        try
        {
            key ??= Registry.CurrentUser.CreateSubKey(keyName);
        }
        catch { }

        if (key != null)
        {
            using (key)
            {
                key.SetValue("DisplayName", appName);
                key.SetValue("Publisher", "TnfCorp");
                key.SetValue("DisplayIcon", executable);
                key.SetValue("InstallLocation", Path.GetDirectoryName(executable) ?? string.Empty);
                key.SetValue("UninstallString", $"\"{updaterExecutable}\" uninstall");
            }
        }
    }

    public void UnregisterApplication(string appName)
    {
        string keyName =
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + appName;

        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyName, false);
        }
        catch { }

        try
        {
            if (IsAdministrator())
            {
                Registry.LocalMachine.DeleteSubKeyTree(keyName, false);
            }
        }
        catch { }
    }

    public void CreateShortcut(
        string appName,
        string executable,
        string? icon = null)
    {
        string startMenu = GetApplicationsFolder();

        Directory.CreateDirectory(startMenu);

        string fileName = appName.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
            ? appName
            : appName + ".lnk";

        string shortcut = Path.Combine(startMenu, fileName);

        var shellLink = Shortcut.CreateShortcut(executable);

        shellLink.StringData ??= new ShellLink.Structures.StringData();

        string? workingDir = Path.GetDirectoryName(executable);
        if (!string.IsNullOrWhiteSpace(workingDir))
            shellLink.StringData.WorkingDir = workingDir;

        if (!string.IsNullOrWhiteSpace(icon))
            shellLink.StringData.IconLocation = icon;

        shellLink.WriteToFile(shortcut);
    }

    public void Launch(
        string executable,
        string? arguments = null,
        string? workingDirectory = null)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = executable,
            Arguments = arguments ?? string.Empty,
            WorkingDirectory = workingDirectory ?? Path.GetDirectoryName(executable) ?? string.Empty,
            UseShellExecute = false
        });
    }

    public void RemoveOnReboot(string path)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            MoveFileEx(path, null, MoveFileFlags.MOVEFILE_DELAY_UNTIL_REBOOT);
        }
    }

    public void RemoveRecursive(string path)
    {
        if (File.Exists(path))
        {
            TryDelete(path);
            return;
        }

        if (!Directory.Exists(path))
            return;

        foreach (string dir in Directory.GetDirectories(path))
            RemoveRecursive(dir);

        bool failed = false;

        foreach (string file in Directory.GetFiles(path))
        {
            try
            {
                File.Delete(file);
            }
            catch
            {
                RemoveOnReboot(file);
                failed = true;
            }
        }

        try
        {
            if (!failed)
                Directory.Delete(path, true);
            else
                RemoveOnReboot(path);
        }
        catch
        {
            RemoveOnReboot(path);
        }
    }

    public string GetExecutableName(string projectName)
    {
        return projectName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? projectName
            : projectName + ".exe";
    }

    public string GetApplicationsFolder()
    {
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (string.IsNullOrEmpty(folder))
        {
            folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Windows", "Start Menu", "Programs");
        }
        return folder;
    }

    public string GetConfigFolder()
    {
        return Environment.GetFolderPath(
            Environment.SpecialFolder.ApplicationData);
    }

    public string GetDataFolder()
    {
        return Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                MoveFileEx(file, null, MoveFileFlags.MOVEFILE_DELAY_UNTIL_REBOOT);
            }
        }
    }

    private static string? RunCommand(
        string file,
        string args,
        bool readOutput = true)
    {
        try
        {
            using Process process = new();

            process.StartInfo = new ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                RedirectStandardOutput = readOutput,
                RedirectStandardError = readOutput,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            process.Start();

            string? output = readOutput
                ? process.StandardOutput.ReadToEnd()
                : null;

            process.WaitForExit();

            return output;
        }
        catch
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool MoveFileEx(
        string lpExistingFileName,
        string? lpNewFileName,
        MoveFileFlags dwFlags);

    [Flags]
    private enum MoveFileFlags
    {
        MOVEFILE_REPLACE_EXISTING = 0x1,
        MOVEFILE_COPY_ALLOWED = 0x2,
        MOVEFILE_DELAY_UNTIL_REBOOT = 0x4,
        MOVEFILE_WRITE_THROUGH = 0x8,
        MOVEFILE_CREATE_HARDLINK = 0x10,
        MOVEFILE_FAIL_IF_NOT_TRACKABLE = 0x20
    }
}
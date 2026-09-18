using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace FilesUpdater.Platforms;

public sealed class LinuxPlatformService : IPlatformService
{
    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint geteuid();

    public bool IsAdministrator()
    {
        try
        {
            return geteuid() == 0;
        }
        catch
        {
            return Environment.UserName == "root";
        }
    }

    public bool IsRuntimeInstalled(string version)
    {
        string? output = RunCommand("dotnet", "--list-runtimes");

        if (string.IsNullOrWhiteSpace(output))
            return false;

        return output.Contains($"Microsoft.NETCore.App {version}");
    }

    public async Task InstallRuntimeAsync(string version)
    {
        await Task.Run(() =>
        {
            if (File.Exists("/usr/bin/apt-get"))
            {
                RunCommand("sudo", $"apt-get update && sudo apt-get install -y dotnet-runtime-{version}");
            }
            else if (File.Exists("/usr/bin/dnf"))
            {
                RunCommand("sudo", $"dnf install -y dotnet-runtime-{version}");
            }
            else if (File.Exists("/usr/bin/pacman"))
            {
                RunCommand("sudo", "pacman -S --noconfirm dotnet-runtime");
            }
            else
            {
                RunCommand("bash", $"-c \"curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --runtime dotnet --version {version}\"");
            }
        });
    }

    public void RegisterApplication(
        string appName,
        string executable,
        string updaterExecutable)
    {
        CreateShortcut(appName, executable);
    }

    public void UnregisterApplication(string appName)
    {
        string appsFolder = GetApplicationsFolder();
        string fileName = appName.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase)
            ? appName
            : SanitizeFileName(appName) + ".desktop";

        string desktopFilePath = Path.Combine(appsFolder, fileName);

        if (File.Exists(desktopFilePath))
        {
            File.Delete(desktopFilePath);
        }
    }

    public void CreateShortcut(
        string appName,
        string executable,
        string? icon = null)
    {
        string appsFolder = GetApplicationsFolder();
        Directory.CreateDirectory(appsFolder);

        string fileName = appName.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase)
            ? appName
            : SanitizeFileName(appName) + ".desktop";

        string shortcutPath = Path.Combine(appsFolder, fileName);
        string workingDir = Path.GetDirectoryName(executable) ?? string.Empty;

        StringBuilder sb = new();
        sb.AppendLine("[Desktop Entry]");
        sb.AppendLine("Type=Application");
        sb.AppendLine($"Name={appName}");
        sb.AppendLine($"Exec=\"{executable}\"");
        if (!string.IsNullOrWhiteSpace(workingDir))
        {
            sb.AppendLine($"Path={workingDir}");
        }
        if (!string.IsNullOrWhiteSpace(icon))
        {
            sb.AppendLine($"Icon={icon}");
        }
        sb.AppendLine("Terminal=false");
        sb.AppendLine("Categories=Utility;");

        File.WriteAllText(shortcutPath, sb.ToString());
        SetExecutablePermission(shortcutPath);
    }

    public void Launch(
        string executable,
        string? arguments = null,
        string? workingDirectory = null)
    {
        SetExecutablePermission(executable);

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
        try
        {
            if (File.Exists(path))
                File.Delete(path);
            else if (Directory.Exists(path))
                Directory.Delete(path, true);
        }
        catch
        {
            try
            {
                string tmpPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
                if (File.Exists(path))
                    File.Move(path, tmpPath);
                else if (Directory.Exists(path))
                    Directory.Move(path, tmpPath);
            }
            catch
            {
                // Ignored
            }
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
        if (projectName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return projectName[..^4];
        }
        return projectName;
    }

    public string GetApplicationsFolder()
    {
        string? dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrEmpty(dataHome))
        {
            return Path.Combine(dataHome, "applications");
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".local", "share", "applications");
    }

    public string GetConfigFolder()
    {
        string? configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrEmpty(configHome))
        {
            return configHome;
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".config");
    }

    public string GetDataFolder()
    {
        string? dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrEmpty(dataHome))
        {
            return dataHome;
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".local", "share");
    }

    private static void SetExecutablePermission(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                File.SetUnixFileMode(filePath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
        }
        catch
        {
            // Fallback if filesystem doesn't support unix permissions
        }
    }

    private static string SanitizeFileName(string name)
    {
        StringBuilder sb = new();
        foreach (char c in name)
        {
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_')
            {
                sb.Append(c);
            }
            else
            {
                sb.Append('_');
            }
        }
        return sb.ToString().ToLowerInvariant();
    }

    private void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch
        {
            RemoveOnReboot(file);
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

    public void HideConsole() { }

    public void ShowConsole() { }

    public void ToggleConsole() { }

    public bool IsConsoleVisible() => false;
}
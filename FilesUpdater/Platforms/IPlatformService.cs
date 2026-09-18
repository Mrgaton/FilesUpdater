namespace FilesUpdater.Platforms;

public interface IPlatformService
{
    bool IsAdministrator();

    bool IsRuntimeInstalled(string version);
    Task InstallRuntimeAsync(string version);

    void RegisterApplication(
        string appName,
        string executable,
        string updaterExecutable);

    void UnregisterApplication(string appName);

    void CreateShortcut(
        string appName,
        string executable,
        string? icon = null);

    void Launch(
        string executable,
        string? arguments = null,
        string? workingDirectory = null);

    void RemoveOnReboot(string path);

    void RemoveRecursive(string path);

    string GetExecutableName(string projectName);

    string GetApplicationsFolder();

    string GetConfigFolder();

    string GetDataFolder();

    void HideConsole();

    void ShowConsole();

    void ToggleConsole();

    bool IsConsoleVisible();
}
using FilesUpdater.Platforms;
using FilesUpdater.Properties;
using FilesUpdaterLib;
using Photino.NET;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace FilesUpdater
{
    internal partial class WebUi
    {
        public static string DataPath = Path.Combine(Path.GetTempPath(), "FilesUpdaterLauncher");

        public static IProgress<ProgressReport> Progress;
        public static PhotinoWindow Window { get; set; } = null;

        public class ProgressReport
        {
            [JsonPropertyName("filesDownloaded")]
            public long filesDownloaded { get; set; }

            [JsonPropertyName("downloadingIndex")]
            public long downloadingIndex { get; set; }

            [JsonPropertyName("aproxToDownload")]
            public long aproxToDownload { get; set; }

            [JsonPropertyName("bytesDownloaded")]
            public long bytesDownloaded { get; set; }

            [JsonPropertyName("bytesToDownload")]
            public long bytesToDownload { get; set; }

            public ProgressReport() { }
        }

        [JsonSerializable(typeof(ProgressReport))]
        [JsonSerializable(typeof(Dictionary<string, string>))]
        internal partial class WebUiJsonContext : JsonSerializerContext
        {

        }

        private static ProgressReport? _lastReport = null;
        private static bool _uiInited = false;

        public static void SendUiSettings()
        {
            if (Window == null || UserConfigLoader.UserConfig == null)
                return;

            string title = UserConfigLoader.UserConfig.UiTitle ?? UserConfigLoader.UserConfig.ProyectName;
            Window.SetMinimized(false);
            Window.SetTitle(title);
            Window.SendWebMessage(JsonSerializer.Serialize(new Dictionary<string, string>()
            {
                { "title", title },
                { "logo", UserConfigLoader.UserConfig.UiLogo },
                { "sizeProgressBarColor", UserConfigLoader.UserConfig.UiSizeProgressBarColor },
                { "filesProgressBarColor", UserConfigLoader.UserConfig.UiFilesProgressBarColor },
                { "backgroundColor", UserConfigLoader.UserConfig.UiBackgroundColor }
            }, WebUiJsonContext.Default.DictionaryStringString));

            _uiInited = true;

            if (_lastReport != null)
            {
                Window.SendWebMessage(JsonSerializer.Serialize(_lastReport, WebUiJsonContext.Default.ProgressReport));
            }
        }

        public static void Init()
        {
            Directory.CreateDirectory(DataPath);

            LoadNativeDlls(DataPath);

            ConsoleHelper.WriteLine("Launching Photino...");

            Progress = new Progress<ProgressReport>((report) =>
            {
                _lastReport = report;

                if (Window == null || !_uiInited)
                    return;

                Window.SendWebMessage(JsonSerializer.Serialize(report, WebUiJsonContext.Default.ProgressReport));
            });

            LoadUI();

            //Window.WaitForClose();
        }

        private static void LoadUI()
        {
            if (!Directory.Exists(DataPath))
            {
                Directory.CreateDirectory(DataPath);
            }

            Window = new PhotinoWindow()
                .SetTitle("FilesUpdater")
                .SetChromeless(false)
                .SetUseOsDefaultSize(false)
                .SetUseOsDefaultLocation(false)
                .SetSize(768, 768)
                .SetZoom(125)
                .SetResizable(false)
                .SetDevToolsEnabled(true)
                .SetContextMenuEnabled(false)
                .SetTemporaryFilesPath(DataPath)
                .Center()

                .LoadRawString(Encoding.UTF8.GetString(Resources.UI));

            Window.SetMinimized(true);
            Window.WindowCreated += (sender, e) =>
            {
#if DEBUG
                ConsoleHelper.WriteLine("Photino window created");
#endif
            };

            Window.SetLogVerbosity(0);
            Window.RegisterWebMessageReceivedHandler((_, e) =>
            {
                if (e[0] != '{' || e[e.Length - 1] != '}')
                    return;

                var obj = JsonNode.Parse(e);

                switch ((string)obj["type"])
                {
                    case "ready":
                        SendUiSettings();
                        break;

                    case "close":
                        Window.Close();
                        break;

                    case "setTitle":
                        var title = (string)obj["title"];
                        Window.SetTitle(title);
                        break;

                    case "setSize":
                        var width = (int)obj["width"];
                        var height = (int)obj["height"];
                        Window.SetSize(width, height);
                        break;

                    case "setPosition":
                        var x = (int)obj["x"];
                        var y = (int)obj["y"];
                        Window.MoveTo(x, y);
                        break;

                    case "minimize":
                        Window.SetMinimized(true);
                        break;

                    case "maximize":
                        Window.SetMaximized(true);
                        break;

                    case "navigate":
                        var url = (string)obj["url"];
                        Window.Load(url);
                        break;

                    case "log":
                        var message = (string)obj["message"];
                        Console.WriteLine($"Log from web content: {message}");
                        break;

                    case "alert":
                        Window.SendNotification((string)obj["title"], (string)obj["message"]);
                        break;

                    case "toggleConsole":
                        PlatformFactory.Current.ToggleConsole();
                        break;

                    case "showConsole":
                        PlatformFactory.Current.ShowConsole();
                        break;

                    case "hideConsole":
                        PlatformFactory.Current.HideConsole();
                        break;
                }

                Window.SendWebMessage(e);
            });

            Window.WaitForClose();
        }

        public static void LoadNativeDlls(string targetFolder)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return;

            try
            {
                if (!Directory.Exists(targetFolder))
                {
                    Directory.CreateDirectory(targetFolder);
                }

                string webView2Path = Path.Combine(targetFolder, "WebView2Loader.dll");
                string photinoPath = Path.Combine(targetFolder, "Photino.Native.dll");

                if (Resources.WebView2Loader != null && (!File.Exists(webView2Path) || new FileInfo(webView2Path).Length != Resources.WebView2Loader.Length))
                {
                    File.WriteAllBytes(webView2Path, Resources.WebView2Loader);
                }

                if (Resources.Photino_Native != null && (!File.Exists(photinoPath) || new FileInfo(photinoPath).Length != Resources.Photino_Native.Length))
                {
                    File.WriteAllBytes(photinoPath, Resources.Photino_Native);
                }

                try
                {
                    SetDllDirectory(targetFolder);
                }
                catch { }

                var loadedHandles = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);

                if (File.Exists(webView2Path) && NativeLibrary.TryLoad(webView2Path, out IntPtr hWebView2) && hWebView2 != IntPtr.Zero)
                {
                    loadedHandles["WebView2Loader"] = hWebView2;
                    loadedHandles["WebView2Loader.dll"] = hWebView2;
                }

                if (File.Exists(photinoPath) && NativeLibrary.TryLoad(photinoPath, out IntPtr hPhotino) && hPhotino != IntPtr.Zero)
                {
                    loadedHandles["Photino.Native"] = hPhotino;
                    loadedHandles["Photino.Native.dll"] = hPhotino;
                }

                if (loadedHandles.Count > 0)
                {
                    DllImportResolver resolver = (libraryName, asm, searchPath) =>
                    {
                        if (loadedHandles.TryGetValue(libraryName, out IntPtr handle))
                        {
                            return handle;
                        }
                        string nameWithoutExt = Path.GetFileNameWithoutExtension(libraryName);
                        if (loadedHandles.TryGetValue(nameWithoutExt, out IntPtr handle2))
                        {
                            return handle2;
                        }
                        return IntPtr.Zero;
                    };

                    try
                    {
                        NativeLibrary.SetDllImportResolver(typeof(PhotinoWindow).Assembly, resolver);
                    }
                    catch { }

                    try
                    {
                        NativeLibrary.SetDllImportResolver(typeof(WebUi).Assembly, resolver);
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Warning] Failed to load native DLLs: {ex.Message}");
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool SetDllDirectory(string lpPathName);
    }
}

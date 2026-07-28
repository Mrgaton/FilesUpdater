using FilesUpdaterLib;
using Photino.NET;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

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

        public static void Init()
        {
            Directory.CreateDirectory(DataPath);

            LoadNativeDlls(DataPath, ["Photino.Native.dll", "WebView2Loader.dll"]);

            ConsoleHelper.WriteLine("Launching Photino...");

            bool uiInited = false;

            Progress = new Progress<ProgressReport>((report) =>
            {
                if (Window == null)
                    return;
                
                if (!uiInited)
                {
                    if (UserConfigLoader.UserConfig == null)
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

                    uiInited = true;
                }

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

                .LoadRawString(@"<!DOCTYPE html>
<html lang=""es"">
<head>
    <meta charset=""UTF-8"">
    <meta name=""viewport"" content=""width=device-width, initial-scale=1.0"">
    <title>Files Updater</title>
    <link href=""https://fonts.googleapis.com/css2?family=Inter:wght@400;500;600;700&display=swap"" rel=""stylesheet"">
    <style>
        :root {
            --bg-color: #0b1120;
            --text-main: #f8fafc;
            --text-muted: #94a3b8;
            
            --color-data: #0ea5e9;   
            --color-files: #ffffff50; 
            
            --track-bg: rgba(255, 255, 255, 0.05);
            --titlebar-bg: transparent;
        }

        * {
            box-sizing: border-box;
        }

        body {
            background-color: var(--bg-color);
            color: var(--text-main);
            margin: 0;
            padding: 0;
            display: flex;
            flex-direction: column;
            height: 100vh;
            overflow: hidden;
            font-family: 'Inter', sans-serif;
            transition: background-color 0.3s;
        }

        .title-bar {
            -webkit-app-region: drag;
            height: 36px;
            display: flex;
            justify-content: flex-end;
            background-color: var(--titlebar-bg);
            position: absolute;
            top: 0;
            width: 100%;
            z-index: 10;
        }

        .content {
            flex: 1;
            display: flex;
            flex-direction: column;
            justify-content: center;
            align-items: center;
            padding: 40px 40px 20px 40px;
            max-width: 600px;
            margin: 0 auto;
            width: 100%;
        }

        .logo {
            width: 55%;
            height: 55%;
            object-fit: contain;
            display: none;
            margin-bottom: 1px;
        }

        h2 {
            font-size: 24px;
            font-weight: 600;
            margin: 0 0 40px 0;
            letter-spacing: -0.5px;
        }

        .update-container {
            width: 100%;
            display: flex;
            flex-direction: column;
            gap: 15px;
        }

        .status-header {
            display: flex;
            justify-content: space-between;
            align-items: flex-end;
        }

        #status-text {
            margin: 0;
            font-size: 16px;
            font-weight: 500;
            color: var(--text-muted);
        }

        .overall-percentage {
            font-size: 32px;
            font-weight: 700;
            line-height: 1;
            font-variant-numeric: tabular-nums;
        }

        .progress-track {
            background-color: var(--track-bg);
            border-radius: 8px;
            height: 12px;
            width: 100%;
            position: relative;
            overflow: hidden;
        }

        .progress-fill {
            position: absolute;
            top: 0;
            left: 0;
            height: 100%;
            width: 0%;
            border-radius: 8px;
            transition: width 0.3s cubic-bezier(0.4, 0, 0.2, 1), background-color 0.3s;
            box-shadow: 2px 0 5px rgba(0,0,0,0.3);
        }

        #data-progress {
            background-color: var(--color-data);
        }

        #files-progress {
            background-color: var(--color-files);
        }

        .details-row {
            display: flex;
            justify-content: space-between;
            font-size: 13px;
            font-weight: 500;
            margin-top: 5px;
        }

        .detail-item {
            display: flex;
            align-items: center;
            gap: 6px;
            transition: color 0.3s;
        }

        .detail-item.data-text {
            color: var(--color-data);
        }

        .detail-item.files-text {
            color: var(--color-files);
        }

        .dot {
            width: 8px;
            height: 8px;
            border-radius: 50%;
            display: inline-block;
            transition: background-color 0.3s;
        }
        .dot.data { background-color: var(--color-data); }
        .dot.files { background-color: var(--color-files); }

    </style>
</head>
<body>
    <div class=""title-bar""></div>
    
    <div class=""content"">
        <img id=""app-logo"" class=""logo""/>
        <h2 id=""app-title"">Files Updater</h2>
        
        <div class=""update-container"">
            <div class=""status-header"">
                <p id=""status-text"">Conectando...</p>
                <div class=""overall-percentage"" id=""overall-percentage"">0%</div>
            </div>

            <div class=""progress-track"">
                <div class=""progress-fill"" id=""files-progress""></div>
                <div class=""progress-fill"" id=""data-progress""></div>
            </div>

            <div class=""details-row"">
                <div class=""detail-item data-text"">
                    <span class=""dot data""></span>
                    <span id=""data-details"">0 MB / 0 MB</span>
                </div>
                <div class=""detail-item files-text"">
                    <span class=""dot files""></span>
                    <span id=""files-details"">0 / 0 Files</span>
                </div>
            </div>
        </div>
    </div>

    <script>
        function formatBytes(bytes, decimals = 2) {
            if (bytes === 0) return '0 MB';
            const k = 1024;
            const dm = decimals < 0 ? 0 : decimals;
            const sizes =['Bytes', 'KB', 'MB', 'GB', 'TB'];
            const i = Math.floor(Math.log(bytes) / Math.log(k));
            return parseFloat((bytes / Math.pow(k, i)).toFixed(dm)) + ' ' + sizes[i];
        }

        if (window.external && window.external.receiveMessage) {
            window.external.receiveMessage(message => {
                try {
                    const msg = JSON.parse(message);
                    const rootStyle = document.documentElement.style;

                    if (msg.sizeProgressBarColor) {
                        rootStyle.setProperty('--color-data', msg.sizeProgressBarColor);
                    }
                    if (msg.filesProgressBarColor) {
                        rootStyle.setProperty('--color-files', msg.filesProgressBarColor);
                    }
                    if (msg.backgroundColor) {
                        rootStyle.setProperty('--bg-color', msg.backgroundColor);
                    }

                    if (msg.title !== undefined || msg.logo !== undefined) {
                        if (msg.title) {
                            document.getElementById(""app-title"").textContent = msg.title;
                            document.title = msg.title;
                        }
                        if (msg.logo) {
                            const appLogo = document.getElementById(""app-logo"");
                            appLogo.src = msg.logo;
                            appLogo.style.display = ""block"";
                        }
                    }

                    if (msg.bytesDownloaded !== undefined && msg.bytesToDownload !== undefined) {
                        const dataBar = document.getElementById(""data-progress"");
                        const filesBar = document.getElementById(""files-progress"");
                        const dataDetails = document.getElementById(""data-details"");
                        const filesDetails = document.getElementById(""files-details"");
                        const statusText = document.getElementById(""status-text"");
                        const overallPercentageText = document.getElementById(""overall-percentage"");

                        let dataPercentage = 0;
                        if (msg.bytesToDownload > 0) {
                            dataPercentage = (msg.bytesDownloaded / msg.bytesToDownload) * 100;
                        }

                        let filesPercentage = 0;
                        if (msg.aproxToDownload > 0) {
                            filesPercentage = (msg.filesDownloaded / msg.aproxToDownload) * 100;
                        }
                        
                        dataPercentage = Math.min(Math.max(dataPercentage, 0), 100);
                        filesPercentage = Math.min(Math.max(filesPercentage, 0), 100);

                        dataBar.style.width = dataPercentage + ""%"";
                        filesBar.style.width = filesPercentage + ""%"";

                        if (dataPercentage <= filesPercentage) {
                            dataBar.style.zIndex = ""2"";
                            filesBar.style.zIndex = ""1"";
                        } else {
                            filesBar.style.zIndex = ""2"";
                            dataBar.style.zIndex = ""1"";
                        }

                        const minPercentage = Math.min(dataPercentage, filesPercentage);
                        overallPercentageText.innerText = Math.round(minPercentage) + ""%"";
                        statusText.innerText = minPercentage === 100 ? ""Finishing..."" : ""Downloading updates"";

                        const downloaded = formatBytes(msg.bytesDownloaded);
                        const total = formatBytes(msg.bytesToDownload);
                        
                        dataDetails.innerText = `${downloaded} / ${total}`;
                        filesDetails.innerText = `${msg.filesDownloaded} / ${msg.aproxToDownload} Files`;
                    } 
                } catch (e) {
                    console.error(""Failed to parse message from C#:"", e);
                }
            });
        }
    </script>
</body>
</html>"); 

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
                Console.WriteLine($"Message from web content: {e}");

                if (e[0] != '{' || e[e.Length - 1] != '}')
                    return;

                var obj = JsonNode.Parse(e);

                switch ((string)obj["type"])
                {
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
                }

                Window.SendWebMessage(e);
            });

            Window.WaitForClose();
        }
        public static void LoadNativeDlls(string targetFolder, string[] dllNames)
        {
            var assembly = Assembly.GetExecutingAssembly();
            var loadedHandles = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);

            foreach (string dllName in dllNames)
            {
                string destinationPath = Path.Combine(targetFolder, dllName);

                string? resourceName = assembly.GetManifestResourceNames()
                    .FirstOrDefault(r => r.Equals(dllName, StringComparison.OrdinalIgnoreCase)
                                      || r.EndsWith("." + dllName, StringComparison.OrdinalIgnoreCase)
                                      || r.EndsWith(dllName, StringComparison.OrdinalIgnoreCase));

                if (resourceName != null)
                {
                    try
                    {
                        using (var stream = assembly.GetManifestResourceStream(resourceName))
                        {
                            if (stream != null)
                            {
                                bool needWrite = !File.Exists(destinationPath) || new FileInfo(destinationPath).Length != stream.Length;
                                if (needWrite)
                                {
                                    using (var fileStream = File.Create(destinationPath))
                                    {
                                        stream.CopyTo(fileStream);
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Failed to extract embedded resource {dllName}: {ex.Message}");
                    }
                }

                if (File.Exists(destinationPath))
                {
                    try
                    {
                        if (NativeLibrary.TryLoad(destinationPath, out IntPtr handle) && handle != IntPtr.Zero)
                        {
                            loadedHandles[dllName] = handle;
                            loadedHandles[Path.GetFileNameWithoutExtension(dllName)] = handle;
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Failed to load {dllName}: {ex.Message}");
                    }
                }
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
                    NativeLibrary.SetDllImportResolver(assembly, resolver);
                }
                catch { }
            }
        }
    }
}

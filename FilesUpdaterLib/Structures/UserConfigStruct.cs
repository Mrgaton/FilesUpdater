using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Tasks;

namespace FilesUpdaterLib
{
    [JsonSourceGenerationOptions(WriteIndented = true)]
    [JsonSerializable(typeof(UserConfigStruct))]
    [JsonSerializable(typeof(ConfigStructure))]
    [JsonSerializable(typeof(Dictionary<string, string>))]
    public partial class AppJsonContext : JsonSerializerContext
    {
    }

    public class UserConfigStruct
    {
        [JsonPropertyName("endpoint")]

        public string ServerEndpoint { get; set; } = string.Empty;

        [JsonPropertyName("netRuntime")]

        public string NetRuntime { get; set; } = string.Empty;

        [JsonPropertyName("proyectName")]
        public string ProyectName { get; set; } = string.Empty;



        [JsonPropertyName("ui.title")]
        public string UiTitle { get; set; } = string.Empty;

        [JsonPropertyName("ui.logo")]
        public string UiLogo { get; set; } = string.Empty;

        [JsonPropertyName("ui.sizeProgressBarColor")]
        public string UiSizeProgressBarColor { get; set; } = string.Empty;

        [JsonPropertyName("ui.filesProgressBarColor")]
        public string UiFilesProgressBarColor { get; set; } = string.Empty;

        [JsonPropertyName("ui.backgroundColor")]
        public string UiBackgroundColor { get; set; } = string.Empty;



        [JsonPropertyName("updaterFile")]
        public bool UpdaterFile { get; set; } = true;

        [JsonPropertyName("removeEmptyDirs")]
        public bool RemoveEmptyDirs { get; set; } = true;

        [JsonPropertyName("installPath")]
        public string InstallPath { get; set; }

        [JsonPropertyName("excludedExtensions")]
        public HashSet<string> ExcludedExtensions { get; set; }

        [JsonPropertyName("excludedFiles")]
        public HashSet<string> ExcludedFiles { get; set; }

        [JsonPropertyName("excludedDirectories")]
        public HashSet<string> ExcludedDirectories { get; set; }

        [JsonPropertyName("shortCut")]
        public bool Shortcut { get; set; } = true;

        [JsonPropertyName("specialExec")]
        public bool SpecialExec { get; set; } = false;

        [JsonPropertyName("env")]
        public Dictionary<string, string> Env { get; set; } 
    }

    public static class UserConfigLoader
    {
        public static UserConfigStruct UserConfig = null;

        public static bool Loaded = false;

        //public IDictionary<string, string> Env { get; set; } = new
        //<string, string>() { { "example", "1234" } };

        //public string[] ExcludedExtensions { get; set; } = [];

        public static async Task LoadFrom(string data)
        {
            try
            {
                if (data.StartsWith("https://"))
                {
                    data = await ServerHelper.client.GetStringAsync(data);
                }

                data = Environment.ExpandEnvironmentVariables(data.Replace("\\\\","\\")).Trim().Replace("\\","\\\\");

                if (data[0] != '{' && data[data.Length - 1] != '}')
                    throw new InvalidDataException("Invalid json");

                UserConfig = JsonSerializer.Deserialize(data, AppJsonContext.Default.UserConfigStruct);

                foreach (var item in Utils.StaticExcludedDirectories)
                {
                    UserConfig.ExcludedDirectories.Add(item);
                }

                foreach (var item in Utils.StaticExcludedExtensions)
                {
                    UserConfig.ExcludedExtensions.Add(item);
                }

                if (UserConfig?.Env != null)
                {
                    foreach (var e in UserConfig.Env)
                    {
                        Environment.SetEnvironmentVariable(e.Key, e.Value);
                    }
                }

                Loaded = true;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
            }
        }

        //private static string[] CleanPaths(IEnumerable<string> arr) => arr.Select(f => f.Replace('/', '\\').Trim('\\').ToLower()).ToArray(); // .Concat((Compiler.UserConfig ?? FilesChecker.UserConfig).ExcludedFiles)

    }
}
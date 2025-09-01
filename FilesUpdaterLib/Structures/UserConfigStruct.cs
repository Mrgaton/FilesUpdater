using System;
using System.Collections.Generic;
using System.Linq;

namespace FilesUpdaterLib
{
    public static class UserConfigStruct
    {
        public static bool Loaded { get; set; } = false;
        public static string ServerEndpoint { get; set; }
        public static string RuntimeVer { get; set; }

        public static string ProyectName { get; set; }

        public static string UpdaterFile { get; set; }

        public static bool RemoveEmptyDirs { get; set; } = true;
        public static bool CreateStartIcon { get; set; } = true;

        public static string InstallPath { get; set; }

        public static string[] ExcludedExtensions { get; set; } = [];
        public static string[] ExcludedFiles { get; set; } = [];
        public static string[] ExcludedDirectories { get; set; } = [];
        public static bool HighCompression { get; set; } = true;
        public static bool Shortcut { get; set; } = true;
        public static bool SpecialExec { get; set; } = true;


        //public IDictionary<string, string> Env { get; set; } = new
        //<string, string>() { { "example", "1234" } };

        //public string[] ExcludedExtensions { get; set; } = [];

        public static void LoadFrom(string data)
        {
            try
            {
                var reader = new IniReader(data);

                ProyectName = reader.GetValue("ProyectName");
                RuntimeVer = reader.GetValue("RuntimeVer");
                ServerEndpoint = reader.GetValue("ServerEndpoint");

                UpdaterFile = reader.GetValue("UpdaterFile");

                RemoveEmptyDirs = bool.Parse(reader.GetValue("RemoveEmptyDirs"));
                CreateStartIcon = bool.Parse(reader.GetValue("CreateStartIcon"));

                InstallPath = Environment.ExpandEnvironmentVariables(reader.GetValue("InstallPath"));

                ExcludedExtensions = ParseArray(reader.GetValue("ExcludedExtensions").ToLower());
                ExcludedFiles = CleanPaths(ParseArray(reader.GetValue("ExcludedFiles").ToLower()).Union(Utils.StaticExcludedFiles));
                ExcludedDirectories = CleanPaths(ParseArray(reader.GetValue("ExcludedDirectories").ToLower()).Union(Utils.StaticExcludedDirectories));

                HighCompression = bool.Parse(reader.GetValue("HighCompression"));
                Shortcut = bool.Parse(reader.GetValue("Shortcut"));
                SpecialExec = bool.Parse(reader.GetValue("SpecialExec"));

                //config.ExcludedExtensions=ParseArray(ReadIni("ExcludedExtensions", file));

                Loaded = true;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
            }
        }

        private static string[] CleanPaths(IEnumerable<string> arr) => arr.Select(f => '\\' + f.Replace('/', '\\').Trim('\\').ToLower()).ToArray(); // .Concat((Compiler.UserConfig ?? FilesChecker.UserConfig).ExcludedFiles)

        private static string[] ParseArray(string b) => b.Split(';').Select(e => e.Trim('\"', ' ')).ToArray();
    }
}
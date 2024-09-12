using FilesUpdater.Helper;
using System;
using System.Linq;

namespace FilesUpdater
{
    public class UserConfigStruct
    {
        public string ServerEndpoint { get; set; } = "https://example.com/example/.udp/";

        public string ProyectName { get; set; }

        public string ExecPath { get; set; }
        public string ExecArgs { get; set; }

        public bool Elevate { get; set; } = false;
        public bool RemoveEmptyDirs { get; set; } = true;

        public int CloseTime { get; set; } = 3 * 1000;
        //public IDictionary<string, string> Env { get; set; } = new Dictionary<string, string>() { { "example", "1234" } };

        public string[] ExcludedFiles { get; set; } = [];
        public string[] ExcludedFolders { get; set; } = [];
        //public string[] ExcludedExtensions { get; set; } = [];

        public static UserConfigStruct LoadFrom(string data)
        {
            var reader = new IniReader(data);

            var config = new UserConfigStruct();

            config.ProyectName = reader.GetValue("ProyectName");
            config.ServerEndpoint = reader.GetValue("ServerEndpoint");

            config.ExecPath = reader.GetValue("ExecPath");
            config.ExecArgs = reader.GetValue("ExecArgs");

            config.Elevate = bool.Parse(reader.GetValue("Elevate"));
            config.RemoveEmptyDirs = bool.Parse(reader.GetValue("RemoveEmptyDirs"));

            if (int.TryParse(reader.GetValue("CloseTime"), out int closeTime))
            {
                config.CloseTime = closeTime;
            }

            config.ExcludedFiles = ParseArray(reader.GetValue("ExcludedFiles"));
            config.ExcludedFolders = ParseArray(reader.GetValue("ExcludedFolders"));
            //config.ExcludedExtensions=ParseArray(ReadIni("ExcludedExtensions", file));

            return config;
        }


        private static string[] ParseArray(string b) => b.Substring(1, b.Length - 2).Split(',').Select(e => e.Trim('\"',' ')).ToArray();
    }
}
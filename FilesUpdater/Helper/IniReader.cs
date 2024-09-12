using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FilesUpdater.Helper
{
    public class IniReader
    {
        private readonly Dictionary<string, Dictionary<string, string>> Spaces = [];

        public string DefaultSpace { get; set; } = "userconfig";

        public IniReader(string data)
        {
            string currentSpace = "";

            Dictionary<string, string> values = [];

            foreach (var line in data.Split('\n').Select(l => l.Trim()).Where(l => !string.IsNullOrEmpty(l)))
            {
                if (line[0] == ';') continue;
                if (line[0] == '[' && line[line.Length - 1] == ']')
                {
                    if (!string.IsNullOrEmpty(currentSpace))
                    {
                        this.Spaces.Add(currentSpace, values);
                        values.Clear();
                    }

                    currentSpace = line.Substring(1, line.Length - 2).ToLower();
                    continue;
                }

                int index = line.IndexOf('=');

                if (index == -1) continue;

                string key = line.Substring(0, index);
                string value = line.Substring(index + 1);

                values.Add(key.ToLower(), value);
            }

            this.Spaces.Add(currentSpace, values);
        }

        public string Serealize()
        {
            StringBuilder sb = new StringBuilder();

            foreach (var nmpsc in this.Spaces)
            {
                sb.AppendLine('[' + nmpsc.Key + ']');

                foreach (var dict in nmpsc.Value)
                {
                    sb.AppendLine(dict.Key + '=' + dict.Value);
                }

                sb.AppendLine();
            }

            return sb.ToString();
        }

        public string GetValue(string key) => GetValue(DefaultSpace, key);

        public string GetValue(string nameSpace, string key)
        {
            return this.Spaces[nameSpace.ToLower()][key.ToLower()];
        }
    }
}
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;

public class IniReader
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, string>> Spaces = [];

    public string DefaultSpace { get; set; } = "config";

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
                    this.Spaces.TryAdd(currentSpace, new(values));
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

        this.Spaces.TryAdd(currentSpace, new(values));
    }

    public string Serealize()
    {
        StringBuilder sb = new StringBuilder();

        foreach (var nmpsc in this.Spaces)
        {
            if (string.IsNullOrWhiteSpace(nmpsc.Key)) continue;

            sb.AppendLine('[' + nmpsc.Key + ']');

            foreach (var dict in nmpsc.Value)
            {
                sb.AppendLine(dict.Key + '=' + dict.Value);
            }

            sb.AppendLine();
        }

        return sb.ToString();
    }

    public void SetValue(string key, string value) => SetValue(DefaultSpace, key, value);

    public void SetValue(string nameSpace, string key, string value)
    {
        if (!this.Spaces.ContainsKey(nameSpace.ToLower()))
        {
            this.Spaces.TryAdd(nameSpace, new());
        }

        this.Spaces[nameSpace][key] = value;
    }

    public string? GetValue(string key) => GetValue(DefaultSpace, key);

    public string? GetValue(string nameSpace, string key)
    {
        if (this.Spaces.TryGetValue(nameSpace.ToLower(), out var dict))
        {
            if (dict.TryGetValue(key.ToLower(), out var val))
            {
                return val;
            }
        }

        return null;
    }
}
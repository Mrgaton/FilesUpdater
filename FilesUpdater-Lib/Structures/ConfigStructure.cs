using Newtonsoft.Json;
using System.Collections.Generic;

namespace FilesUpdater_Lib
{
    public class ConfigStructure
    {
        [JsonProperty("v")]
        public string Version { get; set; }

        [JsonProperty("r")]
        public int Revision { get; set; }

        [JsonProperty("f")]
        public Dictionary<string, FileStruct> Files { get; set; }
    }

    public class FileStruct
    {
        [JsonProperty("h")]
        public uint Hash { get; set; }

        [JsonProperty("s")]
        public long Size { get; set; }

        [JsonProperty("l", NullValueHandling = NullValueHandling.Ignore)]
        public long? LastModified { get; set; }
    }
}
using Newtonsoft.Json;
using System.Collections.Generic;

namespace FilesUpdater
{
    internal class LocalConfigStructure
    {
        [JsonProperty("f")]
        public Dictionary<string, FileStruct> Files { get; set; }
    }
}
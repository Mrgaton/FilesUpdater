using Newtonsoft.Json;
using System.Collections.Generic;

namespace FilesUpdater_Lib
{
    public class LocalConfigStructure
    {
        [JsonProperty("f")]
        public Dictionary<string, FileStruct> Files { get; set; }
    }
}
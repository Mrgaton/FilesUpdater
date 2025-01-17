using Newtonsoft.Json;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FilesUpdater_Lib
{
    public class ConfigStructure
    {
        /*[JsonProperty("v")]
        public string Version { get; set; }

        [JsonProperty("r")]
        public int Revision { get; set; }*/

        [JsonProperty("f")]
        public Dictionary<string, FileStruct> Files { get; set; }

        public byte[] Compile()
        {
            using(MemoryStream ms = new MemoryStream())
            {
                using (BinaryWriter br = new BinaryWriter(ms, Encoding.UTF8))
                {
                    br.Write((ushort)Files.Count);

                    foreach(var f in Files)
                    {
                        br.Write(f.Key);
                        br.Write(f.Value.Hash);
                        br.Write(f.Value.Size);
                    }
                }

                return ms.ToArray();
            }
        }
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
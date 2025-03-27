using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FilesUpdaterLib
{
    public class ConfigStructure
    {
        /*[JsonProperty("v")]
        public string Version { get; set; }

        [JsonProperty("r")]
        public int Revision { get; set; }*/


        public int ChunkSize { get; set; }
        public ConcurrentDictionary<string, FileStruct> Files { get; set; }

        private static Dictionary<string, object> BuildNestedCollection(Dictionary<string, FileStruct> files)
        {
            return files.Keys.Aggregate(new Dictionary<string, object>(), (dict, path) =>
            {
                var parts = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);

                IDictionary<string, object> current = dict;

                for (int i = 0; i < parts.Length; i++)
                {
                    var part = parts[i];

                    if (i == parts.Length - 1)
                    {
                        if (!current.ContainsKey(part))
                            current.Add(part, files[path]);
                    }
                    else
                    {
                        if (!current.ContainsKey(part))
                            current.Add(part, new Dictionary<string, object>());

                        current = (Dictionary<string, object>)current[part];
                    }
                }
                return dict;
            });
        }

        public static ConfigStructure Decode(BinaryReader br)
        {
            var config = new ConfigStructure();

            config.ChunkSize = br.ReadInt32();
            config.Files = new();

            Flatten(DecodeNest(br), "", config.Files);

            /*foreach(var e in config.Files)
            {
                Console.WriteLine(e.Key);
            }*/

            return config;
        }

        private static void Flatten(Dictionary<string, object> nested, string currentPath, ConcurrentDictionary<string, FileStruct> flat)
        {
            foreach (var kvp in nested)
            {
                string path = string.IsNullOrEmpty(currentPath) ? kvp.Key : currentPath + "\\" + kvp.Key;

                if (kvp.Value is Dictionary<string, object> childDict)
                {
                    Flatten(childDict, path, flat);
                }
                else if (kvp.Value is FileStruct file)
                {
                    flat[path] = file;
                }
            }
        }

        private static Dictionary<string, object> DecodeNest(BinaryReader br)
        {
            ushort count = br.ReadUInt16();

            var dict = new Dictionary<string, object>();

            for (int i = 0; i < count; i++)
            {
                // Read the key (string)
                string key = br.ReadString();
                // Read the bool flag that tells us if the value is a nested dictionary
                bool isNested = br.ReadBoolean();

                if (isNested)
                {
                    // Recursively decode the nested dictionary
                    dict.Add(key, DecodeNest(br));
                }
                else
                {
                    // Otherwise, decode the FileStruct
                    dict.Add(key, FileStruct.Decode(br));
                }
            }
            return dict;
        }

        /*public void wr(Dictionary<string, object> ob, string parent = "")
        {
            foreach(var e  in ob)
            {
                Console.WriteLine(parent + "\\"+ e.Key + ", " + (e.Value?.GetType()));

                if (e.Value is IDictionary)
                {
                    wr((Dictionary<string,object>)e.Value, parent + "\\"+ e.Key);
                }
            }
        }*/

        public void Encode(BinaryWriter bw)
        {
            bw.Write(this.ChunkSize);

            var we = BuildNestedCollection(new(this.Files));

            //wr(we);

            EncodeNest(bw, we);
        }

        private void EncodeNest(BinaryWriter bw, Dictionary<string, object> d)
        {
            bw.Write((ushort)d.Count);

            foreach (var e in d)
            {
                bw.Write(e.Key);

                if (e.Value is IDictionary)
                {
                    bw.Write(true);
                    EncodeNest(bw, (Dictionary<string, object>)e.Value);
                }
                else
                {
                    bw.Write(false);
                    ((FileStruct)e.Value).Encode(bw);
                }
            }
        }
    }

    public class FileStruct
    {
        public uint Hash { get; set; }
        public long Size { get; set; }
        public long CompressedSize { get; set; }
        public long? LastModified { get; set; }

        public static FileStruct Decode(BinaryReader br)
        {
            var fs = new FileStruct();
            fs.Hash = br.ReadUInt32();
            fs.Size = br.ReadInt64();
            fs.CompressedSize = br.ReadInt64();

            if (br.ReadBoolean())
            {
                fs.LastModified = br.ReadInt64();
            }
            //fs.LastModified = br.ReadInt64();
            return fs;
        }

        public void Encode(BinaryWriter bw)
        {
            bw.Write(Hash);
            bw.Write(Size);
            bw.Write(CompressedSize);
            bw.Write(LastModified != null);

            if (LastModified != null)
            {
                bw.Write((long)LastModified);
            }
        }
    }
}
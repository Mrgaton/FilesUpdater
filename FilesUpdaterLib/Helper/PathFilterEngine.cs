#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace FilesUpdaterLib
{
    public sealed class PathFilterEngine
    {
        public static PathFilterEngine Current { get; private set; } = new PathFilterEngine();

        public sealed class PathFilterNode
        {
            public bool? IsIncluded { get; set; }
            public bool HasIncludedDescendants { get; set; }
            public bool HasExcludedDescendants { get; set; }
            public Dictionary<string, PathFilterNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
        }

        public PathFilterNode Root { get; private set; } = new PathFilterNode();

        public HashSet<string> GlobalExcludedExtensions { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> GlobalExcludedFileNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> GlobalExcludedDirNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> GlobalIncludedFileNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> GlobalIncludedDirNames { get; } = new(StringComparer.OrdinalIgnoreCase);

        public static void Initialize(UserConfigStruct config)
        {
            var engine = new PathFilterEngine();

            if (config != null)
            {
                if (config.ExcludedExtensions != null)
                {
                    foreach (var ext in config.ExcludedExtensions)
                    {
                        if (string.IsNullOrWhiteSpace(ext)) continue;
                        string cleanExt = ext.StartsWith('.') ? ext : "." + ext;
                        engine.GlobalExcludedExtensions.Add(cleanExt);
                    }
                }

                if (config.ExcludedFiles != null)
                {
                    foreach (var f in config.ExcludedFiles)
                    {
                        engine.AddRule(f, isIncluded: false, isFile: true);
                    }
                }

                if (config.ExcludedDirectories != null)
                {
                    foreach (var d in config.ExcludedDirectories)
                    {
                        engine.AddRule(d, isIncluded: false, isFile: false);
                    }
                }

                if (config.IncludeFiles != null)
                {
                    foreach (var f in config.IncludeFiles)
                    {
                        engine.AddRule(f, isIncluded: true, isFile: true);
                    }
                }

                if (config.IncludeDirectories != null)
                {
                    foreach (var d in config.IncludeDirectories)
                    {
                        engine.AddRule(d, isIncluded: true, isFile: false);
                    }
                }
            }

            Current = engine;
        }

        public void AddRule(string rawPath, bool isIncluded, bool isFile)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                return;

            string normalized = NormalizePath(rawPath);

            if (!normalized.Contains('\\'))
            {
                if (isFile)
                {
                    if (isIncluded)
                        GlobalIncludedFileNames.Add(normalized);
                    else
                        GlobalExcludedFileNames.Add(normalized);
                }
                else
                {
                    if (isIncluded)
                        GlobalIncludedDirNames.Add(normalized);
                    else
                        GlobalExcludedDirNames.Add(normalized);
                }
            }

            var parts = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                return;

            var current = Root;
            var pathNodes = new List<PathFilterNode>(parts.Length);

            foreach (var part in parts)
            {
                if (!current.Children.TryGetValue(part, out var child))
                {
                    child = new PathFilterNode();
                    current.Children[part] = child;
                }
                pathNodes.Add(child);
                current = child;
            }

            current.IsIncluded = isIncluded;

            foreach (var node in pathNodes)
            {
                if (isIncluded)
                    node.HasIncludedDescendants = true;
                else
                    node.HasExcludedDescendants = true;
            }

            if (isIncluded)
                Root.HasIncludedDescendants = true;
            else
                Root.HasExcludedDescendants = true;
        }

        public bool ShouldRecurseDirectory(string relativeDirPath)
        {
            if (string.IsNullOrWhiteSpace(relativeDirPath))
                return true;

            string normalized = NormalizePath(relativeDirPath);
            var parts = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                return true;

            var current = Root;
            bool? deepestRule = null;
            bool offTrie = false;

            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i];

                if (!offTrie && current != null && current.Children.TryGetValue(part, out var child))
                {
                    current = child;
                    if (child.IsIncluded.HasValue)
                    {
                        deepestRule = child.IsIncluded.Value;
                    }
                }
                else
                {
                    offTrie = true;
                    current = null;
                }

                if (GlobalExcludedDirNames.Contains(part))
                {
                    if (!offTrie && current != null && (current.IsIncluded == true || current.HasIncludedDescendants))
                    {
                    }
                    else
                    {
                        return false;
                    }
                }
            }

            if (deepestRule.HasValue && !deepestRule.Value)
            {
                if (!offTrie && current != null && current.HasIncludedDescendants)
                    return true;

                return false;
            }

            return true;
        }

        public bool ShouldIncludeFile(string relativeFilePath)
        {
            if (string.IsNullOrWhiteSpace(relativeFilePath))
                return false;

            string normalized = NormalizePath(relativeFilePath);

            int lastDot = normalized.LastIndexOf('.');
            if (lastDot >= 0)
            {
                string ext = normalized.Substring(lastDot);
                if (GlobalExcludedExtensions.Contains(ext))
                    return false;
            }

            var parts = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                return true;

            string fileName = parts[^1];

            var current = Root;
            bool? deepestRule = null;
            bool explicitFileRule = false;
            bool offTrie = false;

            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i];

                if (!offTrie && current != null && current.Children.TryGetValue(part, out var child))
                {
                    current = child;
                    if (child.IsIncluded.HasValue)
                    {
                        deepestRule = child.IsIncluded.Value;
                        if (i == parts.Length - 1)
                        {
                            explicitFileRule = true;
                        }
                    }
                }
                else
                {
                    offTrie = true;
                    current = null;
                }

                if (i < parts.Length - 1 && GlobalExcludedDirNames.Contains(part))
                {
                    if (!offTrie && current != null && (current.IsIncluded == true || current.HasIncludedDescendants))
                    {
                    }
                    else
                    {
                        return false;
                    }
                }
            }

            if (explicitFileRule && deepestRule.HasValue)
            {
                return deepestRule.Value;
            }

            if (GlobalExcludedFileNames.Contains(fileName))
                return false;

            if (GlobalIncludedFileNames.Contains(fileName))
                return true;

            if (deepestRule.HasValue)
            {
                return deepestRule.Value;
            }

            return true;
        }

        public bool IsPathExcluded(string relativeFilePath)
        {
            return !ShouldIncludeFile(relativeFilePath);
        }

        public bool IsDirectoryProtected(string relativeDirPath)
        {
            if (string.IsNullOrWhiteSpace(relativeDirPath))
                return true;

            string normalized = NormalizePath(relativeDirPath);
            var parts = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                return true;

            var current = Root;
            bool? deepestRule = null;
            bool offTrie = false;

            foreach (var part in parts)
            {
                if (GlobalExcludedDirNames.Contains(part))
                    return true;

                if (!offTrie && current != null && current.Children.TryGetValue(part, out var child))
                {
                    if (child.IsIncluded.HasValue)
                    {
                        deepestRule = child.IsIncluded.Value;
                    }
                    current = child;
                }
                else
                {
                    offTrie = true;
                    current = null;
                }
            }

            if (deepestRule.HasValue && !deepestRule.Value)
                return true;

            if (!offTrie && current != null && current != Root && (current.HasExcludedDescendants || current.HasIncludedDescendants))
                return true;

            return false;
        }

        public static string NormalizePath(string path)
        {
            return path.Replace('/', '\\').Trim('\\');
        }
    }
}

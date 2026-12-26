using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CustomAudio
{
    internal sealed class AudioCatalog
    {
        internal readonly Dictionary<string, string> Singles = new Dictionary<string, string>();
        internal readonly Dictionary<string, Dictionary<string, string>> Lists = new Dictionary<string, Dictionary<string, string>>();
        private readonly Dictionary<string, string> aliases = new Dictionary<string, string>();
        private readonly Action<string> warning;

        internal AudioCatalog(Action<string> warning) => this.warning = warning;

        internal static string[] Roots(string plugins)
        {
            string root = Path.Combine(plugins, "CustomAudio");
            return Directory.EnumerateDirectories(plugins, "CustomAudio", SearchOption.AllDirectories)
                .Where(path => !string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.Ordinal).Prepend(root).ToArray();
        }

        internal void Discover(IEnumerable<string> roots, string category)
        {
            Singles.Clear();
            Lists.Clear();
            aliases.Clear();
            foreach (string root in roots)
            {
                string directory = Path.Combine(root, category);
                if (!Directory.Exists(directory))
                    continue;

                AddFiles(Directory.GetFiles(directory), Singles);
                foreach (string folder in Directory.EnumerateDirectories(directory).OrderBy(path => path, StringComparer.Ordinal))
                {
                    string name = Path.GetFileName(folder);
                    string[] files = Directory.GetFiles(folder);
                    bool alias = files.Length == 1 && Path.GetExtension(files[0]).Equals(".txt", StringComparison.OrdinalIgnoreCase);
                    var tracks = new Dictionary<string, string>();
                    if (!alias)
                        AddFiles(files, tracks);
                    if (!alias && tracks.Count == 0)
                        continue;

                    if (Lists.Remove(name) || aliases.Remove(name))
                        warning($"Overriding playlist {name} with {folder}");
                    if (alias)
                        aliases[name] = Path.GetFileNameWithoutExtension(files[0]);
                    else
                        Lists[name] = tracks;
                }
            }

            foreach (string name in aliases.Keys)
            {
                string target = name;
                var visited = new HashSet<string>();
                while (aliases.TryGetValue(target, out string next) && visited.Add(target))
                    target = next;
                if (Lists.TryGetValue(target, out var tracks))
                    Lists[name] = tracks;
                else
                    warning($"Missing or cyclic playlist alias: {name}");
            }
        }

        private void AddFiles(IEnumerable<string> files, Dictionary<string, string> tracks)
        {
            foreach (string file in files.OrderBy(path => path, StringComparer.Ordinal))
            {
                string extension = Path.GetExtension(file).ToLowerInvariant();
                if (extension.Length == 0 || extension == ".txt" || extension == ".meta" || extension == ".png" || extension == ".md")
                    continue;
                string name = Path.GetFileNameWithoutExtension(file);
                if (tracks.ContainsKey(name))
                    warning($"Overriding {tracks[name]} with {file}");
                tracks[name] = Path.GetFullPath(file);
            }
        }
    }
}

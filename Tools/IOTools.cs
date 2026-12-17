using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Serialization;

namespace Tools
{
    public static class IOTools
    {
        public static DirectoryInfo WorkingDirectory { get; set; }

        // Building an XmlSerializer emits and compiles a serialization assembly, so keep one per type.
        private static readonly Dictionary<Type, XmlSerializer> xmlSerializerCache = new Dictionary<Type, XmlSerializer>();

        private static XmlSerializer GetXmlSerializer<T>()
        {
            Type arrayType = typeof(T[]);
            lock (xmlSerializerCache)
            {
                if (!xmlSerializerCache.TryGetValue(arrayType, out XmlSerializer serializer))
                {
                    serializer = new XmlSerializer(arrayType);
                    xmlSerializerCache[arrayType] = serializer;
                }
                return serializer;
            }
        }

        /// <summary>
        /// Resolves a relative path to an absolute path based on WorkingDirectory.
        /// Absolute paths are returned as-is. Falls back to the current directory, as before,
        /// when WorkingDirectory is not yet set.
        /// </summary>
        public static string ResolveFromWorkingDirectory(params string[] pathsToCombine)
        {
            string root = WorkingDirectory?.FullName ?? Directory.GetCurrentDirectory();

            if (pathsToCombine == null || pathsToCombine.Length == 0 || pathsToCombine.Any(string.IsNullOrEmpty))
                return root;

            string path = Path.Combine(pathsToCombine);

            if (Path.IsPathRooted(path))
                return path;

            try
            {
                return Path.GetFullPath(Path.Combine(root, path));
            }
            catch (Exception)
            {
                // Not a usable path - a URL, or characters the platform rejects. Hand it back
                // untouched so callers fail exactly the way they did before.
                return path;
            }
        }

        /// <summary>
        /// Converts an absolute path to a path relative to WorkingDirectory, for storage.
        /// </summary>
        public static string RelativiseToWorkingDirectory(string fullPath)
        {
            string root = WorkingDirectory?.FullName ?? Directory.GetCurrentDirectory();
            return Path.GetRelativePath(root, fullPath);
        }

        public static T[] Read<T>(Profile profile, string filename) where T : new()
        {
            return Read<T>(profile.GetPath(), filename, null);
        }

        public static T[] Read<T>(string directory, string filename) where T : new()
        {
            return Read<T>(directory, filename, null);
        }

        public static T[] Read<T>(string directory, string filename, IEnumerable<KeyValuePair<string, string>> replacements) where T : new()
        {
            FileInfo file = new FileInfo(Path.Combine(WorkingDirectory.FullName, directory, filename));
            FileInfo backup = new FileInfo(file.FullName + ".bak");

            bool deleteAfterReading = false;

            if (!file.Exists)
            {
                return (T[])Activator.CreateInstance(typeof(T[]), 0);
            }

            T[] os = ReadFile<T>(file, replacements);

            if (os != null)
            {
                try { file.CopyTo(backup.FullName, overwrite: true); } catch { }
                if (deleteAfterReading)
                {
                    file.Delete();
                }
                return os;
            }

            if (backup.Exists)
            {
                Logger.Input.Log("IOTools", "Read failed for " + filename + ", restoring from backup");
                os = ReadFile<T>(backup, replacements);
                if (os != null)
                {
                    try { backup.CopyTo(file.FullName, overwrite: true); } catch { }
                    return os;
                }
            }

            throw new FormatException();
        }

        private static T[] ReadFile<T>(FileInfo file, IEnumerable<KeyValuePair<string, string>> replacements) where T : new()
        {
            string contents = null;

            for (int i = 0; i < 5; i++)
            {
                try
                {
                    contents = File.ReadAllText(file.FullName);
                    if (replacements != null)
                    {
                        foreach (var kvp in replacements)
                        {
                            contents = contents.Replace(kvp.Key, kvp.Value);
                        }
                    }
                    break;
                }
                catch (Exception e)
                {
                    Logger.Input.LogException("IOToolsRead", e);
                    Thread.Sleep(1000);
                }
            }

            if (contents == null)
                return null;

            try
            {
                string ext = file.Extension.ToLower();
                if (ext == ".bak")
                    ext = Path.GetExtension(Path.GetFileNameWithoutExtension(file.FullName)).ToLower();

                if (ext == ".json")
                {
                    JsonSerializerSettings settings = new JsonSerializerSettings();
                    settings.Converters.Add(new Newtonsoft.Json.Converters.StringEnumConverter());
                    settings.Formatting = Formatting.Indented;

                    return JsonConvert.DeserializeObject<T[]>(contents, settings);
                }

                if (ext == ".xml")
                {
                    XmlSerializer serializer = GetXmlSerializer<T>();
                    using (TextReader reader = new StringReader(contents))
                    {
                        return (T[])serializer.Deserialize(reader);
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Input.LogException("IOToolsRead", e);
            }

            return null;
        }

        public static T ReadSingle<T>(string directory, string filename) where T : new()
        {
            return Read<T>(directory, filename).FirstOrDefault();
        }

        public static void Write<T>(Profile profile, string filename, params T[] items) where T : new()
        {
            Write(profile.GetPath(), filename, items);
        }

        public static void Write<T>(string directory, string filename, params T[] items) where T : new()
        {
            FileInfo file = new FileInfo(Path.Combine(WorkingDirectory.FullName, directory, filename));

            if (!file.Directory.Exists)
            {
                file.Directory.Create();
            }

            for (int i = 0; i < 5; i++)
            {
                try
                {
                    if (file.Extension.ToLower() == ".json")
                    {
                        JsonSerializerSettings settings = new JsonSerializerSettings();
                        settings.Converters.Add(new Newtonsoft.Json.Converters.StringEnumConverter());
                        settings.Formatting = Formatting.Indented;

                        string contents = JsonConvert.SerializeObject(items, settings);
                        File.WriteAllText(file.FullName, contents);
                    }

                    if (file.Extension.ToLower() == ".xml")
                    {
                        File.WriteAllBytes(file.FullName, SerializeXml(items));
                    }
                    break;
                }
                catch (Exception e)
                {
                    Logger.Input.LogException("IOToolsWrite", e);
                    Thread.Sleep(1000);
                }
            }
        }

        /// <summary>
        /// Same as Write, but leaves an xml file alone when its contents wouldn't change.
        /// </summary>
        public static void WriteIfChanged<T>(string directory, string filename, params T[] items) where T : new()
        {
            FileInfo file = new FileInfo(Path.Combine(WorkingDirectory.FullName, directory, filename));

            if (file.Exists && file.Extension.ToLower() == ".xml")
            {
                try
                {
                    if (SerializeXml(items).SequenceEqual(File.ReadAllBytes(file.FullName)))
                    {
                        return;
                    }
                }
                catch (Exception e)
                {
                    Logger.Input.LogException("IOToolsWriteIfChanged", e);
                }
            }

            Write(directory, filename, items);
        }

        private static byte[] SerializeXml<T>(T[] items)
        {
            XmlSerializer serializer = GetXmlSerializer<T>();
            using (MemoryStream stream = new MemoryStream())
            {
                using (StreamWriter writer = new StreamWriter(stream))
                {
                    serializer.Serialize(writer, items);
                }
                return stream.ToArray();
            }
        }

        public enum Overwrite
        {
            Never,
            Always,

            // When the source file is newer. The copy is given the source's time, so a later, newer source replaces it.
            IfNewer
        }

        public static void CopyDirectory(DirectoryInfo source, DirectoryInfo dest, Overwrite overwrite)
        {
            // Cache directories before we start copying
            DirectoryInfo[] dirs = source.GetDirectories();

            // Create the destination directory
            if (!dest.Exists)
                dest.Create();

            // Get the files in the source directory and copy to the destination directory
            foreach (FileInfo file in source.GetFiles())
            {
                string targetFilePath = Path.Combine(dest.FullName, file.Name);

                bool copy = false;
                bool delete = false;

                switch (overwrite)
                {
                    case Overwrite.Never:
                        copy = !File.Exists(targetFilePath);
                        break;

                    case Overwrite.Always:
                        copy = true;
                        delete = true;
                        break;

                    case Overwrite.IfNewer:
                        copy = !File.Exists(targetFilePath) || file.LastWriteTimeUtc > File.GetLastWriteTimeUtc(targetFilePath);
                        delete = copy;
                        break;
                }

                if (delete && File.Exists(targetFilePath))
                {
                    File.Delete(targetFilePath);
                }

                if (copy)
                {
                    file.CopyTo(targetFilePath);

                    if (overwrite == Overwrite.IfNewer)
                    {
                        File.SetLastWriteTimeUtc(targetFilePath, file.LastWriteTimeUtc);
                    }
                }
            }

            foreach (DirectoryInfo subDir in source.GetDirectories())
            {
                string newDestinationDir = Path.Combine(dest.FullName, subDir.Name);
                CopyDirectory(subDir, new DirectoryInfo(newDestinationDir), overwrite);
            }
        }
    }
}

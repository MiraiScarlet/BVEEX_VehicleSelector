using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace VehicleSelector
{
    /// <summary>
    /// 走行音定義 ([Run] / [Rolling] セクション) に対する変更内容。元の定義との差分として持つ。
    /// </summary>
    internal class RunSoundOverride
    {
        /// <summary>番号 → 割り当てる音声ファイル (絶対パス)。差し替えと追加。</summary>
        public Dictionary<string, string> Set { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>削除する番号。</summary>
        public HashSet<string> Removed { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public bool IsEmpty => Set.Count == 0 && Removed.Count == 0;

        /// <summary>元の定義にこの変更を適用した結果を返します。</summary>
        public List<KeyValuePair<string, string>> Apply(IEnumerable<KeyValuePair<string, string>> original)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> entry in original) result[entry.Key] = entry.Value;
            foreach (string key in Removed) result.Remove(key);
            foreach (KeyValuePair<string, string> entry in Set) result[entry.Key] = entry.Value;
            return SoundDefinition.SortEntries(result);
        }

        /// <summary>元の定義と編集後の定義の差分から変更内容を作ります。</summary>
        public static RunSoundOverride FromDifference(IEnumerable<KeyValuePair<string, string>> original, IEnumerable<KeyValuePair<string, string>> edited)
        {
            Dictionary<string, string> originalMap = original.ToDictionary(e => e.Key, e => e.Value, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> editedMap = edited.ToDictionary(e => e.Key, e => e.Value, StringComparer.OrdinalIgnoreCase);

            RunSoundOverride result = new RunSoundOverride();
            foreach (string key in originalMap.Keys.Where(key => !editedMap.ContainsKey(key))) result.Removed.Add(key);
            foreach (KeyValuePair<string, string> entry in editedMap)
            {
                if (!originalMap.TryGetValue(entry.Key, out string originalPath) || !SoundDefinition.PathEquals(originalPath, entry.Value))
                {
                    result.Set[entry.Key] = entry.Value;
                }
            }
            return result;
        }
    }

    /// <summary>
    /// 車両ファイル・サウンド定義ファイルの読み書きを行います。元のファイルは読むだけで書き換えません。
    /// </summary>
    internal static class SoundDefinition
    {
        private static readonly Regex HeaderRegex = new Regex(@"^\s*BveTs\s+Vehicle\s+Sound\s+(?<version>[0-9.]+)\s*(:\s*(?<encoding>\S+))?", RegexOptions.IgnoreCase);
        private static readonly Regex AnyHeaderRegex = new Regex(@"^\s*BveTs\s+[^:]*?(:\s*(?<encoding>\S+))?\s*$", RegexOptions.IgnoreCase);
        private static readonly Regex SectionRegex = new Regex(@"^\s*\[\s*(?<name>[^\]]+?)\s*\]");
        private static readonly Regex EntryRegex = new Regex(@"^\s*(?<key>[^=#;]+?)\s*=\s*(?<value>[^#;]*?)\s*(?<comment>[#;].*)?$");

        public static bool IsRunSection(string sectionName) =>
            string.Equals(sectionName, "Run", StringComparison.OrdinalIgnoreCase) || string.Equals(sectionName, "Rolling", StringComparison.OrdinalIgnoreCase);

        public static bool PathEquals(string a, string b) => string.Equals(NormalizePath(a), NormalizePath(b), StringComparison.OrdinalIgnoreCase);

        public static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            try { return Path.GetFullPath(path); }
            catch { return path; }
        }

        public static string Resolve(string path, string baseDirectory)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;
            if (Path.IsPathRooted(path) || string.IsNullOrEmpty(baseDirectory)) return NormalizePath(path);
            return NormalizePath(Path.Combine(baseDirectory, path));
        }

        /// <summary>BVE の構文ファイルを、1 行目のエンコーディング指定に従って読み込みます (既定は UTF-8)。</summary>
        public static string[] ReadLines(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            Encoding encoding = new UTF8Encoding(false);

            // 1 行目は ASCII として読めるので、そこからエンコーディング指定を取り出す
            int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            string firstLine = Encoding.ASCII.GetString(bytes, start, Math.Min(bytes.Length - start, 256)).Split('\n')[0].TrimEnd('\r');
            Match match = AnyHeaderRegex.Match(firstLine);
            if (match.Success && match.Groups["encoding"].Success)
            {
                try { encoding = Encoding.GetEncoding(match.Groups["encoding"].Value); }
                catch (ArgumentException) { }
            }

            using (StreamReader reader = new StreamReader(new MemoryStream(bytes), encoding, true))
            {
                return reader.ReadToEnd().Replace("\r\n", "\n").Split('\n');
            }
        }

        /// <summary>車両ファイルから Sound = の指定先を読み、絶対パスで返します。指定が無ければ <see langword="null"/>。</summary>
        public static string GetSoundPath(string vehiclePath)
        {
            string directory = Path.GetDirectoryName(vehiclePath);
            foreach (string line in ReadLines(vehiclePath).Skip(1))
            {
                Match match = EntryRegex.Match(line);
                if (match.Success && string.Equals(match.Groups["key"].Value.Trim(), "Sound", StringComparison.OrdinalIgnoreCase))
                {
                    string value = match.Groups["value"].Value.Trim();
                    return value == "" ? null : Resolve(value, directory);
                }
            }
            return null;
        }

        /// <summary>サウンド定義ファイルの走行音セクションを読みます。パスは絶対パスに変換します。</summary>
        public static List<KeyValuePair<string, string>> ReadRunSounds(string soundPath, out string sectionName)
        {
            sectionName = null;
            string directory = Path.GetDirectoryName(soundPath);
            string[] lines = ReadLines(soundPath);

            Match header = HeaderRegex.Match(lines.FirstOrDefault() ?? "");
            sectionName = header.Success && Version.TryParse(header.Groups["version"].Value, out Version version) && version.Major >= 3 ? "Rolling" : "Run";

            Dictionary<string, string> entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string currentSection = null;
            foreach (string line in lines.Skip(1))
            {
                Match section = SectionRegex.Match(line);
                if (section.Success)
                {
                    currentSection = section.Groups["name"].Value;
                    if (IsRunSection(currentSection)) sectionName = currentSection;
                    continue;
                }

                if (!IsRunSection(currentSection)) continue;

                Match entry = EntryRegex.Match(line);
                if (entry.Success) entries[entry.Groups["key"].Value.Trim()] = Resolve(entry.Groups["value"].Value.Trim(), directory);
            }

            return SortEntries(entries);
        }

        public static List<KeyValuePair<string, string>> SortEntries(IEnumerable<KeyValuePair<string, string>> entries) =>
            entries.OrderBy(e => int.TryParse(e.Key, out int n) ? n : int.MaxValue).ThenBy(e => e.Key, StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>
        /// 走行音を差し替えたサウンド定義ファイルを一時フォルダに生成し、そのパスを返します。
        /// 他のセクションの内容はそのまま残し、相対パスは元ファイルの場所を基準にした絶対パスへ書き換えます。
        /// </summary>
        public static string CreateOverriddenFile(string soundPath, RunSoundOverride runOverride)
        {
            string directory = Path.GetDirectoryName(soundPath);
            string[] lines = ReadLines(soundPath);
            List<KeyValuePair<string, string>> runSounds = runOverride.Apply(ReadRunSounds(soundPath, out string runSectionName));

            Match header = HeaderRegex.Match(lines.FirstOrDefault() ?? "");
            string version = header.Success ? header.Groups["version"].Value : "2.00";

            StringBuilder output = new StringBuilder();
            output.Append("BveTs Vehicle Sound ").Append(version).Append(":utf-8\r\n");
            output.Append("# VehicleSelector が自動生成したファイルです。元ファイル: ").Append(soundPath).Append("\r\n");

            string currentSection = null;
            bool runWritten = false;
            foreach (string line in lines.Skip(1))
            {
                Match section = SectionRegex.Match(line);
                if (section.Success)
                {
                    currentSection = section.Groups["name"].Value;
                    output.Append(line).Append("\r\n");

                    if (IsRunSection(currentSection) && !runWritten)
                    {
                        AppendEntries(output, runSounds);
                        runWritten = true;
                    }
                    continue;
                }

                Match entry = EntryRegex.Match(line);
                if (entry.Success)
                {
                    // 走行音セクションの元の行は、上で書き出した内容に置き換える
                    if (IsRunSection(currentSection)) continue;

                    output.Append(entry.Groups["key"].Value.Trim()).Append(" = ").Append(Resolve(entry.Groups["value"].Value.Trim(), directory)).Append("\r\n");
                    continue;
                }

                output.Append(line).Append("\r\n");
            }

            if (!runWritten && runSounds.Count > 0)
            {
                output.Append("\r\n[").Append(runSectionName).Append("]\r\n");
                AppendEntries(output, runSounds);
            }

            string outputDirectory = Path.Combine(Path.GetTempPath(), "VehicleSelector", GetHash(soundPath));
            Directory.CreateDirectory(outputDirectory);
            string outputPath = Path.Combine(outputDirectory, Path.GetFileName(soundPath));
            File.WriteAllText(outputPath, output.ToString(), new UTF8Encoding(false));
            return outputPath;
        }

        private static void AppendEntries(StringBuilder output, IEnumerable<KeyValuePair<string, string>> entries)
        {
            foreach (KeyValuePair<string, string> entry in entries) output.Append(entry.Key).Append(" = ").Append(entry.Value).Append("\r\n");
        }

        private static string GetHash(string text)
        {
            using (SHA1 sha1 = SHA1.Create())
            {
                byte[] hash = sha1.ComputeHash(Encoding.UTF8.GetBytes(text.ToLowerInvariant()));
                return string.Concat(hash.Take(6).Select(b => b.ToString("x2")));
            }
        }
    }
}

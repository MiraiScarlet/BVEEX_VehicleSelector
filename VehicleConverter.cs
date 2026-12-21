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
    /// BVE6 (64bit) でそのままでは読めない車両ファイルを、%TEMP% に変換したコピーとして用意します。元のファイルは変更しません。
    /// <list type="bullet">
    /// <item>古い形式 (BveTs Vehicle 0.03 / 1.00) → 2.00 形式にする (BVE6 はこれらの形式を受け付けない)</item>
    /// <item>ATS プラグインが 32bit 版しかない → 64bit の中継 DLL を「Ats64 =」に指定する
    ///       (BVE6 は 32bit 版しか無いとエラーにして読込を中止する)</item>
    /// </list>
    /// 変換したコピーは別のフォルダに置くため、ファイルの指定はすべて絶対パスにする。
    /// </summary>
    internal static class VehicleConverter
    {
        private static readonly Regex HeaderRegex = new Regex(@"^\s*BveTs\s+Vehicle\s+(?<version>[0-9.]+)", RegexOptions.IgnoreCase);

        /// <summary>値がファイルのパスになっているキー。</summary>
        private static readonly HashSet<string> PathKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "parameters", "performancecurve", "panel", "sound", "motornoise", "ats", "ats32", "ats64",
        };

        private static string RootDirectory => Path.Combine(Path.GetTempPath(), "VehicleSelector", "vehicle");

        /// <summary>BVE6 用に変換したコピーのパスを返します。変換が要らなければ <see langword="null"/>。</summary>
        /// <param name="arrayLength">ATS プラグインに渡す配列の要素数 (中継を使う場合)。</param>
        public static string Convert(string vehiclePath, int arrayLength)
        {
            if (string.IsNullOrEmpty(vehiclePath) || !File.Exists(vehiclePath)) return null;

            List<KeyValuePair<string, string>> entries = ReadEntries(vehiclePath, out bool isOldFormat);
            if (entries is null) return null;

            FindAts(entries, out string ats64, out string ats32);
            bool needsBridge = ats64 is null && ats32 != null;
            if (!isOldFormat && !needsBridge) return null;

            string atsPath = ats64 ?? (needsBridge ? AtsBridge.Prepare(ats32, arrayLength) : null);
            return WriteCopy(vehiclePath, entries, atsPath, needsBridge ? ats32 : null);
        }

        /// <summary>BVE6 で読むために変換が要る車両かどうか。変換は行いません。</summary>
        public static bool NeedsConversion(string vehiclePath)
        {
            if (string.IsNullOrEmpty(vehiclePath) || !File.Exists(vehiclePath)) return false;

            List<KeyValuePair<string, string>> entries = ReadEntries(vehiclePath, out bool isOldFormat);
            if (entries is null) return false;

            FindAts(entries, out string ats64, out string ats32);
            return isOldFormat || (ats64 is null && ats32 != null);
        }

        /// <summary>変換の要否にかかわらず、指定したフォルダに BVE6 用のコピーを作ります。</summary>
        /// <param name="mapSound">サウンド定義のパスを、実際に使うものに置き換える処理。</param>
        public static string ConvertTo(string outputDirectory, string vehiclePath, int arrayLength, Func<string, string> mapSound)
        {
            List<KeyValuePair<string, string>> entries = ReadEntries(vehiclePath, out _)
                ?? throw new InvalidDataException($"BVE の車両ファイルではありません。\n{vehiclePath}");
            entries = entries.Select(e => Is(e.Key, "sound") && File.Exists(e.Value) ? new KeyValuePair<string, string>(e.Key, mapSound(e.Value)) : e).ToList();

            FindAts(entries, out string ats64, out string ats32);
            bool needsBridge = ats64 is null && ats32 != null;
            string atsPath = ats64 ?? (needsBridge ? AtsBridge.Prepare(ats32, arrayLength) : null);
            return WriteCopy(vehiclePath, entries, atsPath, needsBridge ? ats32 : null, outputDirectory);
        }

        /// <summary>ATS プラグインが 32bit 版しかない車両かどうか。変換は行いません。</summary>
        public static bool HasOnly32BitAts(string vehiclePath)
        {
            if (string.IsNullOrEmpty(vehiclePath) || !File.Exists(vehiclePath)) return false;

            List<KeyValuePair<string, string>> entries = ReadEntries(vehiclePath, out _);
            if (entries is null) return false;

            FindAts(entries, out string ats64, out string ats32);
            return ats64 is null && ats32 != null;
        }

        /// <summary>車両ファイルの「キー = 値」を、ファイルの指定を絶対パスにして読みます。車両ファイルでなければ <see langword="null"/>。</summary>
        private static List<KeyValuePair<string, string>> ReadEntries(string vehiclePath, out bool isOldFormat)
        {
            isOldFormat = false;
            string[] lines = SoundDefinition.ReadLines(vehiclePath);
            if (lines.Length == 0) return null;

            Match header = HeaderRegex.Match(lines[0].TrimStart('\uFEFF'));
            if (!header.Success) return null;
            isOldFormat = !header.Groups["version"].Value.StartsWith("2", StringComparison.Ordinal);

            string directory = Path.GetDirectoryName(vehiclePath);
            List<KeyValuePair<string, string>> entries = new List<KeyValuePair<string, string>>();
            foreach (string rawLine in lines.Skip(1))
            {
                string line = StripComment(rawLine).Trim();
                int equal = line.IndexOf('=');
                if (equal <= 0) continue;

                string key = line.Substring(0, equal).Trim();
                string value = line.Substring(equal + 1).Trim();
                if (PathKeys.Contains(key) && value.Length > 0) value = SoundDefinition.Resolve(value, directory);
                entries.Add(new KeyValuePair<string, string>(key, value));
            }

            return entries;
        }

        /// <summary>実際に使える 64bit 版・32bit 版の ATS プラグインを探します。無ければそれぞれ <see langword="null"/>。</summary>
        private static void FindAts(List<KeyValuePair<string, string>> entries, out string ats64, out string ats32)
        {
            ats64 = entries.Where(e => Is(e.Key, "ats64")).Select(e => e.Value).FirstOrDefault(path => File.Exists(path) && AtsBridge.Is64Bit(path));
            ats32 = entries.Where(e => Is(e.Key, "ats32") || Is(e.Key, "ats")).Select(e => e.Value).FirstOrDefault(path => File.Exists(path) && AtsBridge.Is32Bit(path));
        }

        private static string WriteCopy(string vehiclePath, List<KeyValuePair<string, string>> entries, string atsPath, string bridgedPlugin, string outputDirectory = null)
        {
            StringBuilder builder = new StringBuilder();
            builder.Append("BveTs Vehicle 2.00:utf-8\r\n");
            builder.Append($"# VehicleSelector: {vehiclePath} を BVE6 用に変換したコピーです。");
            if (bridgedPlugin != null) builder.Append($" 32bit の ATS プラグイン ({bridgedPlugin}) を中継します。");
            builder.Append("\r\n");

            foreach (KeyValuePair<string, string> entry in entries)
            {
                // ATS の指定はまとめて「Ats64 =」1 行にする
                if (Is(entry.Key, "ats") || Is(entry.Key, "ats32") || Is(entry.Key, "ats64")) continue;
                builder.Append($"{entry.Key} = {entry.Value}\r\n");
            }
            if (atsPath != null) builder.Append($"Ats64 = {atsPath}\r\n");

            outputDirectory = outputDirectory ?? Path.Combine(RootDirectory, Hash(SoundDefinition.NormalizePath(vehiclePath)));
            Directory.CreateDirectory(outputDirectory);
            string outputPath = Path.Combine(outputDirectory, Path.GetFileName(vehiclePath));
            string content = builder.ToString();
            if (!File.Exists(outputPath) || File.ReadAllText(outputPath, Encoding.UTF8) != content)
            {
                File.WriteAllText(outputPath, content, new UTF8Encoding(false));
            }
            return outputPath;
        }

        private static bool Is(string key, string name) => string.Equals(key, name, StringComparison.OrdinalIgnoreCase);

        internal static string StripComment(string line)
        {
            int hash = line.IndexOf('#');
            int semicolon = line.IndexOf(';');
            int cut = hash < 0 ? semicolon : semicolon < 0 ? hash : Math.Min(hash, semicolon);
            return cut < 0 ? line : line.Substring(0, cut);
        }

        private static string Hash(string text)
        {
            using (SHA1 sha1 = SHA1.Create())
            {
                byte[] hash = sha1.ComputeHash(Encoding.UTF8.GetBytes(text.ToLowerInvariant()));
                return string.Concat(hash.Take(6).Select(b => b.ToString("x2")));
            }
        }
    }
}

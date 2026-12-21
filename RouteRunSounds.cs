using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

using BveTypes.ClassWrappers;

namespace VehicleSelector
{
    /// <summary>
    /// 路線で使われている走行音 (RollingNoise.Change) の番号の一覧です。
    /// </summary>
    internal sealed class RouteRunSoundUsage
    {
        /// <summary>番号 → 最初に使われる距離程 [m] (分からなければ <see langword="null"/>)。</summary>
        public SortedDictionary<int, double?> Indices { get; } = new SortedDictionary<int, double?>();

        /// <summary>BVE が読み込んだ結果を記録したものなら <see langword="true"/>、路線ファイルを簡易的に読んだ推定なら <see langword="false"/>。</summary>
        public bool IsRecorded { get; set; }

        /// <summary>簡易読取で、番号が変数や式で書かれていて読めなかった箇所の数。</summary>
        public int UnreadableCount { get; set; }

        /// <summary>簡易読取で、見つからなかった Include 先などの問題。</summary>
        public List<string> Problems { get; } = new List<string>();

        public void Add(int index, double? location)
        {
            if (Indices.TryGetValue(index, out double? current))
            {
                if (current is null || (location != null && location < current)) Indices[index] = location;
            }
            else
            {
                Indices[index] = location;
            }
        }

        /// <summary>複数の路線 (ランダム指定) の結果をまとめます。</summary>
        public static RouteRunSoundUsage Merge(IEnumerable<RouteRunSoundUsage> usages)
        {
            RouteRunSoundUsage merged = new RouteRunSoundUsage { IsRecorded = true };
            bool any = false;
            foreach (RouteRunSoundUsage usage in usages)
            {
                any = true;
                foreach (KeyValuePair<int, double?> entry in usage.Indices) merged.Add(entry.Key, entry.Value);
                merged.IsRecorded &= usage.IsRecorded;
                merged.UnreadableCount += usage.UnreadableCount;
                merged.Problems.AddRange(usage.Problems);
            }
            return any ? merged : null;
        }
    }

    internal static class RouteRunSounds
    {
        private const int MaxIncludeDepth = 32;

        private static readonly Regex DistanceRegex = new Regex(@"^[0-9]+(\.[0-9]*)?$");
        private static readonly Regex IncludeRegex = new Regex(@"^include\s*'(?<path>[^']*)'$", RegexOptions.IgnoreCase);
        private static readonly Regex AssignmentRegex = new Regex(@"^\$(?<name>[^\s=]+)\s*=\s*(?<value>.+)$");
        private static readonly Regex RollingNoiseRegex = new Regex(@"^rollingnoise\s*\.\s*change\s*\((?<arg>.*)\)$", RegexOptions.IgnoreCase);

        /// <summary>
        /// 路線ファイルを簡易的に読み、RollingNoise.Change の番号を拾います。
        /// 番号が数字か、単純に代入された変数で書かれているものだけを読みます (それ以外の式は <see cref="RouteRunSoundUsage.UnreadableCount"/> に数える)。
        /// </summary>
        public static RouteRunSoundUsage Scan(string routePath)
        {
            RouteRunSoundUsage usage = new RouteRunSoundUsage { IsRecorded = false };
            double? distance = 0;
            ScanFile(routePath, Path.GetDirectoryName(routePath), usage, ref distance, new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
            return usage;
        }

        private static void ScanFile(string path, string rootDirectory, RouteRunSoundUsage usage, ref double? distance, Dictionary<string, double> variables, HashSet<string> visiting, int depth)
        {
            if (depth > MaxIncludeDepth || !visiting.Add(SoundDefinition.NormalizePath(path))) return;

            string[] lines;
            try
            {
                lines = SoundDefinition.ReadLines(path);
            }
            catch (Exception ex)
            {
                usage.Problems.Add($"{path}: {ex.Message}");
                visiting.Remove(SoundDefinition.NormalizePath(path));
                return;
            }

            string directory = Path.GetDirectoryName(path);
            int first = lines.Length > 0 && lines[0].TrimStart('﻿').TrimStart().StartsWith("BveTs", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

            foreach (string statement in SplitStatements(lines.Skip(first)))
            {
                if (statement.Length == 0) continue;

                if (DistanceRegex.IsMatch(statement))
                {
                    distance = double.Parse(statement, System.Globalization.CultureInfo.InvariantCulture);
                    continue;
                }

                // 変数への代入。数字か、値の分かる変数を代入しているものだけ覚える
                Match assignment = AssignmentRegex.Match(statement);
                if (assignment.Success)
                {
                    string name = assignment.Groups["name"].Value;
                    double? value = Evaluate(assignment.Groups["value"].Value, variables);
                    if (value is double v) variables[name] = v;
                    else variables.Remove(name);
                    continue;
                }

                Match include = IncludeRegex.Match(statement);
                if (include.Success)
                {
                    // 取り込む側のファイルのフォルダを基準に探し、無ければ大元の路線ファイルのフォルダを基準に探す
                    string includePath = SoundDefinition.Resolve(include.Groups["path"].Value, directory);
                    if (!File.Exists(includePath)) includePath = SoundDefinition.Resolve(include.Groups["path"].Value, rootDirectory);
                    if (File.Exists(includePath)) ScanFile(includePath, rootDirectory, usage, ref distance, variables, visiting, depth + 1);
                    else usage.Problems.Add($"Include 先が見つかりません: {includePath}");
                    continue;
                }

                Match rolling = RollingNoiseRegex.Match(statement);
                if (rolling.Success)
                {
                    double? value = Evaluate(rolling.Groups["arg"].Value, variables);
                    if (value is double v && v >= 0 && v == Math.Floor(v) && v <= int.MaxValue) usage.Add((int)v, distance);
                    else usage.UnreadableCount++;
                    continue;
                }

                // 変数で書かれた距離程は値が分かれば使う。式 ($a + 100; など) は値が分からない
                if (statement.StartsWith("$") && !statement.Contains("=")) distance = Evaluate(statement, variables);
                else if (statement.IndexOf('=') < 0 && statement.IndexOf('.') < 0 && statement.IndexOf('(') < 0) distance = null;
            }

            visiting.Remove(SoundDefinition.NormalizePath(path));
        }

        /// <summary>数字か、値の分かっている変数 ($name) なら値を返します。それ以外の式は <see langword="null"/>。</summary>
        private static double? Evaluate(string expression, Dictionary<string, double> variables)
        {
            string text = expression.Trim();
            while (text.Length >= 2 && text[0] == '(' && text[text.Length - 1] == ')') text = text.Substring(1, text.Length - 2).Trim();

            if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double number)) return number;
            if (text.StartsWith("$") && variables.TryGetValue(text.Substring(1), out double value)) return value;
            return null;
        }

        /// <summary>コメント (# と //) を取り除き、; で区切った文に分けます。文字列 ('...') の中は区切りません。</summary>
        private static IEnumerable<string> SplitStatements(IEnumerable<string> lines)
        {
            StringBuilder current = new StringBuilder();
            foreach (string line in lines)
            {
                bool inString = false;
                for (int i = 0; i < line.Length; i++)
                {
                    char c = line[i];
                    if (c == '\'') inString = !inString;

                    if (!inString)
                    {
                        if (c == '#' || (c == '/' && i + 1 < line.Length && line[i + 1] == '/')) break;
                        if (c == ';')
                        {
                            yield return Normalize(current);
                            current.Clear();
                            continue;
                        }
                    }
                    current.Append(c);
                }
                current.Append(' ');
            }

            string rest = Normalize(current);
            if (rest.Length > 0) yield return rest;
        }

        private static string Normalize(StringBuilder builder) => Regex.Replace(builder.ToString(), @"\s+", " ").Trim();

        /// <summary>BVE が読み込んだ路線データから、走行音の番号と最初の距離程を取り出します。</summary>
        public static RouteRunSoundUsage FromMap(Map map)
        {
            RouteRunSoundUsage usage = new RouteRunSoundUsage { IsRecorded = true };
            MapFunctionList list = map.RollingNoiseObjects;
            for (int i = 0; i < list.Count; i++)
            {
                MapObjectBase item = list[i];
                int? index = GetIntValue(item.Src);
                if (index is int value && value >= 0) usage.Add(value, item.Location);
            }
            return usage;
        }

        private static int? GetIntValue(object src)
        {
            if (src is null) return null;

            try
            {
                return ValueNode<int>.FromSource(src).Value;
            }
            catch
            {
            }

            // ラッパーで読めない場合は、元のオブジェクトの int フィールドを探す
            for (Type type = src.GetType(); type != null && type != typeof(object); type = type.BaseType)
            {
                FieldInfo[] fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .Where(f => f.FieldType == typeof(int)).ToArray();
                if (fields.Length == 1) return (int)fields[0].GetValue(src);
            }
            return null;
        }
    }
}

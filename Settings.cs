using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace VehicleSelector
{
    /// <summary>
    /// 車両の選択履歴と、シナリオごとの前回の選択を保存します。
    /// </summary>
    internal class Settings
    {
        public const int MaxRecentCount = 20;

        private readonly string FilePath;

        /// <summary>最近使った車両ファイル (新しい順)。</summary>
        public List<string> RecentVehicles { get; } = new List<string>();

        /// <summary>シナリオファイルのパス → 前回選んだ車両ファイルのパス。</summary>
        public Dictionary<string, string> LastChoices { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>サウンド定義ファイルのパス (絶対パス) → 走行音の変更内容。</summary>
        public Dictionary<string, RunSoundOverride> RunSoundOverrides { get; } = new Dictionary<string, RunSoundOverride>(StringComparer.OrdinalIgnoreCase);

        /// <summary>路線ファイルのパス (絶対パス) → BVE が読み込んだときに記録した、走行音の番号と最初の距離程。</summary>
        public Dictionary<string, SortedDictionary<int, double?>> RouteRunSounds { get; } = new Dictionary<string, SortedDictionary<int, double?>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>路線で使われる走行音の番号を、記録があれば記録から、無ければ路線ファイルの簡易読取で取得します。</summary>
        public RouteRunSoundUsage GetRouteRunSounds(string routePath)
        {
            if (string.IsNullOrEmpty(routePath)) return null;

            if (RouteRunSounds.TryGetValue(SoundDefinition.NormalizePath(routePath), out SortedDictionary<int, double?> recorded))
            {
                RouteRunSoundUsage usage = new RouteRunSoundUsage { IsRecorded = true };
                foreach (KeyValuePair<int, double?> entry in recorded) usage.Add(entry.Key, entry.Value);
                return usage;
            }

            return File.Exists(routePath) ? VehicleSelector.RouteRunSounds.Scan(routePath) : null;
        }

        public void SetRouteRunSounds(string routePath, RouteRunSoundUsage usage)
        {
            if (string.IsNullOrEmpty(routePath) || usage is null) return;
            RouteRunSounds[SoundDefinition.NormalizePath(routePath)] = new SortedDictionary<int, double?>(usage.Indices);
        }

        public RunSoundOverride GetRunSoundOverride(string soundPath) =>
            soundPath != null && RunSoundOverrides.TryGetValue(SoundDefinition.NormalizePath(soundPath), out RunSoundOverride value) ? value : null;

        public void SetRunSoundOverride(string soundPath, RunSoundOverride value)
        {
            string key = SoundDefinition.NormalizePath(soundPath);
            if (value is null || value.IsEmpty) RunSoundOverrides.Remove(key);
            else RunSoundOverrides[key] = value;
        }

        /// <summary>シナリオ一覧に、車両未指定のシナリオを表示するか。</summary>
        public bool ShowMissingVehicle { get; set; } = true;

        /// <summary>シナリオ一覧に、指定された車両ファイルが見つからないシナリオを表示するか。</summary>
        public bool ShowVehicleNotFound { get; set; } = true;

        /// <summary>シナリオ一覧に、ATS が 32bit 版しかない車両のシナリオを表示するか。</summary>
        public bool ShowAts32 { get; set; } = true;

        /// <summary>車両の選択ダイアログを出さずに、シナリオに指定された車両で読み込むか。</summary>
        public bool UseSpecifiedVehicle { get; set; }

        private Settings(string filePath)
        {
            FilePath = filePath;
        }

        public static Settings Load(string filePath)
        {
            Settings settings = new Settings(filePath);
            if (!File.Exists(filePath)) return settings;

            try
            {
                XElement root = XDocument.Load(filePath).Root;

                XElement scenarioList = root.Element("ScenarioList");
                settings.UseSpecifiedVehicle = string.Equals((string)root.Element("Loading")?.Attribute("UseSpecifiedVehicle"), "true", StringComparison.OrdinalIgnoreCase);
                settings.ShowMissingVehicle = !string.Equals((string)scenarioList?.Attribute("ShowMissingVehicle"), "false", StringComparison.OrdinalIgnoreCase);
                // この項目が無い設定では「車両未指定」に含まれていたので、その状態を引き継ぐ
                string showNotFound = (string)scenarioList?.Attribute("ShowVehicleNotFound");
                settings.ShowVehicleNotFound = showNotFound is null ? settings.ShowMissingVehicle : !string.Equals(showNotFound, "false", StringComparison.OrdinalIgnoreCase);
                settings.ShowAts32 = !string.Equals((string)scenarioList?.Attribute("ShowAts32"), "false", StringComparison.OrdinalIgnoreCase);

                foreach (XElement vehicle in root.Element("Recent")?.Elements("Vehicle") ?? Enumerable.Empty<XElement>())
                {
                    string path = vehicle.Value.Trim();
                    if (path != "" && !settings.RecentVehicles.Contains(path, StringComparer.OrdinalIgnoreCase)) settings.RecentVehicles.Add(path);
                }

                foreach (XElement choice in root.Element("LastChoices")?.Elements("Scenario") ?? Enumerable.Empty<XElement>())
                {
                    string scenario = (string)choice.Attribute("Path");
                    string vehicle = (string)choice.Attribute("Vehicle");
                    if (!string.IsNullOrEmpty(scenario) && !string.IsNullOrEmpty(vehicle)) settings.LastChoices[scenario] = vehicle;
                }

                foreach (XElement sound in root.Element("RunSoundOverrides")?.Elements("Sound") ?? Enumerable.Empty<XElement>())
                {
                    string soundPath = (string)sound.Attribute("Path");
                    if (string.IsNullOrEmpty(soundPath)) continue;

                    RunSoundOverride value = new RunSoundOverride();
                    foreach (XElement set in sound.Elements("Set"))
                    {
                        string key = (string)set.Attribute("Key");
                        string path = (string)set.Attribute("Path");
                        if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(path)) value.Set[key] = path;
                    }
                    foreach (XElement remove in sound.Elements("Remove"))
                    {
                        string key = (string)remove.Attribute("Key");
                        if (!string.IsNullOrEmpty(key)) value.Removed.Add(key);
                    }
                    settings.SetRunSoundOverride(soundPath, value);
                }

                foreach (XElement route in root.Element("RouteRunSounds")?.Elements("Route") ?? Enumerable.Empty<XElement>())
                {
                    string routePath = (string)route.Attribute("Path");
                    if (string.IsNullOrEmpty(routePath)) continue;

                    SortedDictionary<int, double?> indices = new SortedDictionary<int, double?>();
                    foreach (XElement index in route.Elements("Index"))
                    {
                        int? value = (int?)index.Attribute("Value");
                        if (value is null) continue;
                        indices[value.Value] = (double?)index.Attribute("Location");
                    }
                    settings.RouteRunSounds[routePath] = indices;
                }
            }
            catch
            {
                // 壊れた設定ファイルは無視して初期状態から始める
            }

            return settings;
        }

        public void Save()
        {
            XDocument doc = new XDocument(
                new XElement("VehicleSelector",
                    new XElement("Loading", new XAttribute("UseSpecifiedVehicle", UseSpecifiedVehicle)),
                    new XElement("ScenarioList",
                        new XAttribute("ShowMissingVehicle", ShowMissingVehicle),
                        new XAttribute("ShowVehicleNotFound", ShowVehicleNotFound),
                        new XAttribute("ShowAts32", ShowAts32)),
                    new XElement("Recent", RecentVehicles.Select(path => new XElement("Vehicle", path))),
                    new XElement("LastChoices", LastChoices.Select(pair => new XElement("Scenario",
                        new XAttribute("Path", pair.Key),
                        new XAttribute("Vehicle", pair.Value)))),
                    new XElement("RunSoundOverrides", RunSoundOverrides.Select(pair => new XElement("Sound",
                        new XAttribute("Path", pair.Key),
                        pair.Value.Set.Select(e => new XElement("Set", new XAttribute("Key", e.Key), new XAttribute("Path", e.Value))),
                        pair.Value.Removed.Select(key => new XElement("Remove", new XAttribute("Key", key)))))),
                    new XElement("RouteRunSounds", RouteRunSounds.Select(pair => new XElement("Route",
                        new XAttribute("Path", pair.Key),
                        pair.Value.Select(e => new XElement("Index",
                            new XAttribute("Value", e.Key),
                            e.Value is double location ? new XAttribute("Location", location) : null)))))));

            doc.Save(FilePath);
        }

        public void AddRecent(string vehiclePath)
        {
            RecentVehicles.RemoveAll(path => string.Equals(path, vehiclePath, StringComparison.OrdinalIgnoreCase));
            RecentVehicles.Insert(0, vehiclePath);
            if (RecentVehicles.Count > MaxRecentCount) RecentVehicles.RemoveRange(MaxRecentCount, RecentVehicles.Count - MaxRecentCount);
        }

        public void RemoveRecent(string vehiclePath)
        {
            RecentVehicles.RemoveAll(path => string.Equals(path, vehiclePath, StringComparison.OrdinalIgnoreCase));
        }
    }
}

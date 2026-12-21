using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace VehicleSelector
{
    /// <summary>
    /// 車両ファイルからサウンド定義を探して、走行音の編集ダイアログを開きます。
    /// </summary>
    internal static class RunSoundEditor
    {
        /// <summary>編集ダイアログを開きます。開けなかった場合はエラー内容を返します。</summary>
        public static string Edit(IWin32Window owner, string vehiclePath, Settings settings, IReadOnlyList<string> routePaths = null)
        {
            RouteRunSoundUsage routeUsage = null;
            try
            {
                routeUsage = RouteRunSoundUsage.Merge((routePaths ?? new string[0]).Select(settings.GetRouteRunSounds).Where(usage => usage != null));
            }
            catch
            {
                // 路線の番号が取れなくても編集はできるようにする
            }

            if (string.IsNullOrEmpty(vehiclePath)) return "車両が指定されていません。";
            if (!File.Exists(vehiclePath)) return $"車両ファイルが見つかりません。\n{vehiclePath}";

            string soundPath;
            List<KeyValuePair<string, string>> original;
            string sectionName;
            try
            {
                soundPath = SoundDefinition.GetSoundPath(vehiclePath);
                if (soundPath is null) return $"この車両ファイルにはサウンド定義 (Sound = ...) が指定されていません。\n{vehiclePath}";
                if (!File.Exists(soundPath)) return $"サウンド定義ファイルが見つかりません。\n{soundPath}";

                original = SoundDefinition.ReadRunSounds(soundPath, out sectionName);
            }
            catch (Exception ex)
            {
                return $"サウンド定義を読み込めませんでした。\n{ex.Message}";
            }

            using (RunSoundEditForm form = new RunSoundEditForm(vehiclePath, soundPath, sectionName, original, settings.GetRunSoundOverride(soundPath), routeUsage))
            {
                if (form.ShowDialog(owner) == DialogResult.OK) settings.SetRunSoundOverride(soundPath, form.Result);
            }
            return null;
        }
    }
}

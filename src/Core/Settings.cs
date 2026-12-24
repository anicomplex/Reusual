using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Reusual.Core
{
    /// <summary>简单的 key=value 设置存储，保存在 %APPDATA%\OneClickRepair\settings.ini。</summary>
    public static class Settings
    {
        private static readonly Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static string FilePath => Path.Combine(AppPaths.SettingsDir, "settings.ini");

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    var idx = line.IndexOf('=');
                    if (idx <= 0 || line.StartsWith("#")) continue;
                    Values[line.Substring(0, idx).Trim()] = line.Substring(idx + 1).Trim();
                }
            }
            catch { }
        }

        public static void Save()
        {
            try
            {
                var sb = new StringBuilder("# 归常 Reusual 设置\r\n");
                foreach (var kv in Values) sb.Append(kv.Key).Append('=').Append(kv.Value).Append("\r\n");
                File.WriteAllText(FilePath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        public static string Get(string key, string fallback = "")
            => Values.TryGetValue(key, out var v) ? v : fallback;

        public static bool GetBool(string key, bool fallback)
            => Values.TryGetValue(key, out var v) ? v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase) : fallback;

        public static void Set(string key, string value) { Values[key] = value ?? ""; Save(); }
        public static void SetBool(string key, bool value) => Set(key, value ? "1" : "0");
    }
}

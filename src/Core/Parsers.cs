using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Reusual.Core
{
    // 纯文本解析逻辑（不依赖 WPF / WMI，便于单元测试）
    public sealed class DriverStoreEntry
    {
        public string PublishedName { get; set; }
        public string OriginalName { get; set; }
        public string Provider { get; set; }
        public string ClassName { get; set; }
        public string ClassGuid { get; set; }
        public string Version { get; set; }
        public string Signer { get; set; }

        public string ClassKind
        {
            get
            {
                var c = (ClassName ?? "").ToLowerInvariant();
                if (c.Contains("bluetooth") || c.Contains("蓝牙")) return Kind.Info;
                if (c.Contains("print") || c.Contains("打印")) return Kind.Ok;
                return Kind.Muted;
            }
        }
    }

    /// <summary>
    /// 解析 pnputil /enum-drivers 输出。字段标签会随系统语言变化，因此按“值的形态 + 顺序”识别，
    /// 不依赖英文/中文标签文本。
    /// </summary>
    public static class DriverStoreParser
    {
        private static readonly Regex Published = new Regex(@"^oem\d+\.inf$", RegexOptions.IgnoreCase);
        private static readonly Regex Guid = new Regex(@"^\{[0-9a-fA-F\-]{36}\}$");
        // 日期部分随系统区域可能是 06/21/2006、2006/6/21 或 21.06.2006
        private static readonly Regex Version = new Regex(@"^\d{1,4}[/\-.]\d{1,2}[/\-.]\d{1,4}\s+\d+(\.\d+)+");

        public static List<DriverStoreEntry> Parse(string text)
        {
            var list = new List<DriverStoreEntry>();
            if (string.IsNullOrEmpty(text)) return list;
            var blocks = Regex.Split(text.Replace("\r\n", "\n"), @"\n\s*\n");
            foreach (var block in blocks)
            {
                var values = new List<string>();
                foreach (var line in block.Split('\n'))
                {
                    var idx = line.IndexOfAny(new[] { ':', '：' });
                    if (idx <= 0) continue;
                    values.Add(line.Substring(idx + 1).Trim());
                }
                if (values.Count < 4 || !Published.IsMatch(values[0])) continue;
                var e = new DriverStoreEntry
                {
                    PublishedName = values[0],
                    OriginalName = values[1],
                    Provider = values[2],
                    ClassName = values[3],
                };
                for (int i = 4; i < values.Count; i++)
                {
                    if (e.ClassGuid == null && Guid.IsMatch(values[i])) { e.ClassGuid = values[i]; continue; }
                    if (e.Version == null && Version.IsMatch(values[i]))
                    {
                        e.Version = values[i];
                        if (i + 1 < values.Count) e.Signer = values[i + 1];
                        break;
                    }
                }
                list.Add(e);
            }
            return list;
        }
    }

    public static class InfParser
    {
        /// <summary>把 "DriverVer = 12/21/2015,61.180.1.20062" 转换为可比较的 [年,月,日,v1,v2,v3,v4]。</summary>
        public static long[] DriverVerKey(string line)
        {
            var m = Regex.Match(line ?? "", @"DriverVer\s*=\s*(\d{1,2})/(\d{1,2})/(\d{4})\s*,\s*([0-9.]+)", RegexOptions.IgnoreCase);
            if (!m.Success) return new long[] { 0, 0, 0, 0, 0, 0, 0 };
            var parts = m.Groups[4].Value.Split('.').Select(x => long.TryParse(x, out var n) ? n : 0).ToList();
            while (parts.Count < 4) parts.Add(0);
            return new[] { long.Parse(m.Groups[3].Value), long.Parse(m.Groups[1].Value), long.Parse(m.Groups[2].Value), parts[0], parts[1], parts[2], parts[3] };
        }
    }

    /// <summary>powercfg 输出解析。只依赖 GUID 与 0x 数值，与系统语言无关。</summary>
    public static class PowerCfgParser
    {
        /// <summary>从 /getactivescheme 或 /q 的输出中取出第一个 GUID（电源方案）。</summary>
        public static string SchemeGuid(string output)
        {
            var m = Regex.Match(output ?? "", @"[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}");
            return m.Success ? m.Value.ToLowerInvariant() : null;
        }

        /// <summary>从 /q 的输出中取出当前交流、直流值（最后两个行尾的 0x 值）。</summary>
        public static (int Ac, int Dc)? AcDc(string output)
        {
            var hex = Regex.Matches(output ?? "", @"0x([0-9a-fA-F]{8})\s*$", RegexOptions.Multiline).Cast<Match>()
                .Select(m => Convert.ToInt32(m.Groups[1].Value, 16)).ToList();
            return hex.Count < 2 ? ((int, int)?)null : (hex[hex.Count - 2], hex[hex.Count - 1]);
        }
    }

    /// <summary>从蓝牙设备实例 ID 中取出 12 位地址，用于把同一设备的多个节点归到一起。</summary>
    public static class BluetoothId
    {
        public static string Address(string instanceId)
        {
            var id = instanceId ?? "";
            var m = Regex.Match(id, @"\\DEV_([0-9A-F]{12})(\\|$)", RegexOptions.IgnoreCase);
            if (!m.Success) m = Regex.Match(id, @"[&_]([0-9A-F]{12})_C[0-9A-F]{8}$", RegexOptions.IgnoreCase);
            if (!m.Success) m = Regex.Match(id, @"_([0-9A-F]{12})\\", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            var a = m.Groups[1].Value.ToUpperInvariant();
            return a == "000000000000" ? null : a;
        }
    }
}

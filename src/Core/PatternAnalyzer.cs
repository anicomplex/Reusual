using System;
using System.Collections.Generic;
using System.Linq;

namespace Reusual.Core
{
    public static class EventType
    {
        public const string Fault = "fault";
        public const string Recover = "recover";
        public const string Repair = "repair";
        public const string Check = "check";
        public const string Wake = "wake";
        public const string Sleep = "sleep";
        public const string Boot = "boot";
        public const string Update = "update";
    }

    /// <summary>时间线上的一个事件，来自本工具的记录或 Windows 事件日志。</summary>
    public sealed class TimelineEvent
    {
        public DateTime Time { get; set; }
        public string Type { get; set; }
        public string Module { get; set; } = "系统";
        public string Title { get; set; }
        public string Detail { get; set; }
        /// <summary>同一故障的标识，用于判断开始与恢复。</summary>
        public string Key { get; set; }
        /// <summary>时间是否为真实发生时刻。手动体检发现的故障只知道“当时已经坏了”，不能用于规律统计。</summary>
        public bool Exact { get; set; }

        public string TimeText => Time.ToString("MM-dd HH:mm");
        public string TypeText
        {
            get
            {
                switch (Type)
                {
                    case EventType.Fault: return "故障";
                    case EventType.Recover: return "恢复";
                    case EventType.Repair: return "修复";
                    case EventType.Check: return "体检";
                    case EventType.Wake: return "唤醒";
                    case EventType.Sleep: return "睡眠";
                    case EventType.Boot: return "开机";
                    case EventType.Update: return "更新";
                    default: return Type;
                }
            }
        }
        public string Kind
        {
            get
            {
                switch (Type)
                {
                    case EventType.Fault: return Core.Kind.Error;
                    case EventType.Recover: return Core.Kind.Ok;
                    case EventType.Repair: return Core.Kind.Info;
                    case EventType.Update: return Core.Kind.Warn;
                    default: return Core.Kind.Muted;
                }
            }
        }

        public string ToJson() => Json.Write(new Dictionary<string, object>
        {
            ["time"] = Time, ["type"] = Type, ["module"] = Module, ["title"] = Title, ["detail"] = Detail, ["key"] = Key, ["exact"] = Exact,
        });

        public static TimelineEvent FromJson(string line)
        {
            Dictionary<string, object> d;
            try { d = Json.Parse(line) as Dictionary<string, object>; } catch (FormatException) { return null; }
            var t = ChangeRecord.ParseTime(d.Str("time"));
            if (d == null || t == null || string.IsNullOrEmpty(d.Str("type"))) return null;
            return new TimelineEvent
            {
                Time = t.Value, Type = d.Str("type"), Module = d.Str("module") ?? "系统", Title = d.Str("title"), Detail = d.Str("detail"),
                Key = d.Str("key"), Exact = d.TryGetValue("exact", out var x) && x is bool b && b,
            };
        }
    }

    public sealed class Insight
    {
        public string Kind { get; set; } = Core.Kind.Info;
        public string Title { get; set; }
        public string Detail { get; set; }
        /// <summary>规律类型：wake / boot / update / relapse / none，便于测试与命令行输出。</summary>
        public string Code { get; set; }
        public string Module { get; set; }
    }

    /// <summary>
    /// 从时间线中找规律。只报告有足够次数支撑的现象，并始终写出依据；
    /// 时间上吻合不等于因果，文案也只这样表述。
    /// </summary>
    public static class PatternAnalyzer
    {
        public static readonly TimeSpan AfterWindow = TimeSpan.FromMinutes(10);
        public const int MinFaults = 3;

        public static List<Insight> Analyze(IEnumerable<TimelineEvent> source, DateTime now)
        {
            var events = source.Where(e => e != null && e.Time <= now).OrderBy(e => e.Time).ToList();
            var result = new List<Insight>();
            var faults = events.Where(e => e.Type == EventType.Fault && e.Exact).ToList();
            if (events.Count == 0 || faults.Count < MinFaults)
            {
                result.Add(new Insight
                {
                    Code = "none", Kind = Core.Kind.Muted, Title = "还没有足够的故障记录",
                    Detail = $"目前有 {faults.Count} 次时间准确的故障，至少需要 {MinFaults} 次才能判断规律。开启后台守护后会自动记录故障发生的时刻。",
                });
                return result;
            }
            var start = events[0].Time;
            var wakes = Distinct(events.Where(e => e.Type == EventType.Wake));
            var boots = Distinct(events.Where(e => e.Type == EventType.Boot));

            foreach (var g in faults.GroupBy(f => f.Module).OrderByDescending(x => x.Count()))
            {
                var list = g.ToList();
                if (list.Count < MinFaults) continue;
                int before = result.Count;
                var a = After(g.Key, list, wakes, start, now, "wake", "睡眠唤醒", "可以试试在蓝牙/USB 设备的“电源管理”里取消“允许计算机关闭此设备以节约电源”，或更新芯片组与蓝牙驱动。");
                if (a != null) result.Add(a);
                a = After(g.Key, list, boots, start, now, "boot", "开机", "可能与开机时的服务启动顺序或“快速启动”有关，可以试试关闭“快速启动”。");
                if (a != null) result.Add(a);
                a = AfterUpdate(g.Key, list, events, start, now);
                if (a != null) result.Add(a);
                a = Relapse(g.Key, list, events);
                if (a != null) result.Add(a);
                if (result.Count == before)
                    result.Add(new Insight
                    {
                        Code = "none", Module = g.Key, Kind = Core.Kind.Info, Title = $"{g.Key}故障共 {list.Count} 次，暂未发现明显规律",
                        Detail = $"首次 {list[0].TimeText}，最近一次 {list[list.Count - 1].TimeText}。与睡眠唤醒、开机、系统更新都没有明显的时间关联。",
                    });
            }
            if (result.Count == 0)
                result.Add(new Insight { Code = "none", Kind = Core.Kind.Muted, Title = "暂未发现明显规律", Detail = "每个模块的故障次数都还不多，继续观察即可。" });
            return result;
        }

        /// <summary>同一次唤醒会产生多条系统日志，2 分钟内的合并为一次。</summary>
        private static List<DateTime> Distinct(IEnumerable<TimelineEvent> src)
        {
            var list = new List<DateTime>();
            foreach (var t in src.Select(e => e.Time).OrderBy(t => t))
                if (list.Count == 0 || t - list[list.Count - 1] > TimeSpan.FromMinutes(2)) list.Add(t);
            return list;
        }

        private static Insight After(string module, List<TimelineEvent> faults, List<DateTime> marks, DateTime start, DateTime now, string code, string what, string advice)
        {
            if (marks.Count == 0) return null;
            int hit = faults.Count(f => marks.Any(m => f.Time >= m && f.Time - m <= AfterWindow));
            double share = hit / (double)faults.Count;
            if (hit < MinFaults || share < 0.6) return null;
            // 如果这段时间几乎一直在“唤醒后 10 分钟内”，命中率高没有意义
            double span = Math.Max(1, (now - start).TotalMinutes);
            double expected = Math.Min(1, marks.Count * AfterWindow.TotalMinutes / span);
            if (share < expected * 3) return null;
            return new Insight
            {
                Code = code, Module = module, Kind = Core.Kind.Warn, Title = $"{module}故障多发生在{what}之后",
                Detail = $"{faults.Count} 次故障中有 {hit} 次出现在{what}后 {AfterWindow.TotalMinutes:0} 分钟内（期间共{what} {marks.Count} 次）。{advice}",
            };
        }

        private static Insight AfterUpdate(string module, List<TimelineEvent> faults, List<TimelineEvent> events, DateTime start, DateTime now)
        {
            var window = TimeSpan.FromDays(14);
            foreach (var u in events.Where(e => e.Type == EventType.Update).OrderByDescending(e => e.Time))
            {
                if (u.Time - start < TimeSpan.FromDays(5) || now - u.Time < TimeSpan.FromDays(1)) continue; // 前后观察期都要够长
                var after = faults.Where(f => f.Time > u.Time && f.Time - u.Time <= window).ToList();
                int before = faults.Count(f => f.Time <= u.Time && u.Time - f.Time <= window);
                if (after.Count < MinFaults || before > 0) continue;
                var beforeDays = Math.Min(14, (u.Time - start).TotalDays);
                return new Insight
                {
                    Code = "update", Module = module, Kind = Core.Kind.Warn, Title = $"{module}故障从一次系统更新之后开始出现",
                    Detail = $"{u.TimeText} 安装了“{u.Title}”。此前 {beforeDays:0} 天没有故障，之后 {Math.Min(14, (now - u.Time).TotalDays):0} 天内出现 {after.Count} 次。" +
                             "时间上吻合不代表一定是它引起的；可以先重装对应驱动，仍不行再考虑卸载该更新。",
                };
            }
            return null;
        }

        private static Insight Relapse(string module, List<TimelineEvent> faults, List<TimelineEvent> events)
        {
            var repairs = events.Where(e => e.Type == EventType.Repair && e.Module == module).ToList();
            int back = repairs.Count(r => faults.Any(f => f.Time > r.Time && f.Time - r.Time <= TimeSpan.FromHours(24)));
            if (back < 2) return null;
            return new Insight
            {
                Code = "relapse", Module = module, Kind = Core.Kind.Error, Title = $"{module}修好后很快又坏",
                Detail = $"{repairs.Count} 次修复中有 {back} 次在 24 小时内复发。反复复发通常说明软件修复治标不治本，建议检查硬件（网卡、线缆、USB 接口）或 BIOS 版本。",
            };
        }
    }
}

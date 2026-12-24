using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Reusual.Core
{
    /// <summary>故障历史：本工具自己的记录 + Windows 系统日志中的睡眠、开机、更新和驱动错误。</summary>
    public static class HistoryStore
    {
        private const int KeepLines = 4000;
        private static readonly object Gate = new object();
        private static readonly HashSet<string> Active = new HashSet<string>();
        private static bool _loaded;
        private static string FilePath => Path.Combine(AppPaths.SettingsDir, "history.jsonl");

        public static event Action Changed;

        public static void Add(TimelineEvent e)
        {
            lock (Gate)
            {
                EnsureLoaded();
                Track(e);
                try { File.AppendAllText(FilePath, e.ToJson() + "\n", new UTF8Encoding(false)); } catch { }
            }
            ChangeJournal.OnUi(() => Changed?.Invoke());
        }

        private static void Track(TimelineEvent e)
        {
            if (e.Key == null) return;
            if (e.Type == EventType.Fault) Active.Add(e.Key);
            else if (e.Type == EventType.Recover) Active.Remove(e.Key);
        }

        private static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            foreach (var e in ReadOwn()) Track(e);
        }

        private static List<TimelineEvent> ReadOwn()
        {
            try
            {
                if (!File.Exists(FilePath)) return new List<TimelineEvent>();
                var lines = File.ReadAllLines(FilePath, Encoding.UTF8);
                if (lines.Length > KeepLines * 2)
                {
                    lines = lines.Skip(lines.Length - KeepLines).ToArray();
                    var tmp = FilePath + ".tmp";
                    File.WriteAllLines(tmp, lines, new UTF8Encoding(false));
                    File.Replace(tmp, FilePath, null);
                }
                return lines.Where(l => l.Length > 0).Select(TimelineEvent.FromJson).Where(e => e != null).ToList();
            }
            catch { return new List<TimelineEvent>(); }
        }

        public static void Clear()
        {
            lock (Gate) { Active.Clear(); try { File.Delete(FilePath); } catch { } }
            ChangeJournal.OnUi(() => Changed?.Invoke());
        }

        /// <summary>守护实时发现的故障 / 恢复，时间准确。</summary>
        public static void FromGuard(GuardAlert a)
        {
            if (a.Code == "bt.battery") return;
            Add(new TimelineEvent
            {
                Time = DateTime.Now, Type = a.Recovered ? EventType.Recover : EventType.Fault, Module = a.Module, Title = a.Title, Detail = a.Detail,
                Key = "guard|" + a.Module + "|" + a.Key, Exact = true,
            });
        }

        public static void Repair(string module, string title, bool ok)
            => Add(new TimelineEvent { Time = DateTime.Now, Type = EventType.Repair, Module = module, Title = title, Detail = ok ? "完成，复查正常" : "完成，但仍有异常" });

        /// <summary>
        /// 手动体检的结果与上一次对比：新出现的记为故障，消失的记为恢复。
        /// 这时只知道“检查时已经坏了”，所以 Exact=false，不参与规律统计。
        /// </summary>
        public static void FromCheck(IEnumerable<Finding> findings, ICollection<string> modules, int? fullCheckScore)
        {
            var now = DateTime.Now;
            var bad = findings.Where(f => f.Kind == Kind.Error || f.Kind == Kind.Warn).GroupBy(KeyOf).ToDictionary(g => g.Key, g => g.First());
            List<string> known;
            lock (Gate) { EnsureLoaded(); known = Active.ToList(); }
            foreach (var kv in bad)
            {
                if (known.Contains(kv.Key) || known.Any(k => k.StartsWith("guard|" + kv.Value.Module + "|", StringComparison.Ordinal))) continue;
                Add(new TimelineEvent { Time = now, Type = EventType.Fault, Module = kv.Value.Module, Title = kv.Value.Title, Detail = kv.Value.Detail, Key = kv.Key });
            }
            foreach (var k in known.Where(k => k.StartsWith("check|", StringComparison.Ordinal) && !bad.ContainsKey(k)))
            {
                var parts = k.Split('|');
                if (modules.Contains(parts[1])) Add(new TimelineEvent { Time = now, Type = EventType.Recover, Module = parts[1], Title = "已恢复：" + parts[2], Key = k });
            }
            if (fullCheckScore != null) Add(new TimelineEvent { Time = now, Type = EventType.Check, Title = $"全面体检 {fullCheckScore} 分" });
        }

        /// <summary>标题里的数量会变化（“3 个任务出错”→“4 个…”），去掉数字后才能认出是同一个问题。</summary>
        private static string KeyOf(Finding f) => $"check|{f.Module}|{Regex.Replace(f.Title ?? "", @"\d+", "#").Replace("|", " ")}|{f.Target}";

        // ================================================================ 读取
        public static List<TimelineEvent> Load(int days)
        {
            List<TimelineEvent> own;
            lock (Gate) own = ReadOwn();
            var since = DateTime.Now.AddDays(-days);
            // 系统日志读不到时，仍然要显示本工具自己的记录
            IEnumerable<TimelineEvent> windows;
            try { windows = ReadWindows(days); }
            catch (Exception ex) { Log.Warn("系统", "读取 Windows 系统日志失败：" + ex.Message); windows = Enumerable.Empty<TimelineEvent>(); }
            return own.Where(e => e.Time >= since).Concat(windows).OrderByDescending(e => e.Time).ToList();
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static List<TimelineEvent> ReadWindows(int days)
        {
            var result = new List<TimelineEvent>();
            long ms = (long)TimeSpan.FromDays(days).TotalMilliseconds;
            string xpath = "*[System[(" +
                "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=42 or EventID=107 or EventID=506 or EventID=507)) or " +
                "(Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1) or " +
                "(Provider[@Name='Microsoft-Windows-Kernel-General'] and EventID=12) or " +
                "(Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] and EventID=19) or " +
                "(Provider[@Name='Service Control Manager'] and (EventID=7031 or EventID=7034)) or " +
                "Provider[@Name='BTHUSB']) and TimeCreated[timediff(@SystemTime) <= " + ms + "]]]";
            using (var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath) { ReverseDirection = true }))
            {
                int n = 0;
                for (var rec = reader.ReadEvent(); rec != null && n < 5000; rec = reader.ReadEvent(), n++)
                    using (rec) { var e = Map(rec); if (e != null) result.Add(e); }
            }
            return Collapse(result).ToList();
        }

        private static TimelineEvent Map(EventRecord rec)
        {
            if (rec.TimeCreated == null) return null;
            var e = new TimelineEvent { Time = rec.TimeCreated.Value, Exact = true };
            string P(int i) { try { return rec.Properties.Count > i ? Convert.ToString(rec.Properties[i].Value) : ""; } catch { return ""; } }
            switch (rec.ProviderName)
            {
                case "Microsoft-Windows-Kernel-Power":
                    bool sleep = rec.Id == 42 || rec.Id == 506;
                    e.Type = sleep ? EventType.Sleep : EventType.Wake; e.Title = sleep ? "进入睡眠" : "从睡眠中唤醒"; return e;
                case "Microsoft-Windows-Power-Troubleshooter": e.Type = EventType.Wake; e.Title = "从睡眠中唤醒"; return e;
                case "Microsoft-Windows-Kernel-General": e.Type = EventType.Boot; e.Title = "Windows 启动"; return e;
                case "Microsoft-Windows-WindowsUpdateClient":
                    var title = P(0);
                    // 杀毒定义每天都更新，与设备故障无关
                    if (title.Length == 0 || Regex.IsMatch(title, "KB2267602|KB4052623|Defender|安全智能|Security Intelligence|定义更新", RegexOptions.IgnoreCase)) return null;
                    e.Type = EventType.Update; e.Title = title; return e;
                case "Service Control Manager":
                    if (!Regex.IsMatch(P(0), "Spooler|后台处理|后台打印", RegexOptions.IgnoreCase)) return null;
                    e.Type = EventType.Fault; e.Module = "打印机"; e.Title = "后台打印服务意外终止"; e.Detail = "来自 Windows 系统日志"; return e;
                case "BTHUSB":
                    // 16 / 18 是配对认证类信息，不是适配器故障
                    if (rec.Level == null || rec.Level > 2 || rec.Level == 0 || rec.Id == 16 || rec.Id == 18) return null;
                    e.Type = EventType.Fault; e.Module = "蓝牙"; e.Title = $"蓝牙驱动报告错误（事件 {rec.Id}）"; e.Detail = "来自 Windows 系统日志"; return e;
                default: return null;
            }
        }

        /// <summary>同类事件短时间内会连续写多条，合并为一次（唤醒 2 分钟，驱动错误 10 分钟）。</summary>
        private static IEnumerable<TimelineEvent> Collapse(List<TimelineEvent> src)
        {
            foreach (var g in src.GroupBy(e => e.Type + e.Module))
            {
                var gap = g.First().Type == EventType.Fault ? TimeSpan.FromMinutes(10) : g.First().Type == EventType.Update ? TimeSpan.Zero : TimeSpan.FromMinutes(2);
                DateTime? last = null;
                foreach (var e in g.OrderBy(x => x.Time))
                {
                    if (last == null || e.Time - last.Value > gap || g.Key.StartsWith(EventType.Update, StringComparison.Ordinal)) yield return e;
                    last = e.Time;
                }
            }
        }
    }
}

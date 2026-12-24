using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Reusual.Core
{
    /// <summary>修改类型。只有这里列出的类型才可能被自动撤销。</summary>
    public static class ChangeKind
    {
        public const string ServiceStart = "service.start";
        public const string UsbPower = "power.usb";
        public const string RegDword = "reg.dword";
        public const string PrinterProp = "printer.prop";
        public const string PrinterDefault = "printer.default";
        public const string DriverDelete = "driver.delete";
        public const string Firewall = "firewall.rules";
        public const string EventLog = "eventlog";
        /// <summary>仅作记录，无法自动撤销（例如删除设备实例）。</summary>
        public const string Info = "info";
    }

    /// <summary>一次系统修改：改了什么、原来是什么、改成了什么。</summary>
    public sealed class ChangeRecord : Observable
    {
        public const string Absent = "(不存在)";

        private DateTime? _undoneAt;
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public DateTime Time { get; set; } = DateTime.Now;
        public string Task { get; set; }
        public string Module { get; set; }
        public string Kind { get; set; }
        public string Title { get; set; }
        public string Target { get; set; }
        public string Note { get; set; }
        public Dictionary<string, string> Old { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> New { get; set; } = new Dictionary<string, string>();

        public DateTime? UndoneAt
        {
            get => _undoneAt;
            set { if (Set(ref _undoneAt, value)) { Raise(nameof(Undone)); Raise(nameof(CanUndo)); Raise(nameof(StateText)); Raise(nameof(StateKind)); } }
        }

        public bool Undone => _undoneAt.HasValue;
        public bool CanUndo => !Undone && Kind != ChangeKind.Info && JournalRules.Validate(this) == null;
        public string TimeText => Time.ToString("MM-dd HH:mm");
        public string StateText => Undone ? "已撤销" : Kind == ChangeKind.Info ? "仅记录" : CanUndo ? "可撤销" : "记录无效";
        public string StateKind => Undone ? Core.Kind.Muted : CanUndo ? Core.Kind.Ok : Kind == ChangeKind.Info ? Core.Kind.Muted : Core.Kind.Warn;

        /// <summary>“原值 → 新值”。</summary>
        public string DiffText
        {
            get
            {
                if (Kind == ChangeKind.Info) return Note ?? "";
                if (Kind == ChangeKind.DriverDelete) return "已导出备份：" + (Old.TryGetValue("folder", out var f) ? f : "");
                if (Kind == ChangeKind.Firewall) return $"启用了 {New.Values.FirstOrDefault()?.Split(';').Length ?? 0} 条“文件和打印机共享”规则";
                var parts = New.Select(kv => $"{Label(kv.Key)}{(Old.TryGetValue(kv.Key, out var o) ? Pretty(kv.Key, o) : "?")} → {Pretty(kv.Key, kv.Value)}");
                return string.Join("；", parts);
            }
        }

        private static string Label(string key)
        {
            switch (key)
            {
                case "ac": return "交流 ";
                case "dc": return "电池 ";
                case "start": return "启动类型 ";
                case "PrintProcessor": return "处理器 ";
                case "Datatype": return "数据类型 ";
                case "EnableBIDI": return "双向支持 ";
                case "WorkOffline": return "脱机使用 ";
                default: return "";
            }
        }

        private static string Pretty(string key, string v)
        {
            switch (v)
            {
                case Absent: return "未设置（系统默认）";
                case "Disabled": return "禁用";
                case "Manual": return "手动";
                case "Automatic": return "自动";
                case "True": return "开";
                case "False": return "关";
            }
            if (key == "ac" || key == "dc") return v == "0" ? "禁用" : "启用";
            return v;
        }

        // ---------------------------------------------------------------- 序列化
        public string ToJson() => Json.Write(new Dictionary<string, object>
        {
            ["id"] = Id, ["time"] = Time, ["task"] = Task, ["module"] = Module, ["kind"] = Kind, ["title"] = Title,
            ["target"] = Target, ["note"] = Note, ["old"] = Old, ["new"] = New,
        });

        public static ChangeRecord FromJson(Dictionary<string, object> d)
        {
            if (d == null || string.IsNullOrEmpty(d.Str("id")) || string.IsNullOrEmpty(d.Str("kind"))) return null;
            return new ChangeRecord
            {
                Id = d.Str("id"), Task = d.Str("task"), Module = d.Str("module"), Kind = d.Str("kind"), Title = d.Str("title"),
                Target = d.Str("target"), Note = d.Str("note"), Time = ParseTime(d.Str("time")) ?? DateTime.MinValue,
                Old = ToMap(d.Obj("old")), New = ToMap(d.Obj("new")),
            };
        }

        /// <summary>从台账的所有行还原记录；{"undo":id} 行表示已撤销。坏行直接跳过。</summary>
        public static List<ChangeRecord> Replay(IEnumerable<string> lines)
        {
            var list = new List<ChangeRecord>();
            var byId = new Dictionary<string, ChangeRecord>();
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                Dictionary<string, object> d;
                try { d = Json.Parse(line) as Dictionary<string, object>; } catch (FormatException) { continue; }
                if (d == null) continue;
                var undo = d.Str("undo");
                if (undo != null)
                {
                    if (byId.TryGetValue(undo, out var target)) target.UndoneAt = ParseTime(d.Str("time")) ?? DateTime.Now;
                    continue;
                }
                var r = FromJson(d);
                if (r == null || byId.ContainsKey(r.Id)) continue;
                byId[r.Id] = r;
                list.Add(r);
            }
            return list;
        }

        public static DateTime? ParseTime(string s)
            => DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? (t.Kind == DateTimeKind.Utc ? t.ToLocalTime() : t) : (DateTime?)null;

        private static Dictionary<string, string> ToMap(Dictionary<string, object> d)
            => d == null ? new Dictionary<string, string>() : d.Keys.ToDictionary(k => k, k => d.Str(k) ?? "");
    }

    /// <summary>
    /// 撤销前的白名单校验。台账是普通文件，而撤销以管理员身份执行，
    /// 所以绝不按台账内容去改任意服务或注册表项，只接受本工具自己会改的那些目标与取值。
    /// </summary>
    public static class JournalRules
    {
        public const string RegPrint = @"SYSTEM\CurrentControlSet\Control\Print|RpcAuthnLevelPrivacyEnabled";
        public const string RegRpcClient = @"SOFTWARE\Policies\Microsoft\Windows NT\Printers\RPC|RpcUseNamedPipeProtocol";
        public const string RegRpcListener = @"SOFTWARE\Policies\Microsoft\Windows NT\Printers\RPC|RpcProtocols";
        public const string PrintOperationalLog = "Microsoft-Windows-PrintService/Operational";

        private static readonly HashSet<string> Services = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bthserv", "BTAGService", "BthAvctpSvc", "DeviceAssociationService", "DeviceInstall", "PlugPlay", "RmSvc",
            "Spooler", "LanmanServer", "LanmanWorkstation",
        };
        private static readonly HashSet<string> RegValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { RegPrint, RegRpcClient, RegRpcListener };
        private static readonly HashSet<string> StartTypes = new HashSet<string> { "Disabled", "Manual", "Automatic" };
        private static readonly Regex GuidRx = new Regex(@"^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$");
        private static readonly Regex TokenRx = new Regex(@"^[A-Za-z0-9 _.\-\[\]]{1,64}$");
        private static readonly Regex RuleRx = new Regex(@"^[A-Za-z0-9_.\-{}]{1,120}(;[A-Za-z0-9_.\-{}]{1,120})*$");
        private static readonly Regex ExportRx = new Regex(@"^oem\d+-\d{8}-\d{6}$", RegexOptions.IgnoreCase);

        /// <summary>返回 null 表示可以撤销，否则返回拒绝原因。</summary>
        public static string Validate(ChangeRecord r)
        {
            if (r == null) return "记录为空";
            string Old(string k) => r.Old != null && r.Old.TryGetValue(k, out var v) ? v : null;
            switch (r.Kind)
            {
                case ChangeKind.ServiceStart:
                    if (!Services.Contains(r.Target ?? "")) return "不在允许撤销的服务清单内";
                    return StartTypes.Contains(Old("start") ?? "") ? null : "原启动类型未知";
                case ChangeKind.UsbPower:
                    if (!GuidRx.IsMatch(r.Target ?? "")) return "电源方案标识无效";
                    return IsBit(Old("ac")) && IsBit(Old("dc")) ? null : "原电源设置未知";
                case ChangeKind.RegDword:
                    if (!RegValues.Contains(r.Target ?? "")) return "不在允许撤销的注册表项清单内";
                    var v = Old("value");
                    return v == ChangeRecord.Absent || uint.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? null : "原值未知";
                case ChangeKind.PrinterProp:
                    if (!IsPrinterName(r.Target)) return "打印机名称无效";
                    if (r.Old == null || r.Old.Count == 0) return "原值未知";
                    foreach (var kv in r.Old)
                    {
                        if (kv.Key == "EnableBIDI" || kv.Key == "WorkOffline") { if (kv.Value != "True" && kv.Value != "False") return "原值无效"; }
                        else if (kv.Key == "PrintProcessor" || kv.Key == "Datatype") { if (!TokenRx.IsMatch(kv.Value ?? "")) return "原值无效"; }
                        else return "未知的打印机属性";
                    }
                    return null;
                case ChangeKind.PrinterDefault: return IsPrinterName(Old("name")) ? null : "原默认打印机未知";
                case ChangeKind.DriverDelete: return ExportRx.IsMatch(Old("folder") ?? "") ? null : "备份目录无效";
                case ChangeKind.Firewall: return RuleRx.IsMatch(r.New != null && r.New.TryGetValue("rules", out var n) ? n ?? "" : "") ? null : "防火墙规则名无效";
                case ChangeKind.EventLog: return r.Target == PrintOperationalLog ? null : "不在允许撤销的日志清单内";
                case ChangeKind.Info: return "这类操作无法自动撤销";
                default: return "未知的修改类型";
            }
        }

        private static bool IsBit(string v) => v == "0" || v == "1";
        private static bool IsPrinterName(string n) => !string.IsNullOrWhiteSpace(n) && n.Length <= 260 && !n.Any(char.IsControl) && n.IndexOf('"') < 0;
    }
}

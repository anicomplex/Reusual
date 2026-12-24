using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Reusual.Core
{
    public abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }

        protected void Raise([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>状态类别：ok / warn / error / info / muted，驱动 UI 中的颜色。</summary>
    public static class Kind
    {
        public const string Ok = "ok";
        public const string Warn = "warn";
        public const string Error = "error";
        public const string Info = "info";
        public const string Muted = "muted";
    }

    // ------------------------------------------------------------------ 诊断发现
    public sealed class Finding
    {
        public string Kind { get; set; } = Core.Kind.Info;
        public string Module { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
        /// <summary>可选：对应的一键处理动作标识，由 UI 映射到具体操作。</summary>
        public string FixAction { get; set; }
        public string FixLabel { get; set; }
        /// <summary>动作目标，例如打印机名称。</summary>
        public string Target { get; set; }
        public bool HasFix => !string.IsNullOrEmpty(FixAction);
    }

    // ------------------------------------------------------------------ 修复步骤
    public enum StepState { Pending, Running, Done, Skipped, Warning, Failed }

    public sealed class RepairStep : Observable
    {
        private StepState _state = StepState.Pending;
        private string _detail;
        private TimeSpan? _elapsed;

        public string Title { get; set; }

        public StepState State
        {
            get => _state;
            set { if (Set(ref _state, value)) { Raise(nameof(StateKey)); Raise(nameof(StateText)); } }
        }

        public string Detail { get => _detail; set => Set(ref _detail, value); }

        public TimeSpan? Elapsed
        {
            get => _elapsed;
            set { if (Set(ref _elapsed, value)) Raise(nameof(ElapsedText)); }
        }

        public string ElapsedText => _elapsed.HasValue ? $"{_elapsed.Value.TotalSeconds:0.0}s" : "";
        public string StateKey => State.ToString().ToLowerInvariant();

        public string StateText
        {
            get
            {
                switch (State)
                {
                    case StepState.Running: return "进行中";
                    case StepState.Done: return "完成";
                    case StepState.Skipped: return "跳过";
                    case StepState.Warning: return "注意";
                    case StepState.Failed: return "失败";
                    default: return "等待";
                }
            }
        }
    }

    // ------------------------------------------------------------------ 设备
    public sealed class PnpDeviceInfo
    {
        public string Name { get; set; }
        public string InstanceId { get; set; }
        public string Class { get; set; }
        public string Status { get; set; }
        public int ProblemCode { get; set; }
        public bool Present { get; set; } = true;
        public string Manufacturer { get; set; }
        public string Service { get; set; }

        // 驱动详情（按需加载）
        public string DriverVersion { get; set; }
        public string DriverProvider { get; set; }
        public string DriverInf { get; set; }
        public string DriverDate { get; set; }

        public bool IsOk => Present && string.Equals(Status, "OK", StringComparison.OrdinalIgnoreCase) && ProblemCode == 0;

        public string Kind
        {
            get
            {
                if (!Present) return Core.Kind.Muted;
                if (IsOk) return Core.Kind.Ok;
                if (ProblemCode == 22) return Core.Kind.Warn; // 已禁用
                return Core.Kind.Error;
            }
        }

        public string StatusText
        {
            get
            {
                if (!Present) return "未连接";
                if (IsOk) return "正常";
                if (ProblemCode == 22) return "已禁用";
                return ProblemCode > 0 ? $"异常 · 代码 {ProblemCode}" : "异常";
            }
        }

        public string ProblemText => ProblemCodes.Describe(ProblemCode);
        public bool IsIntel => (Name ?? "").IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0
                               || (InstanceId ?? "").IndexOf("VID_8087", StringComparison.OrdinalIgnoreCase) >= 0;

        public string DriverSummary
        {
            get
            {
                if (string.IsNullOrEmpty(DriverVersion) && string.IsNullOrEmpty(DriverProvider)) return "驱动信息未读取";
                var s = $"{DriverProvider} {DriverVersion}".Trim();
                if (!string.IsNullOrEmpty(DriverDate)) s += $" · {DriverDate}";
                if (!string.IsNullOrEmpty(DriverInf)) s += $" · {DriverInf}";
                return s;
            }
        }
    }

    public static class ProblemCodes
    {
        private static readonly Dictionary<int, string> Map = new Dictionary<int, string>
        {
            [0] = "设备运行正常",
            [1] = "设备配置不正确（代码 1）",
            [3] = "驱动程序可能已损坏或内存不足（代码 3）",
            [10] = "设备无法启动（代码 10）——常见于驱动异常或固件挂起",
            [12] = "找不到足够的可用资源（代码 12）",
            [14] = "需要重启计算机才能正常工作（代码 14）",
            [18] = "需要重新安装驱动程序（代码 18）",
            [19] = "注册表配置信息不完整或已损坏（代码 19）",
            [21] = "Windows 正在删除此设备（代码 21）",
            [22] = "设备已被禁用（代码 22）",
            [24] = "设备不存在、工作不正常或未安装全部驱动（代码 24）",
            [28] = "未安装设备驱动程序（代码 28）",
            [29] = "设备已被固件禁用（代码 29）",
            [31] = "Windows 无法加载此设备所需的驱动（代码 31）",
            [32] = "驱动服务已被禁用（代码 32）",
            [37] = "驱动初始化失败（代码 37）",
            [38] = "旧驱动实例仍在内存中，无法加载（代码 38）",
            [39] = "驱动可能已损坏或丢失（代码 39）",
            [41] = "驱动已加载但找不到硬件（代码 41）",
            [43] = "设备报告了问题并被停止（代码 43）",
            [45] = "设备当前未连接到计算机（代码 45）",
            [47] = "设备已准备安全移除（代码 47）",
            [48] = "驱动已被阻止启动（代码 48）",
            [52] = "驱动数字签名无法验证（代码 52）",
        };

        public static string Describe(int code)
            => Map.TryGetValue(code, out var s) ? s : $"设备问题代码 {code}";
    }

    public sealed class ServiceInfo
    {
        public string Name { get; set; }
        public string DisplayName { get; set; }
        public string Status { get; set; }
        public string StartType { get; set; }
        public bool Exists { get; set; } = true;
        public bool Required { get; set; } = true;

        public bool Running => Status == "Running";
        public string Kind => !Exists ? Core.Kind.Muted : Running ? Core.Kind.Ok : StartType == "Disabled" ? Core.Kind.Error : Core.Kind.Warn;

        public string StatusText
        {
            get
            {
                if (!Exists) return "不存在";
                switch (Status)
                {
                    case "Running": return "运行中";
                    case "Stopped": return "已停止";
                    case "StartPending": return "正在启动";
                    case "StopPending": return "正在停止";
                    case "Paused": return "已暂停";
                    default: return Status;
                }
            }
        }

        public string StartTypeText
        {
            get
            {
                switch (StartType)
                {
                    case "Automatic": return "自动";
                    case "Manual": return "手动";
                    case "Disabled": return "禁用";
                    case "Boot": return "引导";
                    case "System": return "系统";
                    default: return StartType ?? "";
                }
            }
        }
    }

    // ------------------------------------------------------------------ 打印机
    public sealed class PrinterInfo : Observable
    {
        private bool _selected;
        public string Name { get; set; }
        public bool IsDefault { get; set; }
        public bool WorkOffline { get; set; }
        public bool EnableBidi { get; set; }
        public string DriverName { get; set; }
        public string PortName { get; set; }
        public string PrintProcessor { get; set; }
        public string DataType { get; set; }
        public int PrinterStatus { get; set; }
        public int ExtendedStatus { get; set; }
        public int DetectedErrorState { get; set; }
        public bool IsNetwork { get; set; }
        public bool IsShared { get; set; }
        public bool IsPaused { get; set; }
        public string Location { get; set; }
        public string Comment { get; set; }
        public int JobCount { get; set; }
        public int ErrorJobCount { get; set; }

        public bool IsSelected { get => _selected; set => Set(ref _selected, value); }

        public bool IsVirtual
        {
            get
            {
                var n = (Name + " " + DriverName + " " + PortName).ToLowerInvariant();
                return n.Contains("pdf") || n.Contains("xps") || n.Contains("onenote") || n.Contains("fax") ||
                       n.Contains("传真") || (PortName ?? "").StartsWith("PORTPROMPT", StringComparison.OrdinalIgnoreCase) ||
                       (PortName ?? "").Equals("nul:", StringComparison.OrdinalIgnoreCase);
            }
        }

        public bool IsHpCp1020 => System.Text.RegularExpressions.Regex.IsMatch(Name + " " + DriverName, "CP1020|CP1025", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        public string ConnectionText
        {
            get
            {
                var p = PortName ?? "";
                if (p.StartsWith("USB", StringComparison.OrdinalIgnoreCase)) return "USB";
                if (p.StartsWith("WSD", StringComparison.OrdinalIgnoreCase)) return "WSD 网络";
                if (p.StartsWith("IP_", StringComparison.OrdinalIgnoreCase) || System.Text.RegularExpressions.Regex.IsMatch(p, @"^\d+\.\d+\.\d+\.\d+")) return "TCP/IP";
                if (p.StartsWith("\\\\")) return "共享";
                if (p.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) return "并口";
                if (IsVirtual) return "虚拟";
                return IsNetwork ? "网络" : "本地";
            }
        }

        public string Kind
        {
            get
            {
                if (ErrorJobCount > 0 || HardError) return Core.Kind.Error;
                if (WorkOffline || IsPaused || PrinterStatus == 7 || DetectedErrorState == 3 || DetectedErrorState == 5 || DetectedErrorState == 9) return Core.Kind.Warn;
                if (JobCount > 0) return Core.Kind.Info;
                return Core.Kind.Ok;
            }
        }

        public string StatusText
        {
            get
            {
                if (ErrorJobCount > 0) return "任务出错";
                if (WorkOffline || PrinterStatus == 7) return "脱机";
                if (IsPaused) return "已暂停";
                switch (DetectedErrorState)
                {
                    case 3: return "纸张不足";
                    case 9: return "脱机";
                    case 4: return "缺纸";
                    case 5: return "碳粉不足";
                    case 6: return "无碳粉";
                    case 7: return "舱门打开";
                    case 8: return "卡纸";
                    case 10: return "需要维护";
                    case 11: return "出纸盒已满";
                }
                if (PrinterStatus == 4) return "正在打印";
                if (PrinterStatus == 5) return "预热中";
                if (JobCount > 0) return $"{JobCount} 个任务";
                return "就绪";
            }
        }

        public bool HardError => DetectedErrorState == 4 || DetectedErrorState == 6 || DetectedErrorState == 7 ||
                                 DetectedErrorState == 8 || DetectedErrorState == 10 || DetectedErrorState == 11;

        public string JobsText => JobCount == 0 ? "队列空闲" : $"{JobCount} 个任务";
    }

    public sealed class PrintJobInfo
    {
        public string PrinterName { get; set; }
        public int JobId { get; set; }
        public string Document { get; set; }
        public string Owner { get; set; }
        public string Status { get; set; }
        public int StatusMask { get; set; }
        public int TotalPages { get; set; }
        public int PagesPrinted { get; set; }
        public long Size { get; set; }
        public DateTime? Submitted { get; set; }

        public bool HasError => (StatusMask & (0x2 | 0x40 | 0x400 | 0x800)) != 0 || (Status ?? "").IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0;
        public bool IsPaused => (StatusMask & 0x1) != 0;
        public string Kind => HasError ? Core.Kind.Error : IsPaused ? Core.Kind.Warn : (StatusMask & 0x10) != 0 ? Core.Kind.Info : Core.Kind.Muted;

        public string StatusText
        {
            get
            {
                if ((StatusMask & 0x2) != 0) return "错误";
                if ((StatusMask & 0x400) != 0) return "需要处理";
                if ((StatusMask & 0x40) != 0) return "缺纸";
                if ((StatusMask & 0x20) != 0) return "脱机";
                if ((StatusMask & 0x4) != 0) return "正在删除";
                if ((StatusMask & 0x1) != 0) return "已暂停";
                if ((StatusMask & 0x10) != 0) return "正在打印";
                if ((StatusMask & 0x8) != 0) return "正在后台处理";
                if ((StatusMask & 0x80) != 0) return "已打印";
                return string.IsNullOrEmpty(Status) ? "排队中" : Status;
            }
        }

        public string PagesText => TotalPages > 0 ? $"{PagesPrinted}/{TotalPages}" : "-";
        public string SizeText => FormatBytes(Size);
        public string SubmittedText => Submitted?.ToString("MM-dd HH:mm:ss") ?? "";

        public static string FormatBytes(long bytes)
        {
            if (bytes <= 0) return "-";
            string[] units = { "B", "KB", "MB", "GB" };
            double v = bytes; int u = 0;
            while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
            return u == 0 ? $"{v:0} {units[u]}" : $"{v:0.0} {units[u]}";
        }
    }

    // ------------------------------------------------------------------ 系统
    public sealed class SystemSnapshot
    {
        public string ComputerName { get; set; }
        public string Manufacturer { get; set; }
        public string Model { get; set; }
        public string OsName { get; set; }
        public string OsVersion { get; set; }
        public string OsBuild { get; set; }
        public string DisplayVersion { get; set; }
        public string Architecture { get; set; }
        public string Bios { get; set; }
        public string Cpu { get; set; }
        public string Memory { get; set; }
        public DateTime? LastBoot { get; set; }
        public int BuildNumber { get; set; }

        public string OsText => $"{OsName} {DisplayVersion}".Trim();
        public string BuildText => string.IsNullOrEmpty(OsBuild) ? OsVersion : $"Build {OsBuild}";
        public string UptimeText
        {
            get
            {
                if (!LastBoot.HasValue) return "未知";
                var span = DateTime.Now - LastBoot.Value;
                if (span.TotalDays >= 1) return $"{(int)span.TotalDays} 天 {span.Hours} 小时";
                return $"{span.Hours} 小时 {span.Minutes} 分";
            }
        }
    }

    public sealed class KeyValueItem
    {
        public KeyValueItem() { }
        public KeyValueItem(string key, string value, string kind = null) { Key = key; Value = value; Kind = kind ?? Core.Kind.Muted; }
        public string Key { get; set; }
        public string Value { get; set; }
        public string Kind { get; set; } = Core.Kind.Muted;
    }
}

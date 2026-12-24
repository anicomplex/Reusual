using System;
using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace Reusual.Core
{
    public enum LogLevel { Info, Success, Warning, Error, Step, Output }

    public sealed class LogEntry
    {
        public DateTime Time { get; set; }
        public LogLevel Level { get; set; }
        public string Module { get; set; }
        public string Message { get; set; }

        public string TimeText => Time.ToString("HH:mm:ss");
        public string LevelKey => Level.ToString().ToLowerInvariant();
        public string LevelText
        {
            get
            {
                switch (Level)
                {
                    case LogLevel.Success: return "成功";
                    case LogLevel.Warning: return "警告";
                    case LogLevel.Error: return "错误";
                    case LogLevel.Step: return "步骤";
                    case LogLevel.Output: return "输出";
                    default: return "信息";
                }
            }
        }

        public override string ToString() => $"[{TimeText}] [{LevelText}] [{Module}] {Message}";
    }

    /// <summary>
    /// 全局日志中心。任何线程都可以写入，UI 线程上的集合会自动同步。
    /// </summary>
    public static class Log
    {
        private const int MaxEntries = 30000;
        public static ObservableCollection<LogEntry> Entries { get; } = new ObservableCollection<LogEntry>();
        public static event Action<LogEntry> Added;

        private static Dispatcher UiDispatcher => Application.Current?.Dispatcher;

        public static void Write(LogLevel level, string module, string message)
        {
            if (message == null) return;
            var entry = new LogEntry { Time = DateTime.Now, Level = level, Module = module ?? "系统", Message = message };
            var d = UiDispatcher;
            if (d == null || d.CheckAccess()) Append(entry);
            else d.BeginInvoke(new Action(() => Append(entry)), DispatcherPriority.Background);
        }

        private static void Append(LogEntry entry)
        {
            Entries.Add(entry);
            while (Entries.Count > MaxEntries) Entries.RemoveAt(0);
            Added?.Invoke(entry);
        }

        public static void Info(string module, string msg) => Write(LogLevel.Info, module, msg);
        public static void Ok(string module, string msg) => Write(LogLevel.Success, module, msg);
        public static void Warn(string module, string msg) => Write(LogLevel.Warning, module, msg);
        public static void Error(string module, string msg) => Write(LogLevel.Error, module, msg);
        public static void Step(string module, string msg) => Write(LogLevel.Step, module, msg);

        /// <summary>多行命令输出逐行写入（去掉空行）。</summary>
        public static void Output(string module, string text, string indent = "  ")
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.TrimEnd();
                if (line.Trim().Length == 0) continue;
                Write(LogLevel.Output, module, indent + line);
            }
        }

        public static void Clear()
        {
            var d = UiDispatcher;
            if (d == null || d.CheckAccess()) Entries.Clear();
            else d.BeginInvoke(new Action(() => Entries.Clear()));
        }

        public static string ExportText()
        {
            var sb = new StringBuilder();
            foreach (var e in Entries) sb.AppendLine(e.ToString());
            return sb.ToString();
        }
    }
}

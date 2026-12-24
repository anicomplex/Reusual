using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;

namespace Reusual.Core
{
    /// <summary>
    /// 修改台账：每次真正改动系统后追加一行（只追加、不改写，程序中途退出也不会损坏已有记录）。
    /// </summary>
    public static class ChangeJournal
    {
        private static readonly object Gate = new object();
        private static string FilePath => Path.Combine(AppPaths.SettingsDir, "changes.jsonl");

        /// <summary>最新的在最前。只在界面线程上修改。</summary>
        public static ObservableCollection<ChangeRecord> Records { get; } = new ObservableCollection<ChangeRecord>();
        /// <summary>当前任务名，由 AppState.RunAsync 设置，记入每条修改。</summary>
        public static string CurrentTask { get; set; }

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                Records.Clear();
                foreach (var r in ChangeRecord.Replay(File.ReadAllLines(FilePath, Encoding.UTF8)).AsEnumerable().Reverse()) Records.Add(r);
            }
            catch (Exception ex) { Log.Warn("系统", "读取修改记录失败：" + ex.Message); }
        }

        public static ChangeRecord Add(string kind, string module, string title, string target,
            Dictionary<string, string> old = null, Dictionary<string, string> now = null, string note = null)
        {
            var r = new ChangeRecord
            {
                Kind = kind, Module = module, Title = title, Target = target, Note = note, Task = CurrentTask,
                Old = old ?? new Dictionary<string, string>(), New = now ?? new Dictionary<string, string>(),
            };
            if (!Append(r.ToJson())) Log.Warn("系统", $"“{title}”未能写入修改记录，之后将无法自动撤销这一项。");
            OnUi(() => Records.Insert(0, r));
            return r;
        }

        /// <summary>无法自动撤销的操作也留下记录，说明做过什么、怎样手动恢复。</summary>
        public static void Info(string module, string title, string note) => Add(ChangeKind.Info, module, title, "", null, null, note);

        public static void MarkUndone(ChangeRecord r)
        {
            var now = DateTime.Now;
            Append(Json.Write(new Dictionary<string, object> { ["undo"] = r.Id, ["time"] = now }));
            OnUi(() => r.UndoneAt = now);
        }

        private static bool Append(string line)
        {
            lock (Gate)
            {
                try { File.AppendAllText(FilePath, line + "\n", new UTF8Encoding(false)); return true; }
                catch { return false; }
            }
        }

        public static void OnUi(Action a)
        {
            var d = Application.Current?.Dispatcher;
            if (d == null || d.CheckAccess()) a(); else d.BeginInvoke(a);
        }
    }
}

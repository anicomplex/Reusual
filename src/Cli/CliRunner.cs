using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Reusual.Core;

namespace Reusual.Cli
{
    /// <summary>命令行模式：不显示窗口、不弹确认框，用退出码报告结果。</summary>
    public static class CliRunner
    {
        public const int Ok = 0, Problems = 1, Failed = 2, NeedAdmin = 3, BadArgs = 64;

        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(int pid);
        [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int n);
        [DllImport("kernel32.dll")] private static extern bool GetConsoleMode(IntPtr h, out uint mode);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool WriteConsoleW(IntPtr h, string text, int count, out int written, IntPtr reserved);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sec, uint mode, uint flags, IntPtr template);

        private static readonly StringBuilder Transcript = new StringBuilder();
        private static IntPtr _console = IntPtr.Zero;
        private static Stream _pipe;

        public static async Task<int> RunAsync(CliOptions o)
        {
            OpenOutput();
            int code;
            try { code = await RunCore(o); }
            catch (Exception ex) { Write("执行失败：" + ex.Message); code = Failed; }
            if (o.OutFile != null)
            {
                try { File.WriteAllText(o.OutFile, Transcript.ToString(), new UTF8Encoding(true)); }
                catch (Exception ex) { Write("无法写入 " + o.OutFile + "：" + ex.Message); if (code == Ok) code = Failed; }
            }
            _pipe?.Flush();
            return code;
        }

        private static async Task<int> RunCore(CliOptions o)
        {
            if (o.Mode == RunMode.Invalid) { Write(o.Error); Write("用 --help 查看用法。"); return BadArgs; }
            if (o.Mode == RunMode.Help) { Write(CliOptions.HelpText); return Ok; }

            var s = AppState.Instance;
            if ((o.Mode == RunMode.Fix || o.Mode == RunMode.Undo) && !s.IsAdmin)
            {
                Emit(o, NeedAdmin, "需要管理员权限：请在“以管理员身份运行”的命令提示符或计划任务中执行。", new List<ChangeRecord>());
                return NeedAdmin;
            }
            if (o.NoRestorePoint) s.DisableRestorePointForThisRun();
            if (!o.Quiet && !o.Json) Log.Added += e => { if (e.Level != LogLevel.Output) Write(e.ToString()); };

            var before = new HashSet<string>(s.Changes.Select(c => c.Id));
            if (o.Mode == RunMode.Undo)
            {
                var r = await s.UndoLastAsync();
                int c = r == null ? Ok : r.Undone ? Ok : Failed;
                Emit(o, c, r == null ? "没有可撤销的修改。" : r.Undone ? "已撤销：" + r.Title : "撤销失败：" + r.Title, new List<ChangeRecord>());
                return c;
            }

            bool ok = o.Mode == RunMode.Check ? await s.CheckForCliAsync() : await s.FixForCliAsync(o.FixTarget, o.Printer);
            int bad = s.Findings.Count(f => f.Kind == Kind.Error || f.Kind == Kind.Warn);
            int code = !ok || s.AnyStepFailed ? Failed : bad > 0 ? Problems : Ok;
            var summary = !ok ? "执行失败，详情见上方日志。" : bad == 0 ? "未发现问题。" : $"{(o.Mode == RunMode.Fix ? "仍有" : "发现")} {bad} 项需要处理。";
            Emit(o, code, summary, s.Changes.Where(c => !before.Contains(c.Id)).ToList());
            return code;
        }

        private static void Emit(CliOptions o, int code, string summary, List<ChangeRecord> changes)
        {
            var s = AppState.Instance;
            if (o.Json)
            {
                Write(Json.Write(new Dictionary<string, object>
                {
                    ["version"] = AppPaths.Version, ["time"] = DateTime.Now, ["mode"] = o.Mode.ToString().ToLowerInvariant(), ["exitCode"] = code, ["summary"] = summary,
                    ["healthScore"] = s.HealthScore < 0 ? null : (object)s.HealthScore,
                    ["findings"] = s.Findings.Select(f => new Dictionary<string, object> { ["kind"] = f.Kind, ["module"] = f.Module, ["title"] = f.Title, ["detail"] = f.Detail, ["target"] = f.Target, ["fixable"] = f.HasFix }).ToList(),
                    ["changes"] = changes.Select(c => new Dictionary<string, object> { ["title"] = c.Title, ["diff"] = c.DiffText, ["canUndo"] = c.CanUndo }).ToList(),
                }));
                return;
            }
            if (s.HealthScore >= 0) Write($"健康度：{s.HealthScore} 分");
            foreach (var f in s.Findings.Where(f => f.Kind == Kind.Error || f.Kind == Kind.Warn)) Write($"  [{(f.Kind == Kind.Error ? "故障" : "警告")}] {f.Module}：{f.Title} - {f.Detail}");
            if (changes.Count > 0) Write($"本次修改 {changes.Count} 项：");
            foreach (var c in changes) Write($"  {c.Title}  {c.DiffText}（{c.StateText}）");
            Write(summary);
        }

        // ================================================================ 输出
        /// <summary>窗口程序默认没有控制台：重定向时写 UTF-8 到管道，否则附着到父进程的控制台直接写宽字符（不受代码页影响）。</summary>
        private static void OpenOutput()
        {
            var h = GetStdHandle(-11);
            bool valid = h != IntPtr.Zero && h != new IntPtr(-1);
            if (valid && GetConsoleMode(h, out _)) { _console = h; return; }
            if (valid) { _pipe = Console.OpenStandardOutput(); return; }
            AttachConsole(-1); // 已附着时会失败，不影响下面打开 CONOUT$
            h = CreateFileW("CONOUT$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h != new IntPtr(-1)) _console = h;
        }

        private static void Write(string text)
        {
            var line = text + "\r\n";
            Transcript.Append(line);
            if (_console != IntPtr.Zero) WriteConsoleW(_console, line, line.Length, out _, IntPtr.Zero);
            else if (_pipe != null) { var b = Encoding.UTF8.GetBytes(line); _pipe.Write(b, 0, b.Length); _pipe.Flush(); }
        }
    }
}

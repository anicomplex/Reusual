using System;
using System.Collections.Generic;
using System.Linq;

namespace Reusual.Core
{
    public enum RunMode { Gui, Help, Check, Fix, Undo, Screenshots, Invalid }

    /// <summary>命令行参数。无参数时打开界面；--check / --fix 等用于批量维护，不显示窗口。</summary>
    public sealed class CliOptions
    {
        public static readonly string[] FixTargets = { "all", "bluetooth", "printer", "spooler", "queue" };

        public RunMode Mode { get; private set; } = RunMode.Gui;
        public string Page { get; private set; }
        public string AutoRun { get; private set; }
        public bool Tray { get; private set; }
        public bool Takeover { get; private set; }
        public bool Json { get; private set; }
        public bool Quiet { get; private set; }
        public bool NoRestorePoint { get; private set; }
        public string OutFile { get; private set; }
        public string FixTarget { get; private set; }
        public string Printer { get; private set; }
        public string ShotsDir { get; private set; }
        public bool Demo { get; private set; }
        /// <summary>截图时只跑一种主题（light / dark），便于并行；为空时两种都跑。</summary>
        public string ShotsTheme { get; private set; }
        public string Error { get; private set; }
        public bool IsConsole => Mode != RunMode.Gui && Mode != RunMode.Screenshots;

        public static CliOptions Parse(IEnumerable<string> args)
        {
            var o = new CliOptions();
            foreach (var raw in args ?? Enumerable.Empty<string>())
            {
                var a = (raw ?? "").Trim();
                if (a.Length == 0) continue;
                var eq = a.IndexOf('=');
                var name = (eq < 0 ? a : a.Substring(0, eq)).ToLowerInvariant().Replace('/', '-').TrimStart('-');
                var value = eq < 0 ? null : a.Substring(eq + 1).Trim('"');
                switch (name)
                {
                    case "help": case "h": case "?": o.SetMode(RunMode.Help); break;
                    case "check": o.SetMode(RunMode.Check); break;
                    case "fix":
                        o.SetMode(RunMode.Fix);
                        o.FixTarget = string.IsNullOrEmpty(value) ? "all" : value.ToLowerInvariant();
                        if (!FixTargets.Contains(o.FixTarget)) o.Fail($"不认识的修复目标“{value}”，可用：{string.Join(" / ", FixTargets)}");
                        break;
                    case "undo":
                        o.SetMode(RunMode.Undo);
                        if (value != null && value != "last") o.Fail("--undo 只支持 last（撤销最近一项修改）");
                        break;
                    case "shots": o.SetMode(RunMode.Screenshots); o.ShotsDir = value; if (string.IsNullOrEmpty(value)) o.Fail("--shots 需要目录"); break;
                    case "printer": o.Printer = value; if (string.IsNullOrEmpty(value)) o.Fail("--printer 需要打印机名称"); break;
                    case "json": o.Json = true; break;
                    case "quiet": case "q": o.Quiet = true; break;
                    case "no-restore-point": o.NoRestorePoint = true; break;
                    case "out": o.OutFile = value; if (string.IsNullOrEmpty(value)) o.Fail("--out 需要文件路径"); break;
                    case "page": o.Page = value; break;
                    case "run": o.AutoRun = value; break;
                    case "demo": o.Demo = true; break;
                    case "shots-theme": o.ShotsTheme = value; if (value != "light" && value != "dark") o.Fail("--shots-theme 只能是 light 或 dark"); break;
                    case "tray": o.Tray = true; break;
                    case "takeover": o.Takeover = true; break;
                    default: o.Fail($"不认识的参数：{a}"); break;
                }
            }
            if (o.Printer != null && o.Mode != RunMode.Invalid && !(o.Mode == RunMode.Fix && (o.FixTarget == "printer" || o.FixTarget == "queue")))
                o.Fail("--printer 只能和 --fix=printer 或 --fix=queue 一起使用");
            if ((o.Demo || o.ShotsTheme != null) && o.Mode != RunMode.Screenshots && o.Mode != RunMode.Invalid) o.Fail("--demo 和 --shots-theme 只能和 --shots 一起使用");
            return o;
        }

        private void SetMode(RunMode m)
        {
            if (Mode == RunMode.Invalid) return;
            if (Mode != RunMode.Gui && Mode != m) { Fail("--check、--fix、--undo 不能同时使用"); return; }
            Mode = m;
        }

        private void Fail(string message) { Mode = RunMode.Invalid; Error = Error ?? message; }

        public const string HelpText =
@"归常 Reusual - 命令行用法

  Reusual.exe                         打开界面
  Reusual.exe --check [--json]        只体检，不做修改
  Reusual.exe --fix[=目标]            静默修复（需要管理员权限，不会弹出确认）
        目标：all（默认）| bluetooth | printer | spooler | queue
        --printer=""名称""      指定打印机（用于 printer / queue；省略则用默认打印机）
        --no-restore-point     不创建系统还原点
  Reusual.exe --undo                  撤销最近一项可撤销的修改

  通用：--json 输出 JSON    --out=文件 同时写入文件    --quiet 不输出过程

  退出码：0 正常   1 发现问题或仍有问题   2 执行失败   3 需要管理员权限   64 参数错误

  cmd 不会等待窗口程序结束，批处理里请用：
        start /wait """" Reusual.exe --fix=bluetooth
        echo %errorlevel%
";
    }
}

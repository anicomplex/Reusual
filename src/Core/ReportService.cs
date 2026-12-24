using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace Reusual.Core
{
    public sealed class ReportData
    {
        public SystemSnapshot System { get; set; }
        public int HealthScore { get; set; }
        public List<Finding> Findings { get; set; } = new List<Finding>();
        public BluetoothReport Bluetooth { get; set; }
        public List<PrinterInfo> Printers { get; set; } = new List<PrinterInfo>();
        public List<PrintJobInfo> Jobs { get; set; } = new List<PrintJobInfo>();
        public List<DriverPackage> Packages { get; set; } = new List<DriverPackage>();
        public IEnumerable<LogEntry> Logs { get; set; } = Enumerable.Empty<LogEntry>();
    }

    /// <summary>导出独立的 HTML 诊断报告（单文件，内联样式，可直接发给他人）。</summary>
    public static class ReportService
    {
        private static string H(string s) => WebUtility.HtmlEncode(s ?? "");

        private static string Chip(string kind, string text)
            => $"<span class=\"chip {H(kind)}\">{H(text)}</span>";

        public static string Build(ReportData d)
        {
            var sb = new StringBuilder();
            var s = d.System ?? new SystemSnapshot();
            var scoreKind = d.HealthScore >= 85 ? "ok" : d.HealthScore >= 60 ? "warn" : "error";
            sb.Append(@"<!DOCTYPE html><html lang=""zh-CN""><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1"">");
            sb.Append($"<title>诊断报告 - {H(s.ComputerName)} - {DateTime.Now:yyyy-MM-dd HH:mm}</title>");
            sb.Append(@"<style>
:root{--bg:#f4f6fb;--card:#fff;--text:#0f172a;--muted:#64748b;--line:#e2e8f0;--ok:#16a34a;--warn:#d97706;--error:#dc2626;--info:#2563eb}
@media (prefers-color-scheme:dark){:root{--bg:#0b1020;--card:#131a2e;--text:#e2e8f0;--muted:#94a3b8;--line:#1e293b;--ok:#4ade80;--warn:#fbbf24;--error:#f87171;--info:#60a5fa}}
*{box-sizing:border-box}body{margin:0;font-family:'Segoe UI','Microsoft YaHei UI',sans-serif;background:var(--bg);color:var(--text);font-size:14px;line-height:1.6}
.wrap{max-width:1080px;margin:0 auto;padding:32px 24px 64px}
.hero{border-radius:20px;padding:28px 32px;color:#fff;background:linear-gradient(120deg,#4f46e5,#2563eb 55%,#06b6d4);display:flex;align-items:center;gap:28px;box-shadow:0 20px 40px -20px rgba(37,99,235,.6)}
.hero h1{margin:0;font-size:26px}.hero p{margin:4px 0 0;opacity:.85}
.score{width:110px;height:110px;border-radius:50%;display:grid;place-items:center;background:rgba(255,255,255,.15);border:6px solid rgba(255,255,255,.85);font-size:34px;font-weight:700;flex:none}
.score small{display:block;font-size:12px;font-weight:400;opacity:.8;margin-top:-10px;text-align:center}
h2{font-size:18px;margin:32px 0 12px}
.card{background:var(--card);border:1px solid var(--line);border-radius:14px;padding:18px 20px;margin-bottom:14px}
.grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(220px,1fr));gap:12px}
.kv{background:var(--card);border:1px solid var(--line);border-radius:12px;padding:12px 16px}.kv b{display:block;color:var(--muted);font-weight:500;font-size:12px}
table{width:100%;border-collapse:collapse}th,td{text-align:left;padding:8px 10px;border-bottom:1px solid var(--line);vertical-align:top}th{color:var(--muted);font-weight:500;font-size:12px}
.chip{display:inline-block;padding:1px 10px;border-radius:999px;font-size:12px;font-weight:600;white-space:nowrap}
.chip.ok{color:var(--ok);background:color-mix(in srgb,var(--ok) 14%,transparent)}.chip.warn{color:var(--warn);background:color-mix(in srgb,var(--warn) 14%,transparent)}
.chip.error{color:var(--error);background:color-mix(in srgb,var(--error) 14%,transparent)}.chip.info{color:var(--info);background:color-mix(in srgb,var(--info) 14%,transparent)}
.chip.muted{color:var(--muted);background:color-mix(in srgb,var(--muted) 14%,transparent)}
.finding{display:flex;gap:12px;align-items:flex-start;padding:10px 0;border-bottom:1px solid var(--line)}.finding:last-child{border:0}
.finding .t{font-weight:600}.finding .d{color:var(--muted)}
.mono{font-family:Consolas,'Cascadia Mono',monospace;font-size:12px}
pre{white-space:pre-wrap;word-break:break-all;margin:0;max-height:520px;overflow:auto}
.foot{color:var(--muted);text-align:center;margin-top:40px;font-size:12px}
</style></head><body><div class=""wrap"">");

            sb.Append("<div class=\"hero\"><div class=\"score\">").Append(d.HealthScore).Append("<small>健康度</small></div><div>");
            sb.Append("<h1>设备诊断报告</h1>");
            sb.Append($"<p>{H(s.ComputerName)} · {H(s.OsText)} {H(s.BuildText)} · 生成于 {DateTime.Now:yyyy-MM-dd HH:mm:ss}</p>");
            sb.Append($"<p>{Chip(scoreKind, scoreKind == "ok" ? "状态良好" : scoreKind == "warn" ? "需要关注" : "存在故障")} &nbsp;由 {H(AppPaths.AppName)} v{H(AppPaths.Version)} 生成</p>");
            sb.Append("</div></div>");

            sb.Append("<h2>系统信息</h2><div class=\"grid\">");
            void Kv(string k, string v) => sb.Append($"<div class=\"kv\"><b>{H(k)}</b>{H(string.IsNullOrEmpty(v) ? "-" : v)}</div>");
            Kv("计算机名", s.ComputerName); Kv("制造商 / 型号", $"{s.Manufacturer} {s.Model}"); Kv("操作系统", s.OsText);
            Kv("版本号", s.BuildText); Kv("架构", s.Architecture); Kv("BIOS", s.Bios); Kv("处理器", s.Cpu); Kv("内存", s.Memory);
            Kv("已运行", s.UptimeText); Kv("运行权限", Shell.IsAdmin ? "管理员" : "普通用户");
            sb.Append("</div>");

            sb.Append("<h2>检测发现</h2><div class=\"card\">");
            if (d.Findings.Count == 0) sb.Append("<div class=\"finding\">尚未执行诊断。</div>");
            foreach (var f in d.Findings.OrderBy(f => Rank(f.Kind)))
                sb.Append($"<div class=\"finding\">{Chip(f.Kind, KindText(f.Kind))}<div><div class=\"t\">[{H(f.Module)}] {H(f.Title)}</div><div class=\"d\">{H(f.Detail)}</div></div></div>");
            sb.Append("</div>");

            if (d.Bluetooth != null)
            {
                sb.Append("<h2>蓝牙</h2><div class=\"card\"><table><tr><th>状态</th><th>适配器</th><th>驱动</th><th>实例 ID</th></tr>");
                foreach (var r in d.Bluetooth.Radios)
                    sb.Append($"<tr><td>{Chip(r.Kind, r.StatusText)}</td><td>{H(r.Name)}</td><td>{H(r.DriverSummary)}</td><td class=\"mono\">{H(r.InstanceId)}</td></tr>");
                if (d.Bluetooth.Radios.Count == 0) sb.Append("<tr><td colspan=4>未检测到物理蓝牙适配器</td></tr>");
                sb.Append("</table></div><div class=\"card\"><table><tr><th>服务</th><th>名称</th><th>状态</th><th>启动类型</th></tr>");
                foreach (var sv in d.Bluetooth.Services)
                    sb.Append($"<tr><td>{H(sv.DisplayName)}</td><td class=\"mono\">{H(sv.Name)}</td><td>{Chip(sv.Kind, sv.StatusText)}</td><td>{H(sv.StartTypeText)}</td></tr>");
                sb.Append("</table></div><div class=\"card\"><table><tr><th>状态</th><th>类别</th><th>设备</th></tr>");
                foreach (var dv in d.Bluetooth.Devices)
                    sb.Append($"<tr><td>{Chip(dv.Kind, dv.StatusText)}</td><td>{H(dv.Class)}</td><td>{H(dv.Name)}</td></tr>");
                sb.Append("</table></div>");
            }

            sb.Append("<h2>打印机</h2><div class=\"card\"><table><tr><th>状态</th><th>名称</th><th>驱动</th><th>端口</th><th>处理器</th><th>任务</th></tr>");
            foreach (var p in d.Printers)
                sb.Append($"<tr><td>{Chip(p.Kind, p.StatusText)}</td><td>{H(p.Name)}{(p.IsDefault ? " ★" : "")}</td><td>{H(p.DriverName)}</td><td>{H(p.PortName)}</td><td>{H(p.PrintProcessor)} / {H(p.DataType)}</td><td>{p.JobCount}</td></tr>");
            if (d.Printers.Count == 0) sb.Append("<tr><td colspan=6>没有打印机</td></tr>");
            sb.Append("</table></div>");
            if (d.Jobs.Count > 0)
            {
                sb.Append("<div class=\"card\"><table><tr><th>打印机</th><th>#</th><th>文档</th><th>状态</th><th>页数</th><th>大小</th><th>提交时间</th></tr>");
                foreach (var j in d.Jobs)
                    sb.Append($"<tr><td>{H(j.PrinterName)}</td><td>{j.JobId}</td><td>{H(j.Document)}</td><td>{Chip(j.Kind, j.StatusText)}</td><td>{H(j.PagesText)}</td><td>{H(j.SizeText)}</td><td>{H(j.SubmittedText)}</td></tr>");
                sb.Append("</table></div>");
            }

            if (d.Packages.Count > 0)
            {
                sb.Append("<h2>离线驱动仓库</h2><div class=\"card\"><table><tr><th>驱动包</th><th>版本</th><th>文件</th><th>完整性</th></tr>");
                foreach (var p in d.Packages)
                    sb.Append($"<tr><td>{H(p.Name)}</td><td>{H(p.Version)}</td><td>{H(p.Summary)}</td><td>{Chip(p.VerifyKind, p.VerifyText)}</td></tr>");
                sb.Append("</table></div>");
            }

            sb.Append("<h2>运行日志</h2><div class=\"card\"><pre class=\"mono\">");
            foreach (var e in d.Logs) sb.Append(H(e.ToString())).Append('\n');
            sb.Append("</pre></div>");
            sb.Append($"<div class=\"foot\">{H(AppPaths.AppName)} · {H(AppPaths.AppNameEn)} v{H(AppPaths.Version)}</div>");
            sb.Append("</div></body></html>");
            return sb.ToString();
        }

        private static int Rank(string kind) => kind == Kind.Error ? 0 : kind == Kind.Warn ? 1 : kind == Kind.Info ? 2 : 3;
        private static string KindText(string kind) => kind == Kind.Error ? "故障" : kind == Kind.Warn ? "注意" : kind == Kind.Ok ? "正常" : "提示";

        public static string Save(ReportData d, string path = null)
        {
            if (path == null)
            {
                Directory.CreateDirectory(AppPaths.ReportDir);
                path = Path.Combine(AppPaths.ReportDir, $"诊断报告-{Environment.MachineName}-{DateTime.Now:yyyyMMdd-HHmmss}.html");
            }
            File.WriteAllText(path, Build(d), new UTF8Encoding(true));
            return path;
        }

        /// <summary>根据发现项计算 0~100 的健康度。</summary>
        public static int Score(IEnumerable<Finding> findings)
        {
            int score = 100;
            foreach (var f in findings)
            {
                if (f.Kind == Kind.Error) score -= 22;
                else if (f.Kind == Kind.Warn) score -= 9;
                else if (f.Kind == Kind.Info) score -= 2;
            }
            return Math.Max(0, Math.Min(100, score));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace Reusual.Core
{
    public enum RadioState { Unknown, Ok, Off, Fault, None }

    public sealed class GuardJob
    {
        public string Printer { get; set; }
        public int JobId { get; set; }
        public string Document { get; set; }
        public bool HasError { get; set; }
        public bool Paused { get; set; }
        public int PagesPrinted { get; set; }
        public string Key => Printer + "|" + JobId;
    }

    public sealed class GuardBattery
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public int Percent { get; set; }
        public bool Connected { get; set; }
    }

    /// <summary>守护每轮采集到的状态；为 null 的部分表示本轮没有检查。</summary>
    public sealed class GuardSample
    {
        public DateTime Now { get; set; }
        public RadioState Radio { get; set; }
        public string RadioDetail { get; set; }
        /// <summary>Running / Stopped / … ；用户主动禁用时为 Disabled。</summary>
        public string Spooler { get; set; }
        public List<GuardJob> Jobs { get; set; }
        public List<GuardBattery> Batteries { get; set; }
    }

    public sealed class GuardAlert
    {
        public string Code { get; set; }
        public string Module { get; set; }
        public string Kind { get; set; } = Core.Kind.Error;
        public string Title { get; set; }
        public string Detail { get; set; }
        public string FixAction { get; set; }
        public string FixLabel { get; set; }
        public string Target { get; set; }
        /// <summary>true 表示故障已自行恢复：只记入时间线，不弹窗。</summary>
        public bool Recovered { get; set; }
        public string Key => Code + "|" + Target;
    }

    /// <summary>
    /// 守护的判断逻辑（纯逻辑，不依赖 Windows）。原则：宁可晚几秒，不要误报 ——
    /// 故障需连续两轮才算数；用户主动关闭蓝牙、主动禁用打印服务都不打扰；同一件事只提醒一次，恢复后才会再次提醒。
    /// </summary>
    public sealed class GuardEngine
    {
        public static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan ResumeGrace = TimeSpan.FromSeconds(60);
        public const int LowBattery = 20;

        private sealed class JobTrack { public DateTime LastProgress; public int Pages; public int ErrorRounds; public bool Alerted; }

        private readonly Dictionary<string, JobTrack> _jobs = new Dictionary<string, JobTrack>();
        private readonly HashSet<string> _lowBattery = new HashSet<string>();
        private bool _radioSeenOk, _radioDown, _spoolerDown;
        private int _radioBad, _spoolerBad;
        private DateTime _quietUntil = DateTime.MinValue;

        /// <summary>系统刚唤醒时设备会重新枚举，给一段缓冲时间。</summary>
        public void OnResume(DateTime now) { _quietUntil = now + ResumeGrace; _radioBad = 0; _spoolerBad = 0; }

        /// <summary>本工具正在修复时会主动停服务、重启适配器，这期间的状态不作数。</summary>
        public void ResetDebounce() { _radioBad = 0; _spoolerBad = 0; }

        public List<GuardAlert> Observe(GuardSample s)
        {
            var alerts = new List<GuardAlert>();
            if (s.Now < _quietUntil) return alerts;
            Radio(s, alerts);
            Spooler(s, alerts);
            if (s.Jobs != null) Jobs(s, alerts);
            if (s.Batteries != null) Batteries(s, alerts);
            return alerts;
        }

        private void Radio(GuardSample s, List<GuardAlert> alerts)
        {
            switch (s.Radio)
            {
                case RadioState.Ok:
                    _radioSeenOk = true; _radioBad = 0;
                    if (_radioDown) { _radioDown = false; alerts.Add(new GuardAlert { Code = "bt.drop", Module = "蓝牙", Recovered = true, Kind = Core.Kind.Ok, Title = "蓝牙适配器已恢复" }); }
                    return;
                case RadioState.Off: _radioBad = 0; return;          // 用户自己关的
                case RadioState.Unknown: return;
                case RadioState.None when !_radioSeenOk: return;     // 这台电脑本来就没有蓝牙
            }
            if (_radioDown || ++_radioBad < 2) return;
            _radioDown = true;
            alerts.Add(new GuardAlert
            {
                Code = "bt.drop", Module = "蓝牙", Title = s.Radio == RadioState.None ? "蓝牙适配器消失了" : "蓝牙适配器出现故障",
                Detail = string.IsNullOrEmpty(s.RadioDetail) ? "蓝牙鼠标、键盘和耳机可能已经断开。" : s.RadioDetail + "。蓝牙鼠标、键盘和耳机可能已经断开。",
                FixAction = "bt.repair", FixLabel = "修复蓝牙",
            });
        }

        private void Spooler(GuardSample s, List<GuardAlert> alerts)
        {
            if (string.IsNullOrEmpty(s.Spooler) || s.Spooler == "Disabled" || s.Spooler == "Missing") { _spoolerBad = 0; return; }
            if (s.Spooler == "Running")
            {
                _spoolerBad = 0;
                if (_spoolerDown) { _spoolerDown = false; alerts.Add(new GuardAlert { Code = "pr.spooler", Module = "打印机", Recovered = true, Kind = Core.Kind.Ok, Title = "后台打印服务已恢复" }); }
                return;
            }
            if (_spoolerDown || ++_spoolerBad < 2) return;
            _spoolerDown = true;
            alerts.Add(new GuardAlert
            {
                Code = "pr.spooler", Module = "打印机", Title = "后台打印服务停止了", Detail = "所有打印任务都无法提交，重启服务通常就能恢复。",
                FixAction = "pr.spooler", FixLabel = "重启服务",
            });
        }

        private void Jobs(GuardSample s, List<GuardAlert> alerts)
        {
            var alive = new HashSet<string>(s.Jobs.Select(j => j.Key));
            foreach (var gone in _jobs.Keys.Where(k => !alive.Contains(k)).ToList()) _jobs.Remove(gone);
            foreach (var j in s.Jobs)
            {
                if (!_jobs.TryGetValue(j.Key, out var t)) _jobs[j.Key] = t = new JobTrack { LastProgress = s.Now, Pages = j.PagesPrinted };
                if (j.PagesPrinted != t.Pages) { t.Pages = j.PagesPrinted; t.LastProgress = s.Now; }
                if (j.Paused) { t.LastProgress = s.Now; continue; }  // 用户主动暂停
                t.ErrorRounds = j.HasError ? t.ErrorRounds + 1 : 0;
                bool stuck = s.Now - t.LastProgress >= StuckAfter;
                if (t.Alerted || (t.ErrorRounds < 2 && !stuck)) continue;
                t.Alerted = true;
                alerts.Add(new GuardAlert
                {
                    Code = "pr.stuck", Module = "打印机", Kind = Core.Kind.Warn, Target = j.Printer,
                    Title = j.HasError ? "打印任务出错" : "打印任务卡住了",
                    Detail = $"“{j.Document}”在 {j.Printer} 上" + (j.HasError ? "报告了错误。" : $"超过 {StuckAfter.TotalMinutes:0} 分钟没有进展。") + "先看看打印机是否缺纸或离线。",
                    FixAction = "pr.open", FixLabel = "查看队列",
                });
            }
        }

        private void Batteries(GuardSample s, List<GuardAlert> alerts)
        {
            foreach (var b in s.Batteries)
            {
                if (b.Percent > LowBattery + 10) { _lowBattery.Remove(b.Key); continue; }
                if (!b.Connected || b.Percent > LowBattery || !_lowBattery.Add(b.Key)) continue;  // 未连接时读到的是旧值
                alerts.Add(new GuardAlert { Code = "bt.battery", Module = "蓝牙", Kind = Core.Kind.Warn, Target = b.Name, Title = $"{b.Name} 电量只剩 {b.Percent}%", Detail = "记得充电或更换电池，以免用到一半断开。" });
            }
        }
    }
}

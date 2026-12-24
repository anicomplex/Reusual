using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading.Tasks;

namespace Reusual.Core
{
    /// <summary>逐项撤销。每次执行前都先过 JournalRules 白名单，再把原值写回去并读回确认。</summary>
    public static class UndoService
    {
        private const string M = "撤销";

        /// <summary>当前值已不是本工具写入的值时返回说明（用户或别的软件后来又改过），用于在确认框里提醒。</summary>
        public static Task<string> ConflictAsync(ChangeRecord r) => Task.Run(() =>
        {
            try
            {
                switch (r.Kind)
                {
                    case ChangeKind.ServiceStart:
                        using (var sc = new ServiceController(r.Target)) return Differs(BluetoothService.StartTypeOf(sc), r.New, "start");
                    case ChangeKind.RegDword: return Differs(RegistryTweaks.ReadText(r.Target), r.New, "value");
                    case ChangeKind.PrinterProp:
                        var p = PrinterService.GetPrinters().FirstOrDefault(x => x.Name == r.Target);
                        if (p == null) return "这台打印机已经不存在。";
                        if (r.New.ContainsKey("EnableBIDI")) return Differs(p.EnableBidi.ToString(), r.New, "EnableBIDI");
                        if (r.New.ContainsKey("WorkOffline")) return Differs(p.WorkOffline.ToString(), r.New, "WorkOffline");
                        return Differs(p.PrintProcessor, r.New, "PrintProcessor");
                }
            }
            catch { }
            return null;
        });

        private static string Differs(string current, Dictionary<string, string> now, string key)
            => now.TryGetValue(key, out var expected) && !string.Equals(current, expected, StringComparison.OrdinalIgnoreCase)
                ? $"注意：当前值是“{current}”，不是本工具当时写入的“{expected}”，说明之后又被改过。继续会直接恢复成更早的原值。" : null;

        public static async Task UndoAsync(ChangeRecord r)
        {
            if (r.Undone) throw new InvalidOperationException("这一项已经撤销过了。");
            var reason = JournalRules.Validate(r);
            if (reason != null) throw new InvalidOperationException("无法撤销：" + reason);
            Log.Step(M, $"撤销：{r.Title}（{r.TimeText}）");
            switch (r.Kind)
            {
                case ChangeKind.ServiceStart: await ServiceStart(r); break;
                case ChangeKind.UsbPower: await PrinterService.WriteUsbSuspendAsync(r.Target, int.Parse(r.Old["ac"]), int.Parse(r.Old["dc"])); break;
                case ChangeKind.RegDword:
                    var old = r.Old["value"];
                    RegistryTweaks.Write(r.Target, old == ChangeRecord.Absent ? (uint?)null : uint.Parse(old, CultureInfo.InvariantCulture));
                    if (RegistryTweaks.ReadText(r.Target) != old) throw new InvalidOperationException("写回后读取的值不一致。");
                    // 原值已经写回，重启服务失败不影响撤销本身
                    try { await PrinterService.RestartSpoolerAsync(); }
                    catch (Exception ex) { Log.Warn(M, "设置已恢复，但" + ex.Message + " 重启电脑后生效。"); }
                    break;
                case ChangeKind.PrinterProp: await PrinterService.RestorePropsAsync(r.Target, r.Old); break;
                case ChangeKind.PrinterDefault:
                    if (!await PrinterService.SetDefaultAsync(r.Old["name"], record: false)) throw new InvalidOperationException("恢复默认打印机失败。");
                    break;
                case ChangeKind.DriverDelete: await Driver(r); break;
                case ChangeKind.Firewall: await ShareFix.DisableFirewallRulesAsync(r.New["rules"].Split(';')); break;
                case ChangeKind.EventLog:
                    Require(await Shell.RunAsync(Shell.Sys("wevtutil.exe"), $"sl {JournalRules.PrintOperationalLog} /e:false", 30));
                    break;
            }
            ChangeJournal.MarkUndone(r);
            Log.Ok(M, "已恢复原状：" + r.Title);
        }

        private static async Task ServiceStart(ChangeRecord r)
        {
            await SetServiceStartAsync(r.Target, r.Old["start"]);
        }

        public static async Task SetServiceStartAsync(string service, string startType)
        {
            var mode = startType == "Automatic" ? "auto" : startType == "Manual" ? "demand" : "disabled";
            Require(await Shell.RunAsync(Shell.Sys("sc.exe"), $"config {Shell.Quote(service)} start= {mode}", 30));
        }

        private static async Task Driver(ChangeRecord r)
        {
            var dir = Path.Combine(AppPaths.DriverBackupDir, r.Old["folder"]);
            if (!Directory.Exists(dir)) dir = Path.Combine(AppPaths.LegacyDriverBackupDir, r.Old["folder"]);
            var infs = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.inf") : new string[0];
            if (infs.Length == 0) throw new InvalidOperationException("驱动备份已不存在：" + dir);
            foreach (var inf in infs)
                if (!await BluetoothService.InstallInfAsync(inf, M)) throw new InvalidOperationException("重新安装驱动失败：" + Path.GetFileName(inf));
        }

        private static void Require(CommandResult c)
        {
            if (!c.Success) throw new InvalidOperationException(c.Combined.Length > 0 ? c.Combined : "命令返回码 " + c.ExitCode);
        }
    }
}

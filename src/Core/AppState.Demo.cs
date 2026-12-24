using System;
using System.Collections.Generic;
using System.Linq;

namespace Reusual.Core
{
    public sealed partial class AppState
    {
        /// <summary>
        /// 填入虚构数据，让自动截图能覆盖“有设备、有故障”的界面（云主机上没有蓝牙和打印机）。
        /// 只有 --shots --demo 会用到，界面标题会标明是演示数据。
        /// </summary>
        public void LoadDemo()
        {
            IsDemo = true;
            var now = DateTime.Now;
            var radio = new PnpDeviceInfo { Name = "Intel(R) Wireless Bluetooth(R)", InstanceId = @"USB\VID_8087&PID_0029\5&DEMO&0&10", Class = "Bluetooth", Status = "Error", ProblemCode = 10, DriverVersion = "22.150.0.6", DriverProvider = "Intel Corporation", DriverInf = "oem12.inf", DriverDate = "2022-06-14" };
            var bt = new BluetoothReport
            {
                Radios = { radio },
                Devices =
                {
                    new PnpDeviceInfo { Name = "演示耳机 Hands-Free AG", InstanceId = @"BTHENUM\{0000111E}_VID&DEMO\7&DEMO", Class = "MEDIA", Status = "Error", ProblemCode = 45 },
                    new PnpDeviceInfo { Name = "Microsoft Bluetooth Enumerator", InstanceId = @"BTH\MS_BTHBRB\6&DEMO", Class = "Bluetooth", Status = "OK" },
                    new PnpDeviceInfo { Name = "演示鼠标", InstanceId = @"BTHLE\DEV_DEMO\8&DEMO", Class = "Bluetooth", Status = "OK" },
                },
                Services =
                {
                    new ServiceInfo { Name = "bthserv", DisplayName = "蓝牙支持服务", Status = "Stopped", StartType = "Disabled" },
                    new ServiceInfo { Name = "BTAGService", DisplayName = "蓝牙音频网关服务", Status = "Running", StartType = "Manual", Required = false },
                    new ServiceInfo { Name = "DeviceAssociationService", DisplayName = "设备关联服务", Status = "Running", StartType = "Manual" },
                },
                Findings =
                {
                    new Finding { Kind = Kind.Error, Module = "蓝牙", Title = "适配器异常：Intel(R) Wireless Bluetooth(R)", Detail = ProblemCodes.Describe(10), FixAction = "bt.repair", FixLabel = "一键修复" },
                    new Finding { Kind = Kind.Error, Module = "蓝牙", Title = "服务未运行：蓝牙支持服务", Detail = "bthserv 当前为“已停止”，启动类型“禁用”。", FixAction = "bt.services", FixLabel = "启动服务" },
                },
            };
            for (int i = 0; i < 6; i++) bt.GhostDevices.Add(new PnpDeviceInfo { Name = "旧设备 " + i, Present = false });
            Bt = bt;
            Replace(BtRadios, bt.Radios); Replace(BtDevices, bt.Devices); Replace(BtServices, bt.Services);
            BtLastCheck = "上次诊断：" + now.ToString("HH:mm:ss");
            Replace(Batteries, new[]
            {
                new BatteryInfo { Name = "演示耳机", Percent = 15, Connected = true }, new BatteryInfo { Name = "演示鼠标", Percent = 78, Connected = true }, new BatteryInfo { Name = "演示键盘", Percent = 52, Connected = false },
            });
            Replace(BtSteps, new[]
            {
                new RepairStep { Title = "创建系统还原点", State = StepState.Done, Detail = "还原点 #42", Elapsed = TimeSpan.FromSeconds(11.2) },
                new RepairStep { Title = "启动蓝牙相关服务", State = StepState.Done, Elapsed = TimeSpan.FromSeconds(1.4) },
                new RepairStep { Title = "重启物理蓝牙适配器", State = StepState.Running },
                new RepairStep { Title = "检查并重新应用 Intel 驱动" },
                new RepairStep { Title = "清理历史蓝牙实例", State = StepState.Skipped, Detail = "未启用" },
            });

            SpoolerStatus = "Running"; UsbSuspend = "启用 / 启用";
            var hp = new PrinterInfo { Name = "HP LaserJet CP1025（演示）", IsDefault = true, DriverName = "HP LaserJet Professional CP1020 Series", PortName = "USB001", PrintProcessor = "winprint", DataType = "RAW", EnableBidi = true, JobCount = 2, ErrorJobCount = 1, Location = "书房" };
            Replace(Printers, new[]
            {
                hp, new PrinterInfo { Name = "办公室网络打印机（演示）", DriverName = "Generic / Text Only", PortName = "IP_192.0.2.20", PrintProcessor = "winprint", DataType = "RAW", WorkOffline = true, IsNetwork = true },
                new PrinterInfo { Name = "Microsoft Print to PDF", DriverName = "Microsoft Print To PDF", PortName = "PORTPROMPT:", PrintProcessor = "winprint", DataType = "RAW" },
            });
            _selectedPrinter = hp; hp.IsSelected = true;
            foreach (var n in new[] { nameof(SelectedPrinter), nameof(HasPrinter), nameof(NoPrinter), nameof(PrinterProps), nameof(IsSelectedHp), nameof(PauseText) }) Raise(n);
            Replace(Jobs, new[]
            {
                new PrintJobInfo { PrinterName = hp.Name, JobId = 7, Document = "季度报表.xlsx", Owner = "demo", StatusMask = 0x2, TotalPages = 12, PagesPrinted = 3, Size = 2411000, Submitted = now.AddMinutes(-18) },
                new PrintJobInfo { PrinterName = hp.Name, JobId = 8, Document = "合同.pdf", Owner = "demo", TotalPages = 4, Size = 840000, Submitted = now.AddMinutes(-6) },
            });
            PrLastCheck = "上次诊断：" + now.ToString("HH:mm:ss");
            UpdateOverview();
            Replace(PrFindings, Findings.Where(f => f.Module == PrinterService.M && f.Target == hp.Name));

            var ev = new List<TimelineEvent>();
            for (int d = 0; d < 30; d++)
            {
                ev.Add(new TimelineEvent { Time = now.Date.AddDays(-d).AddHours(8.2 + d % 3), Type = d % 7 == 0 ? EventType.Boot : EventType.Wake, Title = d % 7 == 0 ? "Windows 启动" : "从睡眠中唤醒", Exact = true });
                if (d % 2 == 0) ev.Add(new TimelineEvent { Time = now.Date.AddDays(-d).AddHours(-10), Type = EventType.Sleep, Title = "进入睡眠", Exact = true });
            }
            foreach (var d in new[] { 1, 3, 4, 8, 9 }) ev.Add(new TimelineEvent { Time = now.Date.AddDays(-d).AddHours(8.2 + d % 3).AddMinutes(3), Type = EventType.Fault, Module = "蓝牙", Title = "蓝牙适配器出现故障", Detail = "设备无法启动（代码 10）", Exact = true });
            foreach (var d in new[] { 4, 9 }) ev.Add(new TimelineEvent { Time = now.Date.AddDays(-d).AddHours(20), Type = EventType.Repair, Module = "蓝牙", Title = "一键修复蓝牙", Detail = "完成，复查正常" });
            ev.Add(new TimelineEvent { Time = now.Date.AddDays(-6).AddHours(15), Type = EventType.Fault, Module = "打印机", Title = "后台打印服务意外终止", Detail = "来自 Windows 系统日志", Exact = true });
            foreach (var d in new[] { 11, 24 }) ev.Add(new TimelineEvent { Time = now.Date.AddDays(-d).AddHours(3), Type = EventType.Update, Title = "2026-12 适用于 Windows 11 的累积更新（演示）", Exact = true });
            SetTimeline(ev.Where(e => e.Time <= now).OrderByDescending(e => e.Time).ToList());

            ChangeRecord R(string kind, string module, string title, string target, double hours, Dictionary<string, string> o, Dictionary<string, string> n, string note = null, string task = "一键修复蓝牙")
                => new ChangeRecord { Kind = kind, Module = module, Title = title, Target = target, Time = now.AddHours(-hours), Old = o ?? new Dictionary<string, string>(), New = n ?? new Dictionary<string, string>(), Note = note, Task = task };
            Dictionary<string, string> D(string k, string v) => new Dictionary<string, string> { [k] = v };
            var undone = R(ChangeKind.PrinterProp, "打印机", "关闭双向监控：HP LaserJet CP1025", "HP", 30, D("EnableBIDI", "True"), D("EnableBIDI", "False"), task: "一键修复打印机");
            undone.UndoneAt = now;
            Replace(ChangeJournal.Records, new[]
            {
                R(ChangeKind.ServiceStart, "蓝牙", "启用服务：蓝牙支持服务", "bthserv", 0.2, D("start", "Disabled"), D("start", "Manual")),
                R(ChangeKind.Info, "系统", "已创建系统还原点", "", 0.3, null, null, "还原点 #42。需要整体回退时，运行 rstrui.exe 选择它。"),
                R(ChangeKind.UsbPower, "打印机", "关闭 USB 选择性暂停", "381b4222-f694-41f0-9685-ff5bb260df2e", 29, new Dictionary<string, string> { ["ac"] = "1", ["dc"] = "1" }, new Dictionary<string, string> { ["ac"] = "0", ["dc"] = "0" }, task: "一键修复打印机"),
                undone,
            });
            foreach (var i in ShareFix.Items) i.On = i.Id == "host.services" || i.Id == "client.services";
            System = new SystemSnapshot { ComputerName = "DEMO-PC", Manufacturer = "演示", Model = "电脑", OsName = "Windows 11 专业版", DisplayVersion = "24H2", OsBuild = "26100", Architecture = "64 位", Bios = "演示", Cpu = "演示处理器", Memory = "16 GB", LastBoot = now.AddHours(-5) };
        }
    }
}

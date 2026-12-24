using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Reusual.Core
{
    public sealed class PrinterOptions
    {
        public bool DisableBidi { get; set; } = true;
        public bool RestoreHpProcessor { get; set; } = true;
        public bool ApplyNewestHpDriver { get; set; } = true;
        public bool RestartUsbDevices { get; set; } = true;
        public bool DisableUsbSuspend { get; set; } = true;
        public bool StopHpHelpers { get; set; } = true;
        public bool ClearJobs { get; set; } = false;
        public bool DeepCleanSpool { get; set; } = false;
        public bool SetOnline { get; set; } = true;
    }

    public sealed class PrinterReport
    {
        public PrinterInfo Printer { get; set; }
        public List<PrintJobInfo> Jobs { get; set; } = new List<PrintJobInfo>();
        public List<PnpDeviceInfo> Devices { get; set; } = new List<PnpDeviceInfo>();
        public List<Finding> Findings { get; set; } = new List<Finding>();
        public string SpoolerStatus { get; set; }
    }

    /// <summary>打印机诊断与修复（WMI Win32_Printer / Win32_PrintJob、ServiceController、EventLogReader）。</summary>
    public static class PrinterService
    {
        public const string M = "打印机";
        public static string DriverCacheDir => Path.Combine(AppPaths.DriversDir, "hp_cp1025_cp1020");
        public static string HpFullInstaller => Path.Combine(DriverCacheDir, "installers", "LJCP1025_Series_Full_Solution_Ver4_2.exe");
        public static string HpBasicInstaller => Path.Combine(DriverCacheDir, "installers", "HP_LaserJet_CP1025_HB-pd-zhcn.exe");

        private const string UsbSubgroup = "2a737441-1930-4402-8d77-b2bebba308a3";
        private const string UsbSelectiveSuspend = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";
        private static readonly string[] HpHelperServices = { "HP LaserJet Service", "HPSIService" };
        private static readonly Regex HpHelperProcess = new Regex(@"^HPCP1020|^HPUTUI$|^HPLaserJetService$|^HPSIsvc$|^splwow64$|^PrintIsolationHost$", RegexOptions.IgnoreCase);
        private static readonly Regex Cp1020 = new Regex("CP1020|CP1025|LaserJet Professional CP1020", RegexOptions.IgnoreCase);

        // ================================================================ 枚举
        public static List<PrinterInfo> GetPrinters()
        {
            var result = new List<PrinterInfo>();
            var jobs = SafeGetAllJobs();
            foreach (var o in Wmi.Query("SELECT * FROM Win32_Printer"))
            {
                var name = Wmi.Str(o, "Name");
                var mine = jobs.Where(j => j.PrinterName == name).ToList();
                result.Add(new PrinterInfo
                {
                    Name = name,
                    IsDefault = Wmi.Bool(o, "Default"),
                    WorkOffline = Wmi.Bool(o, "WorkOffline"),
                    EnableBidi = Wmi.Bool(o, "EnableBIDI"),
                    DriverName = Wmi.Str(o, "DriverName"),
                    PortName = Wmi.Str(o, "PortName"),
                    PrintProcessor = Wmi.Str(o, "PrintProcessor"),
                    DataType = Wmi.Str(o, "PrintJobDataType"),
                    PrinterStatus = (int)Wmi.Long(o, "PrinterStatus"),
                    ExtendedStatus = (int)Wmi.Long(o, "ExtendedPrinterStatus"),
                    DetectedErrorState = (int)Wmi.Long(o, "DetectedErrorState"),
                    IsNetwork = Wmi.Bool(o, "Network"),
                    IsShared = Wmi.Bool(o, "Shared"),
                    IsPaused = Wmi.Long(o, "ExtendedPrinterStatus") == 8 || Wmi.Long(o, "PrinterState") == 1,
                    Location = Wmi.Str(o, "Location"),
                    Comment = Wmi.Str(o, "Comment"),
                    JobCount = mine.Count,
                    ErrorJobCount = mine.Count(j => j.HasError),
                });
                o.Dispose();
            }
            return result.OrderByDescending(p => p.IsDefault).ThenBy(p => p.IsVirtual).ThenBy(p => p.Name).ToList();
        }

        private static List<PrintJobInfo> SafeGetAllJobs()
        {
            try { return GetJobs(null); }
            catch (Exception ex) { Log.Warn(M, "读取打印任务失败：" + ex.Message); return new List<PrintJobInfo>(); }
        }

        public static List<PrintJobInfo> GetJobs(string printer)
        {
            var list = new List<PrintJobInfo>();
            foreach (var o in Wmi.Query("SELECT * FROM Win32_PrintJob"))
            {
                var full = Wmi.Str(o, "Name");
                var idx = full.LastIndexOf(", ", StringComparison.Ordinal);
                var pname = idx > 0 ? full.Substring(0, idx) : full;
                if (printer != null && !string.Equals(pname, printer, StringComparison.OrdinalIgnoreCase)) { o.Dispose(); continue; }
                list.Add(new PrintJobInfo
                {
                    PrinterName = pname,
                    JobId = (int)Wmi.Long(o, "JobId"),
                    Document = Wmi.Str(o, "Document"),
                    Owner = Wmi.Str(o, "Owner"),
                    Status = Wmi.Str(o, "JobStatus"),
                    StatusMask = (int)Wmi.Long(o, "StatusMask"),
                    TotalPages = (int)Wmi.Long(o, "TotalPages"),
                    PagesPrinted = (int)Wmi.Long(o, "PagesPrinted"),
                    Size = Wmi.Long(o, "Size"),
                    Submitted = Wmi.Date(o, "TimeSubmitted"),
                });
                o.Dispose();
            }
            return list.OrderBy(j => j.JobId).ToList();
        }

        private static System.Management.ManagementObject FindPrinterObject(string name)
            => Wmi.First($"SELECT * FROM Win32_Printer WHERE Name='{Wmi.Escape(name)}'");

        public static string GetSpoolerStatus()
        {
            try { using (var sc = new ServiceController("Spooler")) return sc.Status.ToString(); }
            catch { return "Missing"; }
        }

        public static bool IsHpCp1020(PrinterInfo p) => p != null && Cp1020.IsMatch(p.Name + " " + p.DriverName);

        // ================================================================ 诊断
        public static async Task<PrinterReport> DiagnoseAsync(PrinterInfo printer)
        {
            var report = new PrinterReport { Printer = printer };
            Log.Step(M, $"开始诊断：{printer.Name}");

            report.SpoolerStatus = await Task.Run(() => GetSpoolerStatus());
            Log.Info(M, $"Print Spooler 服务：{report.SpoolerStatus}");
            await LogServicesAsync();

            Log.Info(M, "打印机队列属性：");
            Log.Output(M, $"名称：{printer.Name}{(printer.IsDefault ? "（默认）" : "")}");
            Log.Output(M, $"状态：{printer.StatusText}  PrinterStatus={printer.PrinterStatus}  DetectedErrorState={printer.DetectedErrorState}");
            Log.Output(M, $"驱动：{printer.DriverName}");
            Log.Output(M, $"端口：{printer.PortName}（{printer.ConnectionText}）");
            Log.Output(M, $"打印处理器：{printer.PrintProcessor}  数据类型：{printer.DataType}");
            Log.Output(M, $"双向支持：{(printer.EnableBidi ? "开" : "关")}  脱机：{(printer.WorkOffline ? "是" : "否")}  共享：{(printer.IsShared ? "是" : "否")}");

            report.Jobs = await Task.Run(() => { try { return GetJobs(printer.Name); } catch { return new List<PrintJobInfo>(); } });
            Log.Info(M, $"当前打印任务（{report.Jobs.Count}）：");
            if (report.Jobs.Count == 0) Log.Output(M, "无打印任务。");
            foreach (var j in report.Jobs)
                Log.Output(M, $"#{j.JobId}  {j.Document}  {j.StatusText}  {j.PagesText}页  {j.SizeText}  {j.SubmittedText}");

            report.Devices = await Task.Run(() => GetRelatedDevices(printer));
            Log.Info(M, $"相关 PnP/USB 设备（{report.Devices.Count}）：");
            foreach (var d in report.Devices) Log.Output(M, $"[{d.StatusText}] {d.Class} | {d.Name}  {d.InstanceId}");

            if (IsHpCp1020(printer))
            {
                var newest = await Task.Run(() => FindNewestCp1020Inf());
                Log.Info(M, $"项目/系统中较新的 CP1020 INF：{newest ?? "未找到"}");
                Log.Info(M, $"HP 全功能离线安装包：{(File.Exists(HpFullInstaller) ? HpFullInstaller : "未打包")}");
                Log.Info(M, $"HP 备用小安装包：{(File.Exists(HpBasicInstaller) ? HpBasicInstaller : "未打包")}");
            }

            var suspend = await QueryUsbSuspendAsync();
            Log.Info(M, $"USB 选择性暂停（交流/直流）：{suspend}");

            string netResult = null;
            if (printer.ConnectionText == "TCP/IP") netResult = await CheckNetworkPrinterAsync(printer);

            await LogRecentEventsAsync(printer.Name);
            BuildFindings(report, suspend, netResult);
            Log.Ok(M, $"诊断完成：{report.Findings.Count(f => f.Kind == Kind.Error || f.Kind == Kind.Warn)} 项需要关注。");
            return report;
        }

        private static void BuildFindings(PrinterReport r, string suspend, string netResult)
        {
            var p = r.Printer; var f = r.Findings;
            if (r.SpoolerStatus != "Running")
                f.Add(new Finding { Kind = Kind.Error, Module = M, Title = "后台打印服务未运行", Detail = $"Print Spooler 状态为 {r.SpoolerStatus}，所有打印任务都无法提交。", FixAction = "pr.spooler", FixLabel = "重启服务" });
            if (p.WorkOffline)
                f.Add(new Finding { Kind = Kind.Warn, Module = M, Title = "打印机处于脱机模式", Detail = "“脱机使用打印机”已勾选，任务会一直排队不发送。", FixAction = "pr.online", FixLabel = "恢复联机" });
            if (p.IsPaused)
                f.Add(new Finding { Kind = Kind.Warn, Module = M, Title = "打印机已暂停", Detail = "队列被暂停，新任务不会被发送。", FixAction = "pr.resume", FixLabel = "继续打印" });
            var errJobs = r.Jobs.Where(j => j.HasError).ToList();
            if (errJobs.Count > 0)
                f.Add(new Finding { Kind = Kind.Error, Module = M, Title = $"{errJobs.Count} 个打印任务出错", Detail = "出错任务会阻塞后续任务，建议取消后重新打印。", FixAction = "pr.cancelall", FixLabel = "取消全部" });
            else if (r.Jobs.Count >= 3)
                f.Add(new Finding { Kind = Kind.Warn, Module = M, Title = $"队列中积压 {r.Jobs.Count} 个任务", Detail = "如果长时间不出纸，可取消所有任务后重试。", FixAction = "pr.cancelall", FixLabel = "取消全部" });
            if (p.HardError)
                f.Add(new Finding { Kind = Kind.Error, Module = M, Title = $"打印机报告硬件状态：{p.StatusText}", Detail = "请检查纸张、碳粉、舱门或卡纸。" });
            if (p.EnableBidi && IsHpCp1020(p))
                f.Add(new Finding { Kind = Kind.Info, Module = M, Title = "双向状态监控已开启", Detail = "HP CP1020/CP1025 的双向通信常误报“离线/未连接”，建议关闭。", FixAction = "pr.repair", FixLabel = "一键修复" });
            if (IsHpCp1020(p) && !string.Equals(p.PrintProcessor, "HPCP1020PP", StringComparison.OrdinalIgnoreCase))
                f.Add(new Finding { Kind = Kind.Warn, Module = M, Title = "HP 打印处理器不是 HPCP1020PP", Detail = $"当前为 {p.PrintProcessor} + {p.DataType}，建议恢复 HPCP1020PP + IMF。", FixAction = "pr.repair", FixLabel = "一键修复" });
            if (p.ConnectionText == "USB")
            {
                var usb = r.Devices.Where(d => (d.InstanceId ?? "").StartsWith("USBPRINT", StringComparison.OrdinalIgnoreCase) || (d.InstanceId ?? "").StartsWith("USB\\", StringComparison.OrdinalIgnoreCase)).ToList();
                if (usb.Count == 0)
                    f.Add(new Finding { Kind = Kind.Warn, Module = M, Title = "未检测到在线的 USB 打印设备", Detail = "请确认打印机已开机、USB 线已连接；可尝试更换 USB 接口。", FixAction = "pr.repair", FixLabel = "一键修复" });
                else if (usb.Any(d => !d.IsOk))
                    f.Add(new Finding { Kind = Kind.Error, Module = M, Title = "USB 打印设备状态异常", Detail = string.Join("；", usb.Where(d => !d.IsOk).Select(d => $"{d.Name}：{d.ProblemText}")), FixAction = "pr.repair", FixLabel = "一键修复" });
            }
            if (suspend != null && suspend.Contains("启用") && p.ConnectionText == "USB")
                f.Add(new Finding { Kind = Kind.Info, Module = M, Title = "USB 选择性暂停已启用", Detail = "可能导致 USB 打印机休眠后掉线。", FixAction = "pr.repair", FixLabel = "一键修复" });
            if (netResult != null && netResult.StartsWith("ERR"))
                f.Add(new Finding { Kind = Kind.Error, Module = M, Title = "网络打印机无法连通", Detail = netResult.Substring(4) });
            if (f.Count == 0)
                f.Add(new Finding { Kind = Kind.Ok, Module = M, Title = "打印机状态正常", Detail = $"“{p.Name}”就绪，队列中没有异常任务。" });
            foreach (var x in f) x.Target = p.Name;
        }

        private static async Task LogServicesAsync()
        {
            await Task.Run(() =>
            {
                foreach (var name in new[] { "Spooler" }.Concat(HpHelperServices))
                {
                    try
                    {
                        using (var sc = new ServiceController(name))
                            Log.Output(M, $"{sc.ServiceName,-22} {sc.Status,-10} {BluetoothService.StartTypeOf(sc),-10} {sc.DisplayName}");
                    }
                    catch { }
                }
            });
        }

        public static List<PnpDeviceInfo> GetRelatedDevices(PrinterInfo p)
        {
            var pattern = DeviceMatchPattern(p);
            try
            {
                var rx = new Regex(pattern, RegexOptions.IgnoreCase);
                return BluetoothService.EnumerateAllPnp()
                    .Where(d => d.Present && (rx.IsMatch(d.Name ?? "") || rx.IsMatch(d.InstanceId ?? "")))
                    .Where(d => !string.Equals(d.Class, "PrintQueue", StringComparison.OrdinalIgnoreCase) || (d.Name ?? "").Equals(p.Name, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(d => d.Class).ThenBy(d => d.Name).ToList();
            }
            catch (Exception ex)
            {
                Log.Warn(M, "读取相关设备失败：" + ex.Message);
                return new List<PnpDeviceInfo>();
            }
        }

        public static string DeviceMatchPattern(PrinterInfo p)
        {
            if (IsHpCp1020(p)) return @"HP|Hewlett|LaserJet|CP1020|CP1025|USBPRINT|VID_03F0";
            var first = (p.Name ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? p.Name ?? "";
            var parts = new List<string> { Regex.Escape(first) };
            if ((p.PortName ?? "").StartsWith("USB", StringComparison.OrdinalIgnoreCase)) parts.Add("USBPRINT");
            return string.Join("|", parts);
        }

        public static async Task<string> CheckNetworkPrinterAsync(PrinterInfo p)
        {
            string host = null; int port = 9100;
            await Task.Run(() =>
            {
                try
                {
                    var o = Wmi.First($"SELECT HostAddress,PortNumber FROM Win32_TCPIPPrinterPort WHERE Name='{Wmi.Escape(p.PortName)}'");
                    if (o != null) { host = Wmi.Str(o, "HostAddress"); var n = (int)Wmi.Long(o, "PortNumber"); if (n > 0) port = n; }
                }
                catch { }
            });
            if (string.IsNullOrEmpty(host))
            {
                var m = Regex.Match(p.PortName ?? "", @"(\d+\.\d+\.\d+\.\d+)");
                if (m.Success) host = m.Groups[1].Value;
            }
            if (string.IsNullOrEmpty(host)) return null;
            Log.Info(M, $"网络连通性检测：{host}:{port}");
            try
            {
                using (var ping = new Ping())
                {
                    var reply = await ping.SendPingAsync(host, 2000);
                    Log.Output(M, reply.Status == IPStatus.Success ? $"Ping 成功：{reply.RoundtripTime} ms" : $"Ping 失败：{reply.Status}");
                }
            }
            catch (Exception ex) { Log.Output(M, "Ping 失败：" + ex.Message); }
            try
            {
                using (var client = new TcpClient())
                {
                    var connect = client.ConnectAsync(host, port);
                    if (await Task.WhenAny(connect, Task.Delay(3000)) == connect && client.Connected)
                    {
                        Log.Output(M, $"端口 {port} 可连接。");
                        return "OK";
                    }
                }
            }
            catch { }
            Log.Output(M, $"端口 {port} 无法连接。");
            return $"ERR:{host}:{port} 无法建立连接，请检查打印机电源、网线/Wi-Fi 与 IP 地址是否变化。";
        }

        public static async Task LogRecentEventsAsync(string printer, int max = 40)
        {
            await Task.Run(() =>
            {
                var rows = new List<string>();
                var key = printer.Length > 35 ? printer.Substring(0, 35) : printer;
                foreach (var logName in new[] { "Microsoft-Windows-PrintService/Admin", "Microsoft-Windows-PrintService/Operational" })
                {
                    try
                    {
                        var query = new EventLogQuery(logName, PathType.LogName) { ReverseDirection = true };
                        using (var reader = new EventLogReader(query))
                        {
                            int n = 0;
                            for (EventRecord rec = reader.ReadEvent(); rec != null && n < max; rec = reader.ReadEvent(), n++)
                            {
                                using (rec)
                                {
                                    string msg;
                                    try { msg = rec.FormatDescription() ?? ""; } catch { msg = ""; }
                                    bool relevant = msg.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0 || rec.Level <= 3
                                                    || Regex.IsMatch(msg, "HPCP1020PP|USB00|错误|失败|error|failed", RegexOptions.IgnoreCase);
                                    if (!relevant) continue;
                                    var level = rec.Level <= 2 ? "错误" : rec.Level == 3 ? "警告" : "信息";
                                    var one = Regex.Replace(msg, @"\s+", " ");
                                    if (one.Length > 220) one = one.Substring(0, 220) + "…";
                                    rows.Add($"{rec.TimeCreated:MM-dd HH:mm:ss} [{level}] #{rec.Id} {one}");
                                }
                            }
                        }
                    }
                    catch (EventLogNotFoundException) { }
                    catch (Exception ex) { rows.Add($"{logName} 读取失败：{ex.Message}"); }
                }
                Log.Info(M, "最近打印服务事件：");
                Log.Output(M, rows.Count == 0 ? "无相关事件（PrintService/Operational 日志默认关闭，可在打印机页启用）。" : string.Join("\n", rows.Take(30)));
            });
        }

        public static async Task EnablePrintServiceLogAsync()
        {
            var info = await Shell.RunAsync(Shell.Sys("wevtutil.exe"), "gl Microsoft-Windows-PrintService/Operational", 30);
            bool wasOn = Regex.IsMatch(info.StdOut ?? "", @"^enabled:\s*true", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            var r = await Shell.RunAsync(Shell.Sys("wevtutil.exe"), "sl Microsoft-Windows-PrintService/Operational /e:true", 30);
            if (r.Success)
            {
                Log.Ok(M, "已启用 PrintService/Operational 事件日志。");
                if (!wasOn) ChangeJournal.Add(ChangeKind.EventLog, M, "启用打印服务事件日志", JournalRules.PrintOperationalLog,
                    new Dictionary<string, string> { ["enabled"] = "False" }, new Dictionary<string, string> { ["enabled"] = "True" });
            }
            else Log.Error(M, "启用事件日志失败：" + r.Combined);
        }

        // ================================================================ USB 电源
        private static Task<CommandResult> QueryUsbRawAsync() => Shell.RunAsync(Shell.Sys("powercfg.exe"), $"/q SCHEME_CURRENT {UsbSubgroup} {UsbSelectiveSuspend}", 30);

        public static async Task<string> QueryUsbSuspendAsync()
        {
            var v = PowerCfgParser.AcDc((await QueryUsbRawAsync()).StdOut);
            if (v == null) return "未知（当前电源方案没有此设置）";
            string T(int x) => x == 0 ? "禁用" : "启用";
            return $"{T(v.Value.Ac)} / {T(v.Value.Dc)}";
        }

        public static async Task DisableUsbSelectiveSuspendAsync()
        {
            Log.Info(M, "关闭当前电源方案 USB 选择性暂停（交流 + 直流）。");
            var raw = (await QueryUsbRawAsync()).StdOut;
            var scheme = PowerCfgParser.SchemeGuid(raw);
            var old = PowerCfgParser.AcDc(raw);
            if (scheme == null || old == null) { Log.Output(M, "当前电源方案没有 USB 选择性暂停设置，跳过。"); return; }
            if (old.Value.Ac == 0 && old.Value.Dc == 0) { Log.Output(M, "USB 选择性暂停本来就是关闭的。"); return; }
            await WriteUsbSuspendAsync(scheme, 0, 0);
            ChangeJournal.Add(ChangeKind.UsbPower, M, "关闭 USB 选择性暂停", scheme,
                new Dictionary<string, string> { ["ac"] = Bit(old.Value.Ac), ["dc"] = Bit(old.Value.Dc) },
                new Dictionary<string, string> { ["ac"] = "0", ["dc"] = "0" });
            Log.Output(M, "USB 选择性暂停已关闭。");
        }

        private static string Bit(int v) => v == 0 ? "0" : "1";

        /// <summary>写入指定电源方案的 USB 选择性暂停设置，并让当前方案重新生效。</summary>
        public static async Task WriteUsbSuspendAsync(string scheme, int ac, int dc)
        {
            var pc = Shell.Sys("powercfg.exe");
            foreach (var args in new[] { $"/SETACVALUEINDEX {scheme} {UsbSubgroup} {UsbSelectiveSuspend} {ac}", $"/SETDCVALUEINDEX {scheme} {UsbSubgroup} {UsbSelectiveSuspend} {dc}", "/SETACTIVE SCHEME_CURRENT" })
            {
                var r = await Shell.RunAsync(pc, args, 30);
                if (!r.Success) throw new InvalidOperationException("修改电源设置失败：" + r.Combined);
            }
        }

        // ================================================================ 队列动作
        public static async Task<bool> SetDefaultAsync(string printer, bool record = true)
        {
            return await Task.Run(() =>
            {
                var before = record ? CurrentDefault() : null;
                var o = FindPrinterObject(printer);
                if (o == null) { Log.Error(M, "未找到打印机：" + printer); return false; }
                var rc = Wmi.Invoke(o, "SetDefaultPrinter");
                if (rc == 0)
                {
                    Log.Ok(M, $"已将“{printer}”设为默认打印机。");
                    if (!string.IsNullOrEmpty(before) && before != printer)
                        ChangeJournal.Add(ChangeKind.PrinterDefault, M, "更改默认打印机", printer, new Dictionary<string, string> { ["name"] = before }, new Dictionary<string, string> { ["name"] = printer });
                }
                else Log.Error(M, $"设为默认失败（返回码 {rc}）。");
                return rc == 0;
            });
        }

        private static string CurrentDefault()
        {
            try { var o = Wmi.First("SELECT Name FROM Win32_Printer WHERE Default=TRUE"); return o == null ? null : Wmi.Str(o, "Name"); }
            catch { return null; }
        }

        private static void RecordProp(string printer, string title, string key, bool before, bool after)
        {
            if (before != after)
                ChangeJournal.Add(ChangeKind.PrinterProp, M, title, printer, new Dictionary<string, string> { [key] = before.ToString() }, new Dictionary<string, string> { [key] = after.ToString() });
        }

        /// <summary>按台账把打印机属性写回原值（只处理白名单内的四个属性）。</summary>
        public static async Task RestorePropsAsync(string printer, Dictionary<string, string> old)
        {
            if (old.TryGetValue("PrintProcessor", out var proc))
            {
                var type = old.TryGetValue("Datatype", out var t) ? t : "RAW";
                var r = await Shell.PowerShellAsync($"$ErrorActionPreference='Stop'; Set-Printer -Name {Shell.PsQuote(printer)} -PrintProcessor {Shell.PsQuote(proc)} -Datatype {Shell.PsQuote(type)}", 60);
                if (!r.Success) throw new InvalidOperationException("恢复打印处理器失败：" + r.Combined);
            }
            await Task.Run(() =>
            {
                var bits = old.Where(kv => kv.Key == "EnableBIDI" || kv.Key == "WorkOffline").ToList();
                if (bits.Count == 0) return;
                var o = FindPrinterObject(printer) ?? throw new InvalidOperationException("未找到打印机：" + printer);
                foreach (var kv in bits) o[kv.Key] = kv.Value == "True";
                o.Put();
            });
        }

        public static async Task<bool> SetOnlineAsync(string printer)
        {
            return await Task.Run(() =>
            {
                try
                {
                    var o = FindPrinterObject(printer);
                    if (o == null) return false;
                    bool before = Wmi.Bool(o, "WorkOffline");
                    o["WorkOffline"] = false;
                    o.Put();
                    Log.Ok(M, $"脱机模式：{(before ? "开" : "关")} → 关");
                    RecordProp(printer, $"恢复联机：{printer}", "WorkOffline", before, false);
                    return true;
                }
                catch (Exception ex) { Log.Error(M, "恢复联机失败：" + ex.Message); return false; }
            });
        }

        public static async Task<bool> PauseResumeAsync(string printer, bool pause)
        {
            return await Task.Run(() =>
            {
                var o = FindPrinterObject(printer);
                if (o == null) return false;
                var rc = Wmi.Invoke(o, pause ? "Pause" : "Resume");
                if (rc == 0) Log.Ok(M, pause ? "打印机已暂停。" : "打印机已继续。");
                else Log.Error(M, $"{(pause ? "暂停" : "继续")}失败（返回码 {rc}，可能需要管理员权限）。");
                return rc == 0;
            });
        }

        public static async Task<int> CancelAllJobsAsync(string printer)
        {
            return await Task.Run(() =>
            {
                Log.Info(M, $"取消“{printer}”队列中的所有任务。");
                var jobs = GetJobs(printer);
                if (jobs.Count == 0) { Log.Output(M, "无打印任务。"); return 0; }
                int done = 0;
                try
                {
                    var o = FindPrinterObject(printer);
                    var rc = o == null ? 1u : Wmi.Invoke(o, "CancelAllJobs");
                    if (rc == 0) done = jobs.Count;
                }
                catch { }
                if (done == 0)
                {
                    foreach (var j in jobs) if (CancelJobCore(j)) done++;
                }
                Log.Output(M, $"已提交取消任务数：{done}/{jobs.Count}");
                return done;
            });
        }

        /// <summary>任务编号只在同一台打印机内唯一，必须连打印机名一起匹配，否则可能误删别的打印机的任务。</summary>
        private static System.Management.ManagementObject FindJobObject(PrintJobInfo job)
            => Wmi.Query($"SELECT * FROM Win32_PrintJob WHERE JobId={job.JobId}")
                  .FirstOrDefault(o => string.Equals(Wmi.Str(o, "Name"), $"{job.PrinterName}, {job.JobId}", StringComparison.OrdinalIgnoreCase));

        private static bool CancelJobCore(PrintJobInfo job)
        {
            try
            {
                var o = FindJobObject(job);
                if (o == null) return false;
                o.Delete();
                return true;
            }
            catch (Exception ex) { Log.Output(M, $"#{job.JobId} 取消失败：{ex.Message}"); return false; }
        }

        public static Task<bool> CancelJobAsync(PrintJobInfo job) => Task.Run(() =>
        {
            var ok = CancelJobCore(job);
            if (ok) Log.Ok(M, $"已取消任务 #{job.JobId}：{job.Document}");
            return ok;
        });

        public static Task<bool> PauseResumeJobAsync(PrintJobInfo job, bool pause) => Task.Run(() =>
        {
            try
            {
                var o = FindJobObject(job);
                if (o == null) return false;
                var rc = Wmi.Invoke(o, pause ? "Pause" : "Resume");
                Log.Info(M, $"任务 #{job.JobId} {(pause ? "暂停" : "继续")}：{(rc == 0 ? "成功" : "返回码 " + rc)}");
                return rc == 0;
            }
            catch (Exception ex) { Log.Error(M, ex.Message); return false; }
        });

        public static async Task<bool> PrintTestPageAsync(string printer)
        {
            Log.Info(M, $"发送 Windows 测试页：{printer}");
            var ok = await Task.Run(() =>
            {
                try
                {
                    var o = FindPrinterObject(printer);
                    if (o != null && Wmi.Invoke(o, "PrintTestPage") == 0) return true;
                }
                catch { }
                return false;
            });
            if (!ok)
            {
                var r = await Shell.RunAsync(Shell.Sys("rundll32.exe"), $"printui.dll,PrintUIEntry /k /n {Shell.Quote(printer)}", 30);
                ok = r.Success;
                Log.Output(M, r.Combined);
            }
            if (ok) Log.Ok(M, "测试页已提交。");
            else Log.Error(M, "测试页提交失败。");
            return ok;
        }

        public static string FindAcrobat()
        {
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var candidates = new[]
            {
                Path.Combine(pf, @"Adobe\Acrobat DC\Acrobat\Acrobat.exe"),
                Path.Combine(pf, @"Adobe\Acrobat\Acrobat.exe"),
                Path.Combine(pf, @"Adobe\Acrobat Reader DC\Reader\AcroRd32.exe"),
                Path.Combine(pf, @"Adobe\Acrobat Reader\Reader\AcroRd32.exe"),
                Path.Combine(pf86, @"Adobe\Acrobat Reader DC\Reader\AcroRd32.exe"),
                Path.Combine(pf86, @"Adobe\Acrobat Reader\Reader\AcroRd32.exe"),
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        public static async Task<bool> PrintPdfAsync(string printer, string pdf)
        {
            if (!File.Exists(pdf)) { Log.Error(M, "PDF 不存在：" + pdf); return false; }
            Log.Info(M, $"打印 PDF：{pdf} → {printer}");
            var acrobat = FindAcrobat();
            try
            {
                if (acrobat != null)
                {
                    Process.Start(new ProcessStartInfo(acrobat, $"/n /s /o /h /t {Shell.Quote(pdf)} {Shell.Quote(printer)}") { UseShellExecute = false, CreateNoWindow = true });
                    Log.Ok(M, "已提交 Acrobat 打印命令。");
                }
                else
                {
                    // 没有 Acrobat 时使用系统关联程序的 printto 动词
                    Process.Start(new ProcessStartInfo(pdf) { Verb = "printto", Arguments = Shell.Quote(printer), UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
                    Log.Ok(M, "已通过默认 PDF 程序提交打印（printto）。");
                }
            }
            catch (Exception ex)
            {
                Log.Error(M, "提交 PDF 打印失败：" + ex.Message + "（未找到 Acrobat/Reader，且默认 PDF 程序不支持静默打印）");
                return false;
            }
            await Task.Delay(6000);
            return true;
        }

        public static void OpenPrinterPreferences(string printer) => Shell.Open(Shell.Sys("rundll32.exe"), $"printui.dll,PrintUIEntry /e /n {Shell.Quote(printer)}");
        public static void OpenPrinterProperties(string printer) => Shell.Open(Shell.Sys("rundll32.exe"), $"printui.dll,PrintUIEntry /p /n {Shell.Quote(printer)}");
        public static void OpenQueueWindow(string printer) => Shell.Open(Shell.Sys("rundll32.exe"), $"printui.dll,PrintUIEntry /o /n {Shell.Quote(printer)}");

        // ================================================================ 修复动作
        public static async Task<string> BackupRegistryAsync(string printer)
        {
            Directory.CreateDirectory(AppPaths.BackupDir);
            var safe = Regex.Replace(printer, @"[^A-Za-z0-9_.\-\u4e00-\u9fa5]+", "_").Trim('_');
            if (safe.Length == 0) safe = "printer";
            var path = Path.Combine(AppPaths.BackupDir, $"{safe}-{DateTime.Now:yyyyMMdd-HHmmss}.reg");
            var key = $@"HKLM\SYSTEM\CurrentControlSet\Control\Print\Printers\{printer}";
            var r = await Shell.RunAsync(Shell.Sys("reg.exe"), $"export {Shell.Quote(key)} {Shell.Quote(path)} /y", 30);
            if (r.Success) { Log.Ok(M, $"已备份打印机注册表：{path}"); return path; }
            Log.Warn(M, "备份打印机注册表失败：" + r.Combined);
            return null;
        }

        public static async Task StopHpHelpersAsync()
        {
            Log.Info(M, "停止 HP 辅助服务和托盘进程，释放旧驱动 DLL/通信组件占用。");
            await Task.Run(() =>
            {
                foreach (var name in HpHelperServices)
                {
                    try
                    {
                        using (var sc = new ServiceController(name))
                        {
                            if (sc.Status != ServiceControllerStatus.Stopped)
                            {
                                sc.Stop();
                                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15));
                                Log.Output(M, $"已停止服务：{name}");
                            }
                        }
                    }
                    catch (InvalidOperationException) { }
                    catch (Exception ex) { Log.Output(M, $"{name}：{ex.Message}"); }
                }
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        if (HpHelperProcess.IsMatch(p.ProcessName))
                        {
                            p.Kill();
                            Log.Output(M, $"已结束进程：{p.ProcessName} ({p.Id})");
                        }
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            });
        }

        public static async Task<bool> StopSpoolerAsync()
        {
            Log.Info(M, "停止 Print Spooler。");
            return await Task.Run(() =>
            {
                try
                {
                    using (var sc = new ServiceController("Spooler"))
                    {
                        if (sc.Status != ServiceControllerStatus.Stopped)
                        {
                            sc.Stop();
                            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                        }
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn(M, "停止 Spooler 失败：" + ex.Message + "，尝试结束 spoolsv 进程。");
                    foreach (var p in Process.GetProcessesByName("spoolsv")) { try { p.Kill(); p.WaitForExit(5000); } catch { } }
                    return false;
                }
            });
        }

        /// <summary>启动后台打印服务；启动不了就抛出异常，让调用方如实报告失败。</summary>
        public static async Task StartSpoolerAsync()
        {
            Log.Info(M, "启动 Print Spooler。");
            await Task.Run(() =>
            {
                try
                {
                    using (var sc = new ServiceController("Spooler"))
                    {
                        try
                        {
                            if (BluetoothService.StartTypeOf(sc) == "Disabled")
                            {
                                var r = Shell.Run(Shell.Sys("sc.exe"), "config Spooler start= auto", 30);
                                Log.Output(M, "Spooler 启动类型 禁用 → 自动：" + (r.Success ? "成功" : r.Combined));
                                if (r.Success) ChangeJournal.Add(ChangeKind.ServiceStart, M, "启用后台打印服务", "Spooler",
                                    new Dictionary<string, string> { ["start"] = "Disabled" }, new Dictionary<string, string> { ["start"] = "Automatic" });
                            }
                        }
                        catch { }
                        sc.Refresh();
                        if (sc.Status != ServiceControllerStatus.Running)
                        {
                            sc.Start();
                            sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                        }
                        System.Threading.Thread.Sleep(1500);
                        sc.Refresh();
                        if (sc.Status != ServiceControllerStatus.Running) throw new InvalidOperationException("启动后又停止了，可能是打印驱动导致它崩溃。");
                        Log.Output(M, "Print Spooler：Running");
                    }
                }
                catch (Exception ex) { throw new InvalidOperationException("后台打印服务启动失败：" + (ex.InnerException?.Message ?? ex.Message), ex); }
            });
        }

        public static async Task RestartSpoolerAsync()
        {
            Log.Step(M, "重启后台打印服务");
            await StopSpoolerAsync();
            await Task.Delay(1000);
            await StartSpoolerAsync();
        }

        /// <summary>停止 Spooler 后清空 spool\PRINTERS 目录中的残留 .SPL/.SHD 文件。</summary>
        public static async Task<int> DeepCleanSpoolAsync()
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\spool\PRINTERS");
            return await Task.Run(() =>
            {
                int n = 0;
                if (!Directory.Exists(dir)) return 0;
                foreach (var f in Directory.GetFiles(dir))
                {
                    try { File.Delete(f); n++; } catch (Exception ex) { Log.Output(M, $"无法删除 {Path.GetFileName(f)}：{ex.Message}"); }
                }
                Log.Output(M, $"已清理后台打印缓存文件 {n} 个：{dir}");
                if (n > 0) ChangeJournal.Info(M, $"清空打印缓存（{n} 个文件）", "被清掉的打印任务无法找回，需要的文档请重新打印。");
                return n;
            });
        }

        public static async Task DisableBidiAsync(string printer)
        {
            Log.Info(M, "关闭双向状态监控 EnableBIDI。");
            await Task.Run(() =>
            {
                try
                {
                    var o = FindPrinterObject(printer);
                    if (o == null) { Log.Warn(M, "未找到打印机对象。"); return; }
                    var before = Wmi.Bool(o, "EnableBIDI");
                    o["EnableBIDI"] = false;
                    o.Put();
                    var after = Wmi.Bool(FindPrinterObject(printer), "EnableBIDI");
                    Log.Output(M, $"EnableBIDI：{before} → {after}");
                    RecordProp(printer, $"关闭双向监控：{printer}", "EnableBIDI", before, after);
                }
                catch (Exception ex) { Log.Output(M, "设置失败：" + ex.Message); }
            });
        }

        public static async Task SetHpProcessorAsync(string printer)
        {
            Log.Info(M, "恢复 HP CP1020/CP1025 原生打印处理器 HPCP1020PP + IMF。");
            var before = await Task.Run(() => ReadProcessor(printer));
            if (before.Processor == "HPCP1020PP" && before.Datatype == "IMF") { Log.Output(M, "打印处理器已经是 HPCP1020PP + IMF。"); return; }
            var r = await Shell.PowerShellAsync($"Set-Printer -Name {Shell.PsQuote(printer)} -PrintProcessor 'HPCP1020PP' -Datatype 'IMF'", 60);
            if (!string.IsNullOrWhiteSpace(r.Combined)) Log.Output(M, r.Combined);
            var after = await Task.Run(() => ReadProcessor(printer));
            Log.Output(M, $"打印处理器：{before.Processor} + {before.Datatype} → {after.Processor} + {after.Datatype}");
            if (after.Processor != before.Processor || after.Datatype != before.Datatype)
                ChangeJournal.Add(ChangeKind.PrinterProp, M, $"更改打印处理器：{printer}", printer,
                    new Dictionary<string, string> { ["PrintProcessor"] = before.Processor, ["Datatype"] = before.Datatype },
                    new Dictionary<string, string> { ["PrintProcessor"] = after.Processor, ["Datatype"] = after.Datatype });
            if (after.Processor != "HPCP1020PP") throw new InvalidOperationException("没有改成 HPCP1020PP，可能是 HP 驱动未正确安装。");
        }

        private static (string Processor, string Datatype) ReadProcessor(string printer)
        {
            var o = FindPrinterObject(printer);
            return o == null ? ("", "") : (Wmi.Str(o, "PrintProcessor"), Wmi.Str(o, "PrintJobDataType"));
        }

        public static string FindNewestCp1020Inf()
        {
            var candidates = new List<Tuple<long[], string>>();
            var roots = new[]
            {
                Path.Combine(DriverCacheDir, "driverstore_cp1020_2015"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\DriverStore\FileRepository"),
            };
            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                IEnumerable<string> infs;
                try
                {
                    infs = root.EndsWith("FileRepository", StringComparison.OrdinalIgnoreCase)
                        ? Directory.GetDirectories(root, "cp1020.inf_*").SelectMany(d => Directory.GetFiles(d, "cp1020.inf"))
                        : Directory.GetFiles(root, "cp1020.inf", SearchOption.AllDirectories);
                }
                catch { continue; }
                foreach (var inf in infs)
                {
                    string line = "";
                    try { line = File.ReadLines(inf, Encoding.Default).FirstOrDefault(l => l.Trim().StartsWith("DriverVer", StringComparison.OrdinalIgnoreCase)) ?? ""; }
                    catch { }
                    candidates.Add(Tuple.Create(InfParser.DriverVerKey(line), inf));
                }
            }
            if (candidates.Count == 0) return null;
            return candidates.OrderByDescending(c => c.Item1, new ArrayComparer()).First().Item2;
        }

        private sealed class ArrayComparer : IComparer<long[]>
        {
            public int Compare(long[] x, long[] y)
            {
                for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
                    if (x[i] != y[i]) return x[i].CompareTo(y[i]);
                return x.Length.CompareTo(y.Length);
            }
        }

        public static async Task ApplyNewestCp1020DriverAsync()
        {
            var inf = await Task.Run(() => FindNewestCp1020Inf());
            if (inf == null) { Log.Warn(M, "未找到项目缓存或系统 DriverStore 中的 CP1020 INF，跳过驱动重应用。"); return; }
            Log.Info(M, $"应用较新的 CP1020 INF：{inf}");
            await BluetoothService.InstallInfAsync(inf, M);
        }

        public static async Task RestartRelatedUsbDevicesAsync(PrinterInfo p)
        {
            Log.Info(M, "重启相关 USBPRINT/USB 设备。");
            var devices = await Task.Run(() => GetRelatedDevices(p)
                .Where(d => !string.Equals(d.Class, "PrintQueue", StringComparison.OrdinalIgnoreCase) && !string.Equals(d.Class, "SoftwareDevice", StringComparison.OrdinalIgnoreCase))
                .ToList());
            if (devices.Count == 0) { Log.Output(M, "未找到可重启的相关 PnP 设备。"); return; }
            foreach (var d in devices)
            {
                var r = await Shell.PnpUtilAsync($"/restart-device {Shell.Quote(d.InstanceId)}", 60);
                Log.Output(M, $"{d.Name}：{(r.Success ? "已重启" : r.Combined)}");
            }
        }

        public static async Task<bool> RunHpInstallerAsync()
        {
            var installer = File.Exists(HpFullInstaller) ? HpFullInstaller : HpBasicInstaller;
            if (!File.Exists(installer))
            {
                Log.Error(M, $"未找到离线 HP 安装包：{Path.GetDirectoryName(HpFullInstaller)}");
                return false;
            }
            var sig = await Task.Run(() => Signature.Verify(installer));
            Log.Info(M, $"安装包签名：{sig}");
            if (!sig.Valid) Log.Warn(M, "安装包签名无效，请确认来源可信后再继续。");
            Shell.Open(installer);
            Log.Ok(M, "安装包已启动。请按 HP 安装向导完成安装；完成后回到本工具刷新并一键修复。");
            return true;
        }
    }
}

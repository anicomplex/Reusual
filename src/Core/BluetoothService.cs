using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Reusual.Core
{
    public sealed class BluetoothOptions
    {
        public bool StartServices { get; set; } = true;
        public bool RestartAdapters { get; set; } = true;
        public bool ApplyIntelDriver { get; set; } = true;
        public bool RebuildProblemAdapters { get; set; } = true;
        public bool AllowDownload { get; set; } = true;
        public bool CleanGhostDevices { get; set; } = false;
    }

    public sealed class BluetoothReport
    {
        public List<PnpDeviceInfo> Radios { get; set; } = new List<PnpDeviceInfo>();
        public List<PnpDeviceInfo> Devices { get; set; } = new List<PnpDeviceInfo>();
        public List<PnpDeviceInfo> GhostDevices { get; set; } = new List<PnpDeviceInfo>();
        public List<ServiceInfo> Services { get; set; } = new List<ServiceInfo>();
        public List<Finding> Findings { get; set; } = new List<Finding>();
        public int ProblemRadios => Radios.Count(r => !r.IsOk);
        public int ProblemDevices => Devices.Count(d => d.Present && !d.IsOk);
    }

    /// <summary>
    /// 蓝牙诊断与修复（原生实现：WMI 枚举设备、ServiceController 控制服务、pnputil 操作设备实例）。
    /// </summary>
    public static class BluetoothService
    {
        public const string M = "蓝牙";
        public const string IntelDriverVersion = "24.10.0.4";
        public const string IntelInstallerUrl = "https://downloadmirror.intel.com/874350/BT-24.10.0-64UWD-Win10-Win11.exe";
        public const string IntelDriverPage = "https://www.intel.com/content/www/us/en/download/874349/intel-wireless-bluetooth-driver-for-intel-wi-fi-6-ax200.html";
        public static string DriverCacheDir => Path.Combine(AppPaths.DriversDir, "intel_ax200_bluetooth_24.10.0.4");
        public static string InstallerPath => Path.Combine(DriverCacheDir, "installer", "BT-24.10.0-64UWD-Win10-Win11.exe");

        private static readonly Regex PhysicalNamePattern = new Regex(
            "Wireless Bluetooth|Intel.*Bluetooth|Realtek.*Bluetooth|MediaTek.*Bluetooth|Qualcomm.*Bluetooth|Broadcom.*Bluetooth|Bluetooth Radio|Bluetooth Adapter|蓝牙无线电|蓝牙适配器",
            RegexOptions.IgnoreCase);

        private static readonly Regex RelatedPattern = new Regex("Bluetooth|蓝牙", RegexOptions.IgnoreCase);
        private static readonly Regex RelatedIdPattern = new Regex(@"^BTH|\\VID_8087&|\\VID_0A12&|\\VID_0A5C&", RegexOptions.IgnoreCase);

        private static readonly string[] CoreServices = { "bthserv", "BTAGService", "BthAvctpSvc", "DeviceAssociationService", "DeviceInstall", "PlugPlay", "RmSvc" };
        private static readonly Dictionary<string, string> ServiceNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bthserv"] = "蓝牙支持服务",
            ["BTAGService"] = "蓝牙音频网关服务",
            ["BthAvctpSvc"] = "AVCTP 服务",
            ["DeviceAssociationService"] = "设备关联服务",
            ["DeviceInstall"] = "设备安装服务",
            ["PlugPlay"] = "即插即用",
            ["RmSvc"] = "无线电管理服务",
        };

        // ================================================================ 枚举
        /// <summary>枚举所有 PnP 设备（含历史实例）。</summary>
        public static List<PnpDeviceInfo> EnumerateAllPnp()
        {
            List<System.Management.ManagementObject> items;
            bool hasPresent = true;
            try
            {
                items = Wmi.Query("SELECT Name,DeviceID,PNPClass,Status,ConfigManagerErrorCode,Present,Manufacturer,Service FROM Win32_PnPEntity");
            }
            catch
            {
                // 旧系统没有 Present 属性
                hasPresent = false;
                items = Wmi.Query("SELECT Name,DeviceID,PNPClass,Status,ConfigManagerErrorCode,Manufacturer,Service FROM Win32_PnPEntity");
            }
            var list = new List<PnpDeviceInfo>(items.Count);
            foreach (var o in items)
            {
                list.Add(new PnpDeviceInfo
                {
                    Name = Wmi.Str(o, "Name"),
                    InstanceId = Wmi.Str(o, "DeviceID"),
                    Class = Wmi.Str(o, "PNPClass"),
                    Status = Wmi.Str(o, "Status"),
                    ProblemCode = (int)Wmi.Long(o, "ConfigManagerErrorCode"),
                    Present = !hasPresent || Wmi.Bool(o, "Present", true),
                    Manufacturer = Wmi.Str(o, "Manufacturer"),
                    Service = Wmi.Str(o, "Service"),
                });
                o.Dispose();
            }
            return list;
        }

        public static bool IsBluetoothRelated(PnpDeviceInfo d)
            => string.Equals(d.Class, "Bluetooth", StringComparison.OrdinalIgnoreCase)
               || RelatedPattern.IsMatch(d.Name ?? "")
               || RelatedIdPattern.IsMatch(d.InstanceId ?? "");

        public static bool IsPhysicalRadio(PnpDeviceInfo d)
        {
            if (!string.Equals(d.Class, "Bluetooth", StringComparison.OrdinalIgnoreCase)) return false;
            var id = d.InstanceId ?? "";
            return id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase)
                   || id.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)
                   || id.StartsWith("ACPI\\", StringComparison.OrdinalIgnoreCase) && PhysicalNamePattern.IsMatch(d.Name ?? "")
                   || PhysicalNamePattern.IsMatch(d.Name ?? "");
        }

        public static List<PnpDeviceInfo> GetRadios()
        {
            try
            {
                return EnumerateAllPnp().Where(d => d.Present && IsPhysicalRadio(d)).OrderBy(d => d.Name).ToList();
            }
            catch (Exception ex)
            {
                Log.Error(M, "读取物理蓝牙适配器失败：" + ex.Message);
                return new List<PnpDeviceInfo>();
            }
        }

        public static void LoadDriverDetails(PnpDeviceInfo d)
        {
            if (string.IsNullOrEmpty(d.InstanceId)) return;
            try
            {
                var o = Wmi.First($"SELECT DriverVersion,DriverProviderName,InfName,DriverDate FROM Win32_PnPSignedDriver WHERE DeviceID='{Wmi.Escape(d.InstanceId)}'");
                if (o == null) return;
                d.DriverVersion = Wmi.Str(o, "DriverVersion");
                d.DriverProvider = Wmi.Str(o, "DriverProviderName");
                d.DriverInf = Wmi.Str(o, "InfName");
                var date = Wmi.Date(o, "DriverDate");
                d.DriverDate = date?.ToString("yyyy-MM-dd");
            }
            catch (Exception ex)
            {
                Log.Warn(M, $"读取驱动信息失败（{d.Name}）：{ex.Message}");
            }
        }

        public static List<ServiceInfo> GetServices()
        {
            var result = new List<ServiceInfo>();
            ServiceController[] all;
            try { all = ServiceController.GetServices(); }
            catch (Exception ex) { Log.Error(M, "读取服务列表失败：" + ex.Message); return result; }

            foreach (var name in CoreServices)
            {
                var sc = all.FirstOrDefault(s => s.ServiceName.Equals(name, StringComparison.OrdinalIgnoreCase));
                result.Add(ToInfo(sc, name, ServiceNames.TryGetValue(name, out var cn) ? cn : name, name != "BTAGService" && name != "BthAvctpSvc"));
            }
            foreach (var sc in all.Where(s => s.ServiceName.StartsWith("BluetoothUserService", StringComparison.OrdinalIgnoreCase)))
                result.Add(ToInfo(sc, sc.ServiceName, "蓝牙用户支持服务", false));
            foreach (var sc in all) sc.Dispose();
            return result;
        }

        /// <summary>读取启动类型；读不到时返回空字符串而不是让整次体检失败。单独成方法：属性缺失的异常在 JIT 时抛出，必须由调用方外层捕获。</summary>
        public static string StartTypeOf(ServiceController sc)
        {
            try { return ReadStartType(sc); } catch { return ""; }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static string ReadStartType(ServiceController sc) => sc.StartType.ToString();

        private static ServiceInfo ToInfo(ServiceController sc, string name, string friendly, bool required)
        {
            if (sc == null) return new ServiceInfo { Name = name, DisplayName = friendly, Exists = false, Status = "Missing", StartType = "", Required = required };
            var start = StartTypeOf(sc);
            string status;
            try { status = sc.Status.ToString(); } catch { status = "Unknown"; }
            return new ServiceInfo { Name = sc.ServiceName, DisplayName = friendly, Status = status, StartType = start, Required = required };
        }

        // ================================================================ 诊断
        public static async Task<BluetoothReport> DiagnoseAsync(bool verbose = true)
        {
            var report = new BluetoothReport();
            Log.Step(M, "开始诊断蓝牙状态");

            await Task.Run(() =>
            {
                report.Services = GetServices();
                List<PnpDeviceInfo> all;
                try { all = EnumerateAllPnp(); }
                catch (Exception ex) { Log.Error(M, "枚举设备失败：" + ex.Message); all = new List<PnpDeviceInfo>(); }

                report.Radios = all.Where(d => d.Present && IsPhysicalRadio(d)).OrderBy(d => d.Name).ToList();
                foreach (var r in report.Radios) LoadDriverDetails(r);
                report.Devices = all.Where(d => d.Present && IsBluetoothRelated(d) && !IsPhysicalRadio(d))
                                    .OrderBy(d => d.IsOk).ThenBy(d => d.Class).ThenBy(d => d.Name).ToList();
                report.GhostDevices = all.Where(d => !d.Present && string.Equals(d.Class, "Bluetooth", StringComparison.OrdinalIgnoreCase))
                                         .OrderBy(d => d.Name).ToList();
            });

            if (verbose)
            {
                Log.Info(M, "蓝牙相关服务：");
                foreach (var s in report.Services)
                    Log.Output(M, $"{s.Name,-34} {s.StatusText,-6} {s.StartTypeText,-4} {s.DisplayName}");

                Log.Info(M, $"物理蓝牙适配器（{report.Radios.Count}）：");
                if (report.Radios.Count == 0) Log.Output(M, "未发现物理蓝牙适配器。");
                foreach (var r in report.Radios)
                {
                    Log.Output(M, $"[{r.StatusText}] {r.Name}");
                    Log.Output(M, $"    {r.InstanceId}", "  ");
                    Log.Output(M, $"    驱动：{r.DriverSummary}", "  ");
                }

                Log.Info(M, $"蓝牙设备与枚举器（{report.Devices.Count}）：");
                foreach (var d in report.Devices)
                    Log.Output(M, $"[{d.StatusText}] {d.Class} | {d.Name}");
                if (report.GhostDevices.Count > 0)
                    Log.Info(M, $"历史（未连接）蓝牙实例：{report.GhostDevices.Count} 个");

                var problem = await Shell.PnpUtilAsync("/enum-devices /problem", 60);
                var hits = (problem.Combined ?? "").Replace("\r\n", "\n").Split('\n')
                    .Where(l => Regex.IsMatch(l, "Bluetooth|蓝牙|VID_8087|BTH", RegexOptions.IgnoreCase)).ToList();
                Log.Info(M, "PnP 问题设备摘要：");
                Log.Output(M, hits.Count > 0 ? string.Join("\n", hits) : "未发现蓝牙相关的 PnP 问题设备。");
            }

            BuildFindings(report);
            Log.Ok(M, $"蓝牙诊断完成：{report.Radios.Count} 个适配器，{report.ProblemRadios} 个异常；{report.Findings.Count(f => f.Kind == Kind.Error || f.Kind == Kind.Warn)} 项需要关注。");
            return report;
        }

        private static void BuildFindings(BluetoothReport r)
        {
            var f = r.Findings;
            if (r.Radios.Count == 0)
            {
                f.Add(new Finding
                {
                    Kind = Kind.Error, Module = M, Title = "未检测到物理蓝牙适配器",
                    Detail = "设备可能被 BIOS/飞行模式关闭、驱动缺失，或 USB 内部连接异常。可尝试扫描硬件或安装离线 Intel 驱动。",
                    FixAction = "bt.repair", FixLabel = "一键修复",
                });
            }
            foreach (var radio in r.Radios.Where(x => !x.IsOk))
            {
                f.Add(new Finding
                {
                    Kind = Kind.Error, Module = M, Title = $"适配器异常：{radio.Name}",
                    Detail = radio.ProblemText, FixAction = "bt.repair", FixLabel = "一键修复",
                });
            }
            foreach (var radio in r.Radios.Where(x => x.IsOk && x.IsIntel && !string.IsNullOrEmpty(x.DriverVersion)))
            {
                if (CompareVersion(radio.DriverVersion, IntelDriverVersion) < 0)
                    f.Add(new Finding
                    {
                        Kind = Kind.Warn, Module = M, Title = "Intel 蓝牙驱动版本较旧",
                        Detail = $"当前 {radio.DriverVersion}，项目内置 {IntelDriverVersion}。建议重新应用离线驱动。",
                        FixAction = "bt.driver", FixLabel = "安装驱动",
                    });
            }
            foreach (var s in r.Services.Where(s => s.Required && s.Exists && !s.Running))
            {
                f.Add(new Finding
                {
                    Kind = s.StartType == "Disabled" ? Kind.Error : Kind.Warn, Module = M,
                    Title = $"服务未运行：{s.DisplayName}",
                    Detail = $"{s.Name} 当前为“{s.StatusText}”，启动类型“{s.StartTypeText}”。",
                    FixAction = "bt.services", FixLabel = "启动服务",
                });
            }
            var bad = r.Devices.Where(d => !d.IsOk).ToList();
            if (bad.Count > 0)
            {
                f.Add(new Finding
                {
                    Kind = Kind.Warn, Module = M, Title = $"{bad.Count} 个蓝牙设备/枚举器状态异常",
                    Detail = string.Join("；", bad.Take(3).Select(d => $"{d.Name}（{d.StatusText}）")) + (bad.Count > 3 ? " 等" : ""),
                    FixAction = "bt.repair", FixLabel = "一键修复",
                });
            }
            if (r.GhostDevices.Count >= 5)
            {
                f.Add(new Finding
                {
                    Kind = Kind.Info, Module = M, Title = $"存在 {r.GhostDevices.Count} 个历史蓝牙实例",
                    Detail = "更换网卡或多次重装驱动会留下离线实例，清理后可减少配对冲突。",
                    FixAction = "bt.ghost", FixLabel = "清理",
                });
            }
            if (f.Count == 0)
                f.Add(new Finding { Kind = Kind.Ok, Module = M, Title = "蓝牙工作正常", Detail = $"{r.Radios.Count} 个适配器运行正常，相关服务均已启动。" });
        }

        // ================================================================ 修复动作
        public static async Task StartServicesAsync()
        {
            Log.Step(M, "启动蓝牙与设备安装相关服务");
            await Task.Run(() =>
            {
                foreach (var info in GetServices().Where(s => s.Exists))
                {
                    if (info.Running) { Log.Output(M, $"{info.Name}：已在运行"); continue; }
                    if (info.StartType == "Disabled" && !info.Name.StartsWith("BluetoothUserService", StringComparison.OrdinalIgnoreCase))
                    {
                        var r = Shell.Run(Shell.Sys("sc.exe"), $"config {Shell.Quote(info.Name)} start= demand", 30);
                        Log.Output(M, $"{info.Name}：启动类型 禁用 → 手动（{(r.Success ? "成功" : r.Combined)}）");
                        if (r.Success) ChangeJournal.Add(ChangeKind.ServiceStart, M, $"启用服务：{info.DisplayName}", info.Name,
                            new Dictionary<string, string> { ["start"] = "Disabled" }, new Dictionary<string, string> { ["start"] = "Manual" });
                    }
                    try
                    {
                        using (var sc = new ServiceController(info.Name))
                        {
                            sc.Start();
                            sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
                            Log.Output(M, $"{info.Name}：已启动");
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Output(M, $"{info.Name}：启动失败 - {ex.InnerException?.Message ?? ex.Message}");
                    }
                }
            });
        }

        public static async Task RestartDeviceAsync(PnpDeviceInfo d)
        {
            Log.Info(M, $"重启设备：{d.Name}");
            var r = await Shell.PnpUtilAsync($"/restart-device {Shell.Quote(d.InstanceId)}", 90);
            Log.Output(M, r.Combined, "    ");
            if (!r.Success && r.ExitCode != 3010)
            {
                // 旧版 pnputil 不支持 /restart-device：回退到 WMI 禁用/启用
                Log.Info(M, "    尝试通过 WMI 禁用后重新启用设备……");
                await Task.Run(() =>
                {
                    try
                    {
                        var o = Wmi.First($"SELECT * FROM Win32_PnPEntity WHERE DeviceID='{Wmi.Escape(d.InstanceId)}'");
                        if (o == null) { Log.Warn(M, "    未找到设备实例。"); return; }
                        var a = Wmi.Invoke(o, "Disable");
                        Thread.Sleep(1500);
                        var b = Wmi.Invoke(o, "Enable");
                        Log.Output(M, $"    Disable={a} Enable={b}", "");
                    }
                    catch (Exception ex) { Log.Warn(M, "    WMI 回退失败：" + ex.Message); }
                });
            }
        }

        public static async Task RemoveDeviceAsync(PnpDeviceInfo d)
        {
            Log.Info(M, $"删除设备实例：{d.Name}");
            var r = await Shell.PnpUtilAsync($"/remove-device {Shell.Quote(d.InstanceId)}", 90);
            Log.Output(M, r.Combined, "    ");
        }

        public static async Task ScanDevicesAsync()
        {
            Log.Info(M, "扫描硬件改动");
            var r = await Shell.PnpUtilAsync("/scan-devices", 120);
            Log.Output(M, r.Combined);
        }

        public static async Task RestartAllRadiosAsync()
        {
            var radios = await Task.Run(() => GetRadios());
            if (radios.Count == 0) { Log.Warn(M, "没有找到可重启的物理蓝牙适配器。"); return; }
            foreach (var r in radios) await RestartDeviceAsync(r);
        }

        /// <summary>删除故障的物理适配器实例并重新扫描。</summary>
        public static async Task<int> RebuildProblemRadiosAsync(bool forceIfCode10 = true)
        {
            var radios = await Task.Run(() => GetRadios());
            if (radios.Count == 0) { Log.Warn(M, "未发现需要重建的物理蓝牙适配器。"); return 0; }
            var targets = radios.Where(r => !r.IsOk || (forceIfCode10 && r.ProblemCode == 10)).ToList();
            if (targets.Count == 0) { Log.Info(M, "物理蓝牙适配器当前没有错误，跳过删除重建。"); return 0; }
            foreach (var t in targets)
            {
                await RemoveDeviceAsync(t);
                ChangeJournal.Info(M, $"重建适配器实例：{t.Name}", "删除后已让 Windows 重新识别。驱动文件没有删除；如有设备连不上，请重新配对。");
            }
            await Task.Delay(2000);
            await ScanDevicesAsync();
            return targets.Count;
        }

        public static async Task<int> CleanGhostDevicesAsync()
        {
            var ghosts = await Task.Run(() => EnumerateAllPnp()
                .Where(d => !d.Present && string.Equals(d.Class, "Bluetooth", StringComparison.OrdinalIgnoreCase)).ToList());
            if (ghosts.Count == 0) { Log.Info(M, "没有历史蓝牙实例需要清理。"); return 0; }
            Log.Step(M, $"清理 {ghosts.Count} 个历史（未连接）蓝牙实例");
            int ok = 0;
            foreach (var g in ghosts)
            {
                var r = await Shell.PnpUtilAsync($"/remove-device {Shell.Quote(g.InstanceId)}", 60);
                if (r.Success) ok++;
                Log.Output(M, $"{g.Name}：{(r.Success ? "已删除" : r.Combined)}");
            }
            Log.Ok(M, $"历史实例清理完成：{ok}/{ghosts.Count}");
            if (ok > 0) ChangeJournal.Info(M, $"清理 {ok} 个历史蓝牙实例", "只删除了未连接的旧记录：" + string.Join("、", ghosts.Select(g => g.Name).Distinct().Take(6)) + "。以后要用这些设备时需要重新配对。");
            return ok;
        }

        // ================================================================ Intel 驱动
        public static int CompareVersion(string a, string b)
        {
            int[] Parse(string s) => (s ?? "").Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
            var x = Parse(a); var y = Parse(b);
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                int xi = i < x.Length ? x[i] : 0, yi = i < y.Length ? y[i] : 0;
                if (xi != yi) return xi.CompareTo(yi);
            }
            return 0;
        }

        public static List<string> FindIntelInfs()
        {
            var cached = Path.Combine(DriverCacheDir, "extracted");
            if (Directory.Exists(cached))
            {
                var files = Directory.GetFiles(cached, "*.inf", SearchOption.AllDirectories).OrderBy(x => x).ToList();
                if (files.Count > 0)
                {
                    Log.Info(M, $"  使用项目离线 INF 缓存：{cached}");
                    return files;
                }
            }
            var result = new List<string>();
            foreach (var root in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Intel", "Bluetooth", "drivers"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Intel", "Bluetooth", "drivers"),
            })
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    result.AddRange(Directory.GetFiles(root, "*.inf", SearchOption.AllDirectories)
                        .Where(f => Regex.IsMatch(Path.GetFileName(f), "ibt", RegexOptions.IgnoreCase)));
                }
                catch { }
            }
            return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static async Task EnsureIntelDriverAsync(List<PnpDeviceInfo> radios, bool allowDownload, IProgress<double> progress = null)
        {
            Log.Info(M, "检测到 Intel 蓝牙适配器，检查 Intel 驱动包。");
            var versions = new List<string>();
            foreach (var r in radios.Where(r => r.IsIntel))
            {
                if (string.IsNullOrEmpty(r.DriverVersion)) await Task.Run(() => LoadDriverDetails(r));
                versions.Add(r.DriverVersion);
                Log.Output(M, $"当前驱动：{(string.IsNullOrEmpty(r.DriverVersion) ? "未知" : r.DriverVersion)}");
            }
            var known = versions.Where(v => !string.IsNullOrEmpty(v)).ToList();
            if (known.Count > 0 && known.All(v => CompareVersion(v, IntelDriverVersion) >= 0))
                Log.Output(M, $"当前 Intel 蓝牙驱动版本已不低于 {IntelDriverVersion}，仍重新应用以修复损坏的驱动绑定。");
            else
                Log.Output(M, $"建议版本：{IntelDriverVersion}。");

            var infs = await Task.Run(() => FindIntelInfs());
            if (infs.Count == 0 && allowDownload)
            {
                Log.Info(M, "  本机未找到 Intel Bluetooth INF，准备下载官方安装包。");
                if (await DownloadIntelInstallerAsync(progress)) await RunIntelInstallerAsync(true);
                infs = await Task.Run(() => FindIntelInfs());
            }
            if (infs.Count == 0)
            {
                Log.Warn(M, "  未找到可应用的 Intel Bluetooth INF，跳过驱动重装。");
                Log.Output(M, $"可手动下载：{IntelDriverPage}");
                return;
            }
            Log.Info(M, $"  找到 {infs.Count} 个 Intel Bluetooth INF，应用到设备。");
            foreach (var inf in infs) await InstallInfAsync(inf, M);
        }

        public static async Task<bool> InstallInfAsync(string inf, string module)
        {
            Log.Info(module, $"pnputil /add-driver \"{inf}\" /install");
            var r = await Shell.PnpUtilAsync($"/add-driver {Shell.Quote(inf)} /install", 180);
            Log.Output(module, r.Combined, "    ");
            bool ok = r.ExitCode == 0 || r.ExitCode == 3010 || r.ExitCode == 259;
            if (ok) ChangeJournal.Info(module == BluetoothService.M || module == PrinterService.M ? module : "驱动", "安装驱动：" + Path.GetFileName(inf), "如需换回旧驱动：设备管理器 → 设备属性 → 驱动程序 → 回退驱动程序，或使用系统还原点。");
            if (r.ExitCode == 3010) Log.Warn(module, "驱动已安装，需要重启计算机后生效。");
            return ok;
        }

        public static async Task<bool> DownloadIntelInstallerAsync(IProgress<double> progress = null, CancellationToken token = default)
        {
            var target = InstallerPath;
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            if (File.Exists(target) && new FileInfo(target).Length > 10_000_000)
            {
                Log.Info(M, $"使用已下载安装包：{target}");
                return true;
            }
            Log.Info(M, $"下载 Intel 官方驱动：{IntelInstallerUrl}");
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var temp = target + ".part";
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(IntelInstallerUrl);
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
                req.Timeout = 30000;
                req.ReadWriteTimeout = 60000;
                using (var resp = (HttpWebResponse)await req.GetResponseAsync())
                using (var input = resp.GetResponseStream())
                using (var output = File.Create(temp))
                {
                    long total = resp.ContentLength, done = 0;
                    var buffer = new byte[81920];
                    int read; DateTime last = DateTime.MinValue;
                    while ((read = await input.ReadAsync(buffer, 0, buffer.Length, token)) > 0)
                    {
                        await output.WriteAsync(buffer, 0, read, token);
                        done += read;
                        if (total > 0 && (DateTime.Now - last).TotalMilliseconds > 200)
                        {
                            last = DateTime.Now;
                            progress?.Report(done * 100.0 / total);
                        }
                    }
                    progress?.Report(100);
                    Log.Output(M, $"已下载 {PrintJobInfo.FormatBytes(done)}");
                }
                if (File.Exists(target)) File.Delete(target);
                File.Move(temp, target);
            }
            catch (Exception ex)
            {
                Log.Error(M, "下载失败：" + ex.Message);
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                return false;
            }
            var sig = Signature.Verify(target);
            Log.Output(M, $"签名：{sig}");
            if (!sig.SignedBy("Intel Corporation"))
            {
                Log.Error(M, "安装包签名不是有效的 Intel Corporation，已删除。");
                try { File.Delete(target); } catch { }
                return false;
            }
            Log.Ok(M, "安装包下载完成，签名有效。");
            return true;
        }

        /// <summary>运行 Intel 安装器（静默）。wait=true 时最多等待 180 秒。</summary>
        public static async Task<bool> RunIntelInstallerAsync(bool wait)
        {
            var exe = InstallerPath;
            if (!File.Exists(exe)) { Log.Error(M, $"未找到离线 Intel 安装包：{exe}"); return false; }
            var sig = await Task.Run(() => Signature.Verify(exe));
            Log.Output(M, $"签名状态：{sig.Status}");
            Log.Output(M, $"签名主体：{sig.Subject}");
            if (!sig.SignedBy("Intel Corporation"))
            {
                Log.Error(M, "安装包签名不是有效的 Intel Corporation，已取消运行。");
                return false;
            }
            Log.Info(M, "签名有效，运行 Intel 安装器（静默模式）。");
            return await Task.Run(() =>
            {
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo(exe, "-q -norestart") { UseShellExecute = false, CreateNoWindow = true };
                    using (var p = System.Diagnostics.Process.Start(psi))
                    {
                        if (!wait) { Log.Ok(M, "安装器已启动。完成后可点击“一键修复”重新扫描并修复设备实例。"); return true; }
                        if (!p.WaitForExit(180000))
                        {
                            Log.Warn(M, "Intel 安装器 180 秒内未退出，可能已复制驱动文件。");
                            try { p.Kill(); } catch { }
                            return false;
                        }
                        Log.Output(M, $"Intel 安装器退出码：{p.ExitCode}");
                        return p.ExitCode == 0 || p.ExitCode == 3010;
                    }
                }
                catch (Exception ex) { Log.Error(M, "运行安装器失败：" + ex.Message); return false; }
            });
        }

        public static string Describe(PnpDeviceInfo d)
            => string.Format(CultureInfo.InvariantCulture, "[{0}] {1} | {2}", d.StatusText, d.Class, d.Name);
    }
}

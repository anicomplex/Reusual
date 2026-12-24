using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace Reusual.Core
{
    /// <summary>由主窗口实现的界面服务：通知、确认框、导航。</summary>
    public interface IUiHost
    {
        void Toast(string kind, string title, string message = null);
        Task<bool> ConfirmAsync(string title, string message, string okText = "确定", bool danger = false, string kind = "warn");
        void Navigate(string page);
    }

    /// <summary>
    /// 全局状态与业务编排：所有页面绑定到这里，修复流水线也在这里实现。
    /// </summary>
    public sealed partial class AppState : Observable
    {
        public static AppState Instance { get; } = new AppState();
        public IUiHost Ui { get; set; }

        private AppState()
        {
            LoadOptions();
            Log.Added += e =>
            {
                if (e.Level != LogLevel.Output) LatestLog = $"{e.TimeText}  [{e.Module}] {e.Message}";
            };
        }

        // ================================================================ 运行状态
        private bool _isBusy;
        private string _activity = "就绪";
        private string _latestLog = "工具已启动";
        private double _activityProgress = -1;

        public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) Raise(nameof(IsIdle)); } }
        public bool IsIdle => !_isBusy;
        public string Activity { get => _activity; set => Set(ref _activity, value); }
        public string LatestLog { get => _latestLog; set => Set(ref _latestLog, value); }
        /// <summary>-1 表示不确定进度。</summary>
        public double ActivityProgress { get => _activityProgress; set { if (Set(ref _activityProgress, value)) Raise(nameof(ActivityIndeterminate)); } }
        public bool ActivityIndeterminate => _activityProgress < 0;
        public bool IsAdmin { get; } = Shell.IsAdmin;
        public bool IsNotAdmin => !IsAdmin;
        public string PermissionText => IsAdmin ? "管理员权限" : "标准用户权限";
        public string AppVersion => "v" + AppPaths.Version;

        /// <summary>统一的任务入口：同一时间只运行一个任务；需要管理员时提示提权。</summary>
        public async Task<bool> RunAsync(string label, Func<Task> work, bool needsAdmin = false, string page = null)
        {
            if (IsBusy)
            {
                Ui?.Toast(Kind.Warn, "已有任务正在运行", "请等待当前任务完成后再开始新的操作。");
                return false;
            }
            if (needsAdmin && !IsAdmin)
            {
                var ok = Ui == null || await Ui.ConfirmAsync("需要管理员权限", $"“{label}”需要修改系统设备、驱动或服务。\n现在以管理员身份重新启动本工具吗？", "以管理员身份重启", false, Kind.Warn);
                if (ok) RelaunchAsAdmin(page);
                return false;
            }
            IsBusy = true;
            ChangeJournal.CurrentTask = label;
            Activity = label;
            ActivityProgress = -1;
            var sw = Stopwatch.StartNew();
            try
            {
                await work();
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("系统", $"任务异常（{label}）：{ex.Message}");
                Ui?.Toast(Kind.Error, "任务失败", ex.Message);
                return false;
            }
            finally
            {
                IsBusy = false;
                ChangeJournal.CurrentTask = null;
                Activity = $"就绪 · 上次任务“{label}”用时 {sw.Elapsed.TotalSeconds:0.0} 秒";
                ActivityProgress = -1;
            }
        }

        public void RelaunchAsAdmin(string page = null, string autoRun = null)
        {
            SaveOptions();
            var args = "--takeover" + (string.IsNullOrEmpty(page) ? "" : " --page=" + page) + (string.IsNullOrEmpty(autoRun) ? "" : " --run=" + autoRun);
            if (Shell.RelaunchAsAdmin(args))
                ((App)Application.Current).ExitCompletely();
        }

        // ================================================================ 系统 / 总览
        private SystemSnapshot _system = new SystemSnapshot { ComputerName = Environment.MachineName };
        private int _healthScore = -1;
        private string _lastCheck = "尚未体检";

        public SystemSnapshot System { get => _system; set { Set(ref _system, value); Raise(nameof(SystemItems)); } }
        public ObservableCollection<Finding> Findings { get; } = new ObservableCollection<Finding>();
        public int HealthScore { get => _healthScore; set { if (Set(ref _healthScore, value)) { Raise(nameof(HealthText)); Raise(nameof(HealthTitle)); Raise(nameof(HealthValue)); Raise(nameof(HealthScoreText)); } } }
        public double HealthValue => Math.Max(0, _healthScore);
        public string HealthScoreText => _healthScore < 0 ? "--" : _healthScore.ToString();
        public string LastCheck { get => _lastCheck; set => Set(ref _lastCheck, value); }

        public string HealthTitle
        {
            get
            {
                if (_healthScore < 0) return "欢迎使用归常";
                if (_healthScore >= 90) return Findings.Any(f => f.Kind == Kind.Error || f.Kind == Kind.Warn) ? "基本正常" : "一切如常";
                if (_healthScore >= 65) return "有几项需要关注";
                return "检测到设备故障";
            }
        }

        public string HealthText
        {
            get
            {
                if (_healthScore < 0) return "一键体检蓝牙适配器、蓝牙服务、打印机队列与后台打印服务，发现问题后可一键修复。";
                int err = Findings.Count(f => f.Kind == Kind.Error), warn = Findings.Count(f => f.Kind == Kind.Warn);
                if (err + warn == 0) return "蓝牙与打印子系统均运行正常，没有发现需要处理的问题。";
                return $"发现 {err} 项故障、{warn} 项警告。点击“一键修复全部”可自动处理可修复的问题。";
            }
        }

        public List<KeyValueItem> SystemItems => new List<KeyValueItem>
        {
            new KeyValueItem("计算机", System.ComputerName),
            new KeyValueItem("制造商 / 型号", $"{System.Manufacturer} {System.Model}".Trim()),
            new KeyValueItem("操作系统", System.OsText),
            new KeyValueItem("版本号", $"{System.BuildText}  {System.Architecture}".Trim()),
            new KeyValueItem("BIOS", System.Bios),
            new KeyValueItem("处理器", System.Cpu),
            new KeyValueItem("内存", System.Memory),
            new KeyValueItem("已运行", System.UptimeText),
            new KeyValueItem("运行权限", PermissionText, IsAdmin ? Kind.Ok : Kind.Warn),
        };

        // 统计卡片
        public string StatBtValue => Bt == null ? "--" : $"{Bt.Radios.Count} 个适配器";
        public string StatBtSub => Bt == null ? "尚未诊断" : Bt.Radios.Count == 0 ? "未检测到适配器" : Bt.ProblemRadios > 0 ? $"{Bt.ProblemRadios} 个异常" : "运行正常";
        public string StatBtKind => Bt == null ? Kind.Muted : Bt.Radios.Count == 0 || Bt.ProblemRadios > 0 ? Kind.Error : Kind.Ok;
        public string StatSvcValue => Bt == null ? "--" : $"{Bt.Services.Count(s => s.Running)}/{Bt.Services.Count(s => s.Exists)} 运行";
        public string StatSvcSub => Bt == null ? "尚未诊断" : Bt.Services.Any(s => s.Required && s.Exists && !s.Running) ? "有服务未运行" : "核心服务正常";
        public string StatSvcKind => Bt == null ? Kind.Muted : Bt.Services.Any(s => s.Required && s.Exists && !s.Running) ? Kind.Warn : Kind.Ok;
        public string StatPrValue => $"{Printers.Count(p => !p.IsVirtual)} 台物理打印机";
        public string StatPrSub
        {
            get
            {
                var def = Printers.FirstOrDefault(p => p.IsDefault);
                return def == null ? (Printers.Count == 0 ? "未发现打印机" : "未设置默认打印机") : "默认：" + def.Name;
            }
        }
        public string StatPrKind => Printers.Any(p => !p.IsVirtual && (p.Kind == Kind.Error)) ? Kind.Error : Printers.Any(p => !p.IsVirtual && p.Kind == Kind.Warn) ? Kind.Warn : Printers.Count == 0 ? Kind.Muted : Kind.Ok;
        public string StatQueueValue => $"{Printers.Sum(p => p.JobCount)} 个任务";
        public string StatQueueSub => SpoolerStatus == "Running" ? "后台打印服务运行中" : SpoolerStatus == null ? "尚未检查" : "后台打印服务未运行";
        public string StatQueueKind => SpoolerStatus == null ? Kind.Muted : SpoolerStatus != "Running" ? Kind.Error : Printers.Any(p => p.ErrorJobCount > 0) ? Kind.Warn : Kind.Ok;

        public void RaiseStats()
        {
            foreach (var n in new[] { nameof(StatBtValue), nameof(StatBtSub), nameof(StatBtKind), nameof(StatSvcValue), nameof(StatSvcSub), nameof(StatSvcKind),
                                      nameof(StatPrValue), nameof(StatPrSub), nameof(StatPrKind), nameof(StatQueueValue), nameof(StatQueueSub), nameof(StatQueueKind) })
                Raise(n);
        }

        /// <summary>全面体检：系统信息 + 蓝牙 + 打印机快速检查。</summary>
        public Task FullCheckAsync() => RunAsync("全面体检", FullCheckCore);

        private async Task FullCheckCore()
        {
            Log.Step("系统", "开始全面体检");
            var done = new List<string>();
            // 各部分互不影响：其中一项读取失败时，其余检查照常完成
            await Part("系统信息", async () =>
            {
                System = await Task.Run(() => SystemInfoService.Collect());
                SystemInfoService.LogSnapshot("系统", System);
            });
            if (await Part("蓝牙", DiagnoseBluetoothCore)) done.Add(BluetoothService.M);
            if (await Part("打印机", RefreshPrintersCore)) done.Add(PrinterService.M);
            UpdateOverview();
            HistoryStore.FromCheck(Findings, done, done.Count == 2 ? HealthScore : (int?)null);
            if (done.Count < 2)
            {
                Log.Warn("系统", $"体检未完整完成，健康度 {HealthScore} 分仅供参考。");
                Ui?.Toast(Kind.Warn, "体检未完整完成", "有一部分没有读取成功，详情见运行日志。");
                return;
            }
            Log.Ok("系统", $"全面体检完成，健康度 {HealthScore} 分。");
            Ui?.Toast(HealthScore >= 90 ? Kind.Ok : HealthScore >= 65 ? Kind.Warn : Kind.Error, $"体检完成 · {HealthScore} 分", HealthText);
        }

        private static async Task<bool> Part(string name, Func<Task> work)
        {
            try { await work(); return true; }
            catch (Exception ex) { Log.Error("系统", $"{name}检查失败：{ex.Message}"); return false; }
        }

        private void UpdateOverview()
        {
            var all = new List<Finding>();
            if (Bt != null) all.AddRange(Bt.Findings);
            all.AddRange(PrinterQuickFindings());
            if (PrReport != null)
            {
                // 详细诊断过的打印机以详细结果为准
                all.RemoveAll(f => f.Module == PrinterService.M && f.Target == PrReport.Printer.Name);
                all.AddRange(PrReport.Findings);
            }
            var ordered = all.Where(f => f.Kind != Kind.Ok).OrderBy(f => f.Kind == Kind.Error ? 0 : f.Kind == Kind.Warn ? 1 : 2).ToList();
            if (ordered.Count == 0) ordered = all.Where(f => f.Kind == Kind.Ok).ToList();
            Findings.Clear();
            foreach (var f in ordered) Findings.Add(f);
            HealthScore = ReportService.Score(all);
            LastCheck = "上次体检：" + DateTime.Now.ToString("HH:mm:ss");
            Raise(nameof(HealthText));
            Raise(nameof(HealthTitle));
            RaiseStats();
        }

        private IEnumerable<Finding> PrinterQuickFindings()
        {
            if (SpoolerStatus != null && SpoolerStatus != "Running")
                yield return new Finding { Kind = Kind.Error, Module = PrinterService.M, Title = "后台打印服务未运行", Detail = $"Print Spooler 状态：{SpoolerStatus}", FixAction = "pr.spooler", FixLabel = "重启服务" };
            foreach (var p in Printers.Where(p => !p.IsVirtual))
            {
                if (p.WorkOffline)
                    yield return new Finding { Kind = Kind.Warn, Module = PrinterService.M, Title = $"{p.Name} 处于脱机模式", Detail = "任务会一直排队不发送。", FixAction = "pr.online", FixLabel = "恢复联机", Target = p.Name };
                if (p.IsPaused)
                    yield return new Finding { Kind = Kind.Warn, Module = PrinterService.M, Title = $"{p.Name} 已暂停", Detail = "新任务不会被发送。", FixAction = "pr.resume", FixLabel = "继续打印", Target = p.Name };
                if (p.ErrorJobCount > 0)
                    yield return new Finding { Kind = Kind.Error, Module = PrinterService.M, Title = $"{p.Name} 有 {p.ErrorJobCount} 个任务出错", Detail = "出错任务会阻塞后续任务。", FixAction = "pr.cancelall", FixLabel = "取消全部", Target = p.Name };
                if (p.HardError)
                    yield return new Finding { Kind = Kind.Error, Module = PrinterService.M, Title = $"{p.Name}：{p.StatusText}", Detail = "请检查纸张、碳粉、舱门或卡纸。", Target = p.Name };
            }
            if (Printers.Count > 0 && !Printers.Any(p => p.IsDefault))
                yield return new Finding { Kind = Kind.Info, Module = PrinterService.M, Title = "未设置默认打印机", Detail = "可在打印机页选择后设为默认。" };
        }

        /// <summary>执行所有可自动修复的发现项。</summary>
        public Task FixAllAsync()
        {
            var actions = Findings.Where(f => f.HasFix && f.FixAction != "bt.ghost").ToList();
            if (actions.Count == 0)
            {
                Ui?.Toast(Kind.Info, "没有可自动修复的问题", HealthScore < 0 ? "请先执行全面体检。" : "当前未发现可自动处理的项目。");
                return Task.CompletedTask;
            }
            return RunAsync("一键修复全部", () => FixAllCore(actions), needsAdmin: true, page: "dashboard");
        }

        /// <summary>逐项修复再复查。一项失败不影响其他项，最后汇总报告失败的项。</summary>
        private async Task FixAllCore(IEnumerable<Finding> actions)
        {
            var done = new HashSet<string>();
            var failed = new List<string>();
            foreach (var f in actions.ToList())
            {
                if (f.FixAction == "bt.services" && done.Contains("bt.repair|")) continue;
                if (!done.Add(f.FixAction + "|" + f.Target)) continue;
                try { await ExecuteFixCore(f); }
                catch (Exception ex) { Log.Error("系统", $"{f.Title}：{ex.Message}"); failed.Add(f.Title); }
            }
            await FullCheckCore();
            if (failed.Count > 0) throw new InvalidOperationException($"有 {failed.Count} 项没有修好：{string.Join("、", failed)}。原因见运行日志。");
        }

        public Task FixAsync(Finding f)
        {
            if (f == null || !f.HasFix) return Task.CompletedTask;
            return RunAsync(f.FixLabel + "：" + f.Title, async () =>
            {
                if (f.FixAction == "bt.ghost" && Ui != null && !await Ui.ConfirmAsync("清理历史蓝牙实例", "将删除所有“未连接”的蓝牙设备实例（旧网卡、已移除的适配器残留）。\n当前连接的设备不受影响。继续吗？", "清理", true))
                    return;
                if (f.FixAction == "pr.cancelall" && Ui != null && !await Ui.ConfirmAsync("取消所有打印任务", $"确定取消“{f.Target}”队列中的所有打印任务吗？正在打印的文档也会被取消。", "全部取消", true))
                    return;
                await ExecuteFixCore(f);
                await FullCheckCore();
            }, needsAdmin: true, page: "dashboard");
        }

        private async Task ExecuteFixCore(Finding f)
        {
            Log.Step("系统", $"处理：{f.Title}");
            var printer = Printers.FirstOrDefault(p => p.Name == f.Target);
            switch (f.FixAction)
            {
                case "bt.repair": await BluetoothRepairCore(); break;
                case "bt.services": await BluetoothService.StartServicesAsync(); break;
                case "bt.driver":
                    var radios = await Task.Run(() => BluetoothService.GetRadios());
                    await BluetoothService.EnsureIntelDriverAsync(radios, BtOptions.AllowDownload, DownloadProgress());
                    break;
                case "bt.ghost": await BluetoothService.CleanGhostDevicesAsync(); break;
                case "pr.spooler": await PrinterService.RestartSpoolerAsync(); break;
                case "pr.online": if (f.Target != null) await PrinterService.SetOnlineAsync(f.Target); break;
                case "pr.resume": if (f.Target != null) await PrinterService.PauseResumeAsync(f.Target, false); break;
                case "pr.cancelall": if (f.Target != null) await PrinterService.CancelAllJobsAsync(f.Target); break;
                case "pr.repair": if (printer != null) await PrinterRepairCore(printer); break;
            }
        }

        private IProgress<double> DownloadProgress() => new Progress<double>(p => { ActivityProgress = p; Activity = $"正在下载 Intel 驱动 {p:0}%"; });

        // ================================================================ 蓝牙
        private BluetoothReport _bt;
        private string _btLastCheck = "尚未诊断";
        public BluetoothReport Bt { get => _bt; private set { Set(ref _bt, value); Raise(nameof(BtHasGhosts)); Raise(nameof(BtGhostText)); Raise(nameof(BtNoRadios)); } }
        public ObservableCollection<PnpDeviceInfo> BtRadios { get; } = new ObservableCollection<PnpDeviceInfo>();
        public ObservableCollection<PnpDeviceInfo> BtDevices { get; } = new ObservableCollection<PnpDeviceInfo>();
        public ObservableCollection<ServiceInfo> BtServices { get; } = new ObservableCollection<ServiceInfo>();
        public ObservableCollection<RepairStep> BtSteps { get; } = new ObservableCollection<RepairStep>();
        public BluetoothOptions BtOptions { get; } = new BluetoothOptions();
        public string BtLastCheck { get => _btLastCheck; set => Set(ref _btLastCheck, value); }
        public bool BtHasGhosts => _bt != null && _bt.GhostDevices.Count > 0;
        public bool BtNoRadios => _bt != null && _bt.Radios.Count == 0;
        public string BtGhostText => _bt == null ? "" : $"发现 {_bt.GhostDevices.Count} 个历史（未连接）蓝牙实例";

        public Task DiagnoseBluetoothAsync() => RunAsync("诊断蓝牙", async () => { await DiagnoseBluetoothCore(); UpdateOverview(); });

        private async Task DiagnoseBluetoothCore()
        {
            var report = await BluetoothService.DiagnoseAsync();
            Bt = report;
            Replace(BtRadios, report.Radios);
            Replace(BtDevices, report.Devices);
            Replace(BtServices, report.Services);
            BtLastCheck = "上次诊断：" + DateTime.Now.ToString("HH:mm:ss");
            Replace(Batteries, await Task.Run(() => BatteryService.Read()));
            RaiseStats();
        }

        public Task BluetoothRepairAsync() => RunAsync("一键修复蓝牙", async () =>
        {
            await BluetoothRepairCore();
            UpdateOverview();
            HistoryStore.FromCheck(Findings, new[] { BluetoothService.M }, null);
        }, needsAdmin: true, page: "bluetooth");

        private async Task BluetoothRepairCore()
        {
            var o = BtOptions;
            var steps = new[]
            {
                new RepairStep { Title = "收集系统信息" },
                new RepairStep { Title = "启动蓝牙相关服务" },
                new RepairStep { Title = "重启物理蓝牙适配器" },
                new RepairStep { Title = "检查并重新应用 Intel 驱动" },
                new RepairStep { Title = "重建故障适配器实例" },
                new RepairStep { Title = "清理历史蓝牙实例" },
                new RepairStep { Title = "扫描硬件并复查" },
            };
            var guard = new RepairStep { Title = "创建系统还原点" };
            Replace(BtSteps, new[] { guard }.Concat(steps));
            Log.Step(BluetoothService.M, "开始一键修复蓝牙");
            await RestorePointStep(guard, "修复蓝牙之前");
            await Step(steps[0], async () =>
            {
                System = await Task.Run(() => SystemInfoService.Collect());
                SystemInfoService.LogSnapshot(BluetoothService.M, System);
            });
            await Step(steps[1], o.StartServices, () => BluetoothService.StartServicesAsync());
            await Step(steps[2], o.RestartAdapters, () => BluetoothService.RestartAllRadiosAsync());
            await Step(steps[3], o.ApplyIntelDriver, async () =>
            {
                var radios = await Task.Run(() => BluetoothService.GetRadios());
                if (!radios.Any(r => r.IsIntel)) { Log.Info(BluetoothService.M, "未检测到 Intel 蓝牙适配器，跳过。"); steps[3].Detail = "非 Intel 适配器"; return; }
                await BluetoothService.EnsureIntelDriverAsync(radios, o.AllowDownload, DownloadProgress());
            });
            await Step(steps[4], o.RebuildProblemAdapters, async () =>
            {
                var n = await BluetoothService.RebuildProblemRadiosAsync(true);
                steps[4].Detail = n == 0 ? "适配器无错误" : $"已重建 {n} 个实例";
            });
            await Step(steps[5], o.CleanGhostDevices, async () =>
            {
                var n = await BluetoothService.CleanGhostDevicesAsync();
                steps[5].Detail = $"已清理 {n} 个";
            });
            await Step(steps[6], async () =>
            {
                await BluetoothService.ScanDevicesAsync();
                await Task.Delay(1500);
                await DiagnoseBluetoothCore();
                var problems = Bt.ProblemRadios + Bt.ProblemDevices + (Bt.Radios.Count == 0 ? 1 : 0);
                if (problems > 0)
                {
                    steps[6].State = StepState.Warning;
                    steps[6].Detail = $"仍有 {problems} 项异常";
                    throw new StepWarning();
                }
                steps[6].Detail = "未发现异常";
            });

            bool ok = Bt != null && Bt.ProblemRadios == 0 && Bt.ProblemDevices == 0 && Bt.Radios.Count > 0;
            HistoryStore.Repair(BluetoothService.M, "一键修复蓝牙", ok);
            if (ok)
            {
                Log.Ok(BluetoothService.M, "修复完成：当前蓝牙设备未发现异常。可以打开蓝牙设置测试添加设备。");
                Ui?.Toast(Kind.Ok, "蓝牙已归常", "复查没有发现异常，可以打开蓝牙设置测试配对。");
            }
            else
            {
                Log.Warn(BluetoothService.M, "仍检测到蓝牙相关异常。建议重启电脑后再次运行；若仍异常，可能是 BIOS/硬件或系统兼容问题。");
                Ui?.Toast(Kind.Warn, "仍检测到蓝牙异常", "建议重启电脑后再次运行；问题持续时请检查 BIOS、硬件或系统兼容性。");
            }
        }

        public Task RunBtActionAsync(string label, Func<Task> action, bool rediagnose = true)
            => RunAsync(label, async () =>
            {
                await action();
                if (rediagnose) { await DiagnoseBluetoothCore(); UpdateOverview(); }
            }, needsAdmin: true, page: "bluetooth");

        // ================================================================ 打印机
        private PrinterInfo _selectedPrinter;
        private PrinterReport _prReport;
        private string _spooler;
        private string _usbSuspend = "未检查";
        private string _prLastCheck = "尚未诊断";

        public ObservableCollection<PrinterInfo> Printers { get; } = new ObservableCollection<PrinterInfo>();
        public ObservableCollection<PrintJobInfo> Jobs { get; } = new ObservableCollection<PrintJobInfo>();
        public ObservableCollection<Finding> PrFindings { get; } = new ObservableCollection<Finding>();
        public ObservableCollection<RepairStep> PrSteps { get; } = new ObservableCollection<RepairStep>();
        public PrinterOptions PrOptions { get; } = new PrinterOptions();
        public PrinterReport PrReport { get => _prReport; private set => Set(ref _prReport, value); }
        public string PrLastCheck { get => _prLastCheck; set => Set(ref _prLastCheck, value); }
        public string UsbSuspend { get => _usbSuspend; set => Set(ref _usbSuspend, value); }

        public string SpoolerStatus
        {
            get => _spooler;
            set { if (Set(ref _spooler, value)) { Raise(nameof(SpoolerText)); Raise(nameof(SpoolerKind)); } }
        }
        public string SpoolerText => _spooler == null ? "未检查" : _spooler == "Running" ? "运行中" : _spooler == "Stopped" ? "已停止" : _spooler == "Missing" ? "不存在" : _spooler;
        public string SpoolerKind => _spooler == null ? Kind.Muted : _spooler == "Running" ? Kind.Ok : Kind.Error;

        public PrinterInfo SelectedPrinter
        {
            get => _selectedPrinter;
            set
            {
                if (!Set(ref _selectedPrinter, value)) return;
                foreach (var p in Printers) p.IsSelected = p == value;
                Raise(nameof(HasPrinter));
                Raise(nameof(NoPrinter));
                Raise(nameof(PrinterProps));
                Raise(nameof(IsSelectedHp));
                Raise(nameof(PauseText));
                if (value != null) Settings.Set("LastPrinter", value.Name);
                ReloadJobs();
                if (PrReport != null && PrReport.Printer.Name != value?.Name) { PrFindings.Clear(); }
            }
        }

        public bool HasPrinter => _selectedPrinter != null;
        public bool NoPrinter => _selectedPrinter == null;
        public bool IsSelectedHp => PrinterService.IsHpCp1020(_selectedPrinter);
        public string PauseText => _selectedPrinter != null && _selectedPrinter.IsPaused ? "继续打印" : "暂停打印";

        public List<KeyValueItem> PrinterProps
        {
            get
            {
                var p = _selectedPrinter;
                if (p == null) return new List<KeyValueItem>();
                return new List<KeyValueItem>
                {
                    new KeyValueItem("状态", p.StatusText, p.Kind),
                    new KeyValueItem("驱动", p.DriverName),
                    new KeyValueItem("端口", p.PortName),
                    new KeyValueItem("连接方式", p.ConnectionText),
                    new KeyValueItem("打印处理器", p.PrintProcessor),
                    new KeyValueItem("数据类型", p.DataType),
                    new KeyValueItem("双向支持", p.EnableBidi ? "已开启" : "已关闭"),
                    new KeyValueItem("脱机使用", p.WorkOffline ? "是" : "否", p.WorkOffline ? Kind.Warn : null),
                    new KeyValueItem("共享", p.IsShared ? "是" : "否"),
                    new KeyValueItem("位置", string.IsNullOrEmpty(p.Location) ? "-" : p.Location),
                };
            }
        }

        public Task RefreshPrintersAsync() => RunAsync("刷新打印机", async () => { await RefreshPrintersCore(); UpdateOverview(); });

        /// <summary>在已运行的任务内部刷新打印机列表与概览（不占用任务锁）。</summary>
        public async Task RefreshPrintersAsyncInternal() { await RefreshPrintersCore(); UpdateOverview(); }

        private async Task RefreshPrintersCore()
        {
            var list = await Task.Run(() =>
            {
                try { return PrinterService.GetPrinters(); }
                catch (Exception ex) { Log.Error(PrinterService.M, "读取打印机失败：" + ex.Message); return new List<PrinterInfo>(); }
            });
            SpoolerStatus = await Task.Run(() => PrinterService.GetSpoolerStatus());
            UsbSuspend = await PrinterService.QueryUsbSuspendAsync();
            var keep = _selectedPrinter?.Name ?? Settings.Get("LastPrinter");
            Replace(Printers, list);
            var sel = list.FirstOrDefault(p => p.Name == keep)
                      ?? list.FirstOrDefault(p => p.IsHpCp1020)
                      ?? list.FirstOrDefault(p => p.IsDefault && !p.IsVirtual)
                      ?? list.FirstOrDefault(p => !p.IsVirtual)
                      ?? list.FirstOrDefault();
            _selectedPrinter = null;
            SelectedPrinter = sel;
            Log.Info(PrinterService.M, $"已刷新打印机列表：{list.Count} 台（物理 {list.Count(p => !p.IsVirtual)} 台），后台打印服务：{SpoolerText}。");
            RaiseStats();
        }

        public void ReloadJobs()
        {
            var name = _selectedPrinter?.Name;
            Jobs.Clear();
            if (name == null) return;
            Task.Run(() => { try { return PrinterService.GetJobs(name); } catch { return new List<PrintJobInfo>(); } })
                .ContinueWith(t =>
                {
                    if (_selectedPrinter?.Name != name) return;
                    Replace(Jobs, t.Result);
                }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private PrinterInfo RequirePrinter()
        {
            if (_selectedPrinter == null) throw new InvalidOperationException("请先选择打印机。");
            return _selectedPrinter;
        }

        public Task DiagnosePrinterAsync() => RunAsync("诊断打印机", async () =>
        {
            var p = RequirePrinter();
            await DiagnosePrinterCore(p);
            UpdateOverview();
        });

        private async Task DiagnosePrinterCore(PrinterInfo p)
        {
            System = await Task.Run(() => SystemInfoService.Collect());
            SystemInfoService.LogSnapshot(PrinterService.M, System);
            var report = await PrinterService.DiagnoseAsync(p);
            PrReport = report;
            SpoolerStatus = report.SpoolerStatus;
            Replace(PrFindings, report.Findings);
            Replace(Jobs, report.Jobs);
            PrLastCheck = "上次诊断：" + DateTime.Now.ToString("HH:mm:ss");
        }

        public Task PrinterRepairAsync() => RunAsync("一键修复打印机", async () =>
        {
            var p = RequirePrinter();
            await PrinterRepairCore(p);
            UpdateOverview();
            HistoryStore.FromCheck(Findings, new[] { PrinterService.M }, null);
        }, needsAdmin: true, page: "printers");

        private async Task PrinterRepairCore(PrinterInfo p)
        {
            var o = PrOptions;
            bool hp = PrinterService.IsHpCp1020(p);
            var steps = new[]
            {
                new RepairStep { Title = "备份打印机注册表" },
                new RepairStep { Title = "停止 HP 辅助服务与托盘" },
                new RepairStep { Title = "停止后台打印服务" },
                new RepairStep { Title = "清空队列 / 清理打印缓存" },
                new RepairStep { Title = "启动后台打印服务" },
                new RepairStep { Title = "恢复联机、关闭双向监控" },
                new RepairStep { Title = "恢复 HPCP1020PP + IMF" },
                new RepairStep { Title = "应用较新的 CP1020 驱动" },
                new RepairStep { Title = "重启相关 USB 设备" },
                new RepairStep { Title = "关闭 USB 选择性暂停" },
                new RepairStep { Title = "重启服务并复查" },
            };
            var guard = new RepairStep { Title = "创建系统还原点" };
            Replace(PrSteps, new[] { guard }.Concat(steps));
            Log.Step(PrinterService.M, $"开始修复：{p.Name}");
            await RestorePointStep(guard, "修复打印机之前");

            await Step(steps[0], async () =>
            {
                var path = await PrinterService.BackupRegistryAsync(p.Name);
                steps[0].Detail = path == null ? "备份失败" : global::System.IO.Path.GetFileName(path);
            });
            await Step(steps[1], o.StopHpHelpers && hp, () => PrinterService.StopHpHelpersAsync(), hp ? null : "非 HP CP1020 系列");
            await Step(steps[2], () => PrinterService.StopSpoolerAsync());
            await Step(steps[3], o.ClearJobs || o.DeepCleanSpool, async () =>
            {
                if (o.DeepCleanSpool) await PrinterService.DeepCleanSpoolAsync();
                else
                {
                    // Spooler 停止时无法通过 WMI 删除任务，直接清理该队列在缓存目录中的文件需要先启动服务
                    await PrinterService.StartSpoolerAsync();
                    await PrinterService.CancelAllJobsAsync(p.Name);
                }
            });
            await Step(steps[4], () => PrinterService.StartSpoolerAsync());
            await Step(steps[5], o.SetOnline || o.DisableBidi, async () =>
            {
                if (o.SetOnline) await PrinterService.SetOnlineAsync(p.Name);
                if (o.DisableBidi) await PrinterService.DisableBidiAsync(p.Name);
            });
            await Step(steps[6], o.RestoreHpProcessor && hp, () => PrinterService.SetHpProcessorAsync(p.Name), hp ? null : "非 HP CP1020 系列");
            await Step(steps[7], o.ApplyNewestHpDriver && hp, () => PrinterService.ApplyNewestCp1020DriverAsync(), hp ? null : "非 HP CP1020 系列");
            await Step(steps[8], o.RestartUsbDevices, () => PrinterService.RestartRelatedUsbDevicesAsync(p));
            await Step(steps[9], o.DisableUsbSuspend, () => PrinterService.DisableUsbSelectiveSuspendAsync());
            await Step(steps[10], async () =>
            {
                await PrinterService.RestartSpoolerAsync();
                await RefreshPrintersCore();
                var fresh = Printers.FirstOrDefault(x => x.Name == p.Name) ?? p;
                await DiagnosePrinterCore(fresh);
                var bad = PrFindings.Count(f => f.Kind == Kind.Error);
                if (bad > 0) { steps[10].State = StepState.Warning; steps[10].Detail = $"仍有 {bad} 项故障"; throw new StepWarning(); }
                steps[10].Detail = "状态正常";
            });
            var failed = PrSteps.Where(x => x.State == StepState.Failed || x.State == StepState.Warning && x != guard).Select(x => x.Title).ToList();
            HistoryStore.Repair(PrinterService.M, "一键修复打印机：" + p.Name, failed.Count == 0);
            if (failed.Count == 0)
            {
                Log.Ok(PrinterService.M, "修复流程完成。可以点击“打印测试页”验证。");
                Ui?.Toast(Kind.Ok, "打印机已归常", "复查没有发现故障，建议打印一张测试页确认。");
            }
            else
            {
                Log.Warn(PrinterService.M, "修复流程已结束，但有步骤未成功：" + string.Join("、", failed));
                Ui?.Toast(Kind.Warn, "修复已结束，但有步骤未成功", string.Join("、", failed));
            }
        }

        public Task RunPrinterActionAsync(string label, Func<PrinterInfo, Task> action, bool needsAdmin = false, bool refresh = true)
            => RunAsync(label, async () =>
            {
                var p = RequirePrinter();
                await action(p);
                if (refresh) { await RefreshPrintersCore(); UpdateOverview(); }
            }, needsAdmin, "printers");

        // ================================================================ 驱动仓库
        public ObservableCollection<DriverPackage> Packages { get; } = new ObservableCollection<DriverPackage>();
        public ObservableCollection<DriverStoreEntry> DriverStore { get; } = new ObservableCollection<DriverStoreEntry>();

        public void LoadPackages() => Replace(Packages, DriverRepository.Load());

        // ================================================================ 步骤执行
        private sealed class StepWarning : Exception { }

        private Task Step(RepairStep step, Func<Task> action) => Step(step, true, action);

        private async Task Step(RepairStep step, bool enabled, Func<Task> action, string skipReason = null)
        {
            if (!enabled)
            {
                step.State = StepState.Skipped;
                step.Detail = skipReason ?? "未启用";
                return;
            }
            step.State = StepState.Running;
            Activity = step.Title;
            var sw = Stopwatch.StartNew();
            try
            {
                await action();
                if (step.State == StepState.Running) step.State = StepState.Done;
            }
            catch (StepWarning)
            {
                step.State = StepState.Warning;
            }
            catch (Exception ex)
            {
                step.State = StepState.Failed;
                step.Detail = ex.Message;
                Log.Error("系统", $"步骤失败（{step.Title}）：{ex.Message}");
            }
            step.Elapsed = sw.Elapsed;
        }

        private Task RestorePointStep(RepairStep step, string reason)
            => Step(step, UseRestorePoint, async () =>
            {
                var r = await RestorePoint.EnsureAsync(reason);
                step.Detail = r.Text;
                if (r.Result == RestoreResult.Created || r.Result == RestoreResult.RecentExists) { Log.Ok("系统", "系统还原点：" + r.Text); return; }
                // 没有还原点也继续：逐项撤销不依赖它，但要让用户知道少了这层保护
                Log.Warn("系统", $"没有创建还原点（{r.Text}）。修复会继续，已改动的设置仍可在“时间线”里逐项撤销。");
                throw new StepWarning();
            });

        // ================================================================ 选项持久化
        private void LoadOptions()
        {
            Settings.Load();
            var b = BtOptions;
            b.StartServices = Settings.GetBool("bt.StartServices", true);
            b.RestartAdapters = Settings.GetBool("bt.RestartAdapters", true);
            b.ApplyIntelDriver = Settings.GetBool("bt.ApplyIntelDriver", true);
            b.RebuildProblemAdapters = Settings.GetBool("bt.RebuildProblemAdapters", true);
            b.AllowDownload = Settings.GetBool("bt.AllowDownload", true);
            b.CleanGhostDevices = Settings.GetBool("bt.CleanGhostDevices", false);
            var p = PrOptions;
            p.DisableBidi = Settings.GetBool("pr.DisableBidi", true);
            p.RestoreHpProcessor = Settings.GetBool("pr.RestoreHpProcessor", true);
            p.ApplyNewestHpDriver = Settings.GetBool("pr.ApplyNewestHpDriver", true);
            p.RestartUsbDevices = Settings.GetBool("pr.RestartUsbDevices", true);
            p.DisableUsbSuspend = Settings.GetBool("pr.DisableUsbSuspend", true);
            p.StopHpHelpers = Settings.GetBool("pr.StopHpHelpers", true);
            p.ClearJobs = Settings.GetBool("pr.ClearJobs", false);
            p.DeepCleanSpool = Settings.GetBool("pr.DeepCleanSpool", false);
            p.SetOnline = Settings.GetBool("pr.SetOnline", true);
        }

        public void SaveOptions()
        {
            var b = BtOptions;
            Settings.SetBool("bt.StartServices", b.StartServices);
            Settings.SetBool("bt.RestartAdapters", b.RestartAdapters);
            Settings.SetBool("bt.ApplyIntelDriver", b.ApplyIntelDriver);
            Settings.SetBool("bt.RebuildProblemAdapters", b.RebuildProblemAdapters);
            Settings.SetBool("bt.AllowDownload", b.AllowDownload);
            Settings.SetBool("bt.CleanGhostDevices", b.CleanGhostDevices);
            var p = PrOptions;
            Settings.SetBool("pr.DisableBidi", p.DisableBidi);
            Settings.SetBool("pr.RestoreHpProcessor", p.RestoreHpProcessor);
            Settings.SetBool("pr.ApplyNewestHpDriver", p.ApplyNewestHpDriver);
            Settings.SetBool("pr.RestartUsbDevices", p.RestartUsbDevices);
            Settings.SetBool("pr.DisableUsbSuspend", p.DisableUsbSuspend);
            Settings.SetBool("pr.StopHpHelpers", p.StopHpHelpers);
            Settings.SetBool("pr.ClearJobs", p.ClearJobs);
            Settings.SetBool("pr.DeepCleanSpool", p.DeepCleanSpool);
            Settings.SetBool("pr.SetOnline", p.SetOnline);
        }

        // ================================================================ 报告
        public string ExportReport(string path = null)
        {
            var data = new ReportData
            {
                System = System,
                HealthScore = Math.Max(0, HealthScore),
                Findings = Findings.ToList(),
                Bluetooth = Bt,
                Printers = Printers.ToList(),
                Jobs = Printers.Count == 0 ? new List<PrintJobInfo>() : SafeAllJobs(),
                Packages = Packages.ToList(),
                Logs = Log.Entries.ToList(),
            };
            return ReportService.Save(data, path);
        }

        private static List<PrintJobInfo> SafeAllJobs()
        {
            try { return PrinterService.GetJobs(null); } catch { return new List<PrintJobInfo>(); }
        }

        public static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
        {
            target.Clear();
            foreach (var i in items) target.Add(i);
        }
    }
}

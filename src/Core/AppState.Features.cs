using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace Reusual.Core
{
    /// <summary>撤销、时间线、电量与守护触发的修复。</summary>
    public sealed partial class AppState
    {
        /// <summary>修复前是否创建系统还原点（命令行 --no-restore-point 可临时关闭）。</summary>
        public bool UseRestorePoint { get => _noRestorePoint ? false : Settings.GetBool("RestorePoint", true); }
        private bool _noRestorePoint;
        public void DisableRestorePointForThisRun() => _noRestorePoint = true;

        /// <summary>演示数据模式：只用于自动截图，不读写任何真实设置。</summary>
        public bool IsDemo { get; private set; }

        public ObservableCollection<BatteryInfo> Batteries { get; } = new ObservableCollection<BatteryInfo>();
        public ObservableCollection<ChangeRecord> Changes => ChangeJournal.Records;

        // ================================================================ 撤销
        public async Task UndoAsync(ChangeRecord r)
        {
            if (r == null || !r.CanUndo) return;
            if (Ui != null)
            {
                var conflict = await UndoService.ConflictAsync(r);
                var msg = $"{r.Title}\n{r.DiffText}\n\n将恢复成修改前的状态。" + (conflict == null ? "" : "\n\n" + conflict);
                if (!await Ui.ConfirmAsync("撤销这项修改", msg, "撤销", conflict != null, Kind.Warn)) return;
            }
            await RunAsync("撤销：" + r.Title, async () =>
            {
                await UndoService.UndoAsync(r);
                Ui?.Toast(Kind.Ok, "已恢复原状", r.Title);
                await ShareFix.RefreshAsync();
            }, needsAdmin: r.Kind != ChangeKind.PrinterDefault, page: "timeline");
        }

        /// <summary>命令行 --undo：撤销最近一项；返回 null 表示没有可撤销的修改。</summary>
        public async Task<ChangeRecord> UndoLastAsync()
        {
            var r = Changes.FirstOrDefault(c => c.CanUndo);
            if (r != null) await UndoAsync(r);
            return r;
        }

        // ================================================================ 时间线
        private int _timelineDays = 30;
        private bool _timelineLoading;
        public ObservableCollection<TimelineEvent> Timeline { get; } = new ObservableCollection<TimelineEvent>();
        public ObservableCollection<Insight> Insights { get; } = new ObservableCollection<Insight>();
        public int TimelineDays { get => _timelineDays; set => Set(ref _timelineDays, value); }
        public bool TimelineLoading { get => _timelineLoading; private set => Set(ref _timelineLoading, value); }
        public event Action TimelineChanged;

        public async Task LoadTimelineAsync(int days)
        {
            if (IsDemo) { TimelineDays = days; TimelineChanged?.Invoke(); return; }
            if (TimelineLoading) return;
            TimelineLoading = true;
            try
            {
                TimelineDays = days;
                var events = await Task.Run(() => HistoryStore.Load(days));
                SetTimeline(events);
            }
            catch (Exception ex) { Log.Error("系统", "读取时间线失败：" + ex.Message); }
            finally { TimelineLoading = false; }
        }

        private void SetTimeline(List<TimelineEvent> events)
        {
            Replace(Timeline, events);
            Replace(Insights, PatternAnalyzer.Analyze(events, DateTime.Now));
            TimelineChanged?.Invoke();
        }

        // ================================================================ 守护 / 命令面板触发的动作
        /// <summary>允许通过 --run 自动执行的动作。只有这几个固定动作，不接受任意命令。</summary>
        public Task RunNamedAsync(string action)
        {
            switch (action)
            {
                case "bt.repair": return BluetoothRepairAsync();
                case "pr.repair": return PrinterRepairAsync();
                case "pr.spooler": return RestartSpoolerActionAsync();
                case "check": return FullCheckAsync();
                default: Log.Warn("系统", "忽略不认识的自动动作：" + action); return Task.CompletedTask;
            }
        }

        public Task RestartSpoolerActionAsync() => RunAsync("重启后台打印服务", async () =>
        {
            await PrinterService.RestartSpoolerAsync();
            await RefreshPrintersAsyncInternal();
            HistoryStore.Repair(PrinterService.M, "重启后台打印服务", SpoolerStatus == "Running");
            if (SpoolerStatus == "Running") Ui?.Toast(Kind.Ok, "后台打印服务已重新启动");
            else throw new InvalidOperationException("服务没有启动成功，当前状态：" + SpoolerText);
        }, needsAdmin: true, page: "printers");

        /// <summary>清空所选打印机的队列（带确认）。</summary>
        public async Task ClearQueueAsync()
        {
            var p = SelectedPrinter;
            if (p == null) { Ui?.Toast(Kind.Info, "没有选中的打印机", "请先在打印机页选择一台。"); return; }
            if (Ui != null && !await Ui.ConfirmAsync("取消所有打印任务", $"确定取消“{p.Name}”队列中的所有打印任务吗？正在打印的文档也会被取消。", "全部取消", true)) return;
            await RunPrinterActionAsync("清空打印队列", async x =>
            {
                var n = await PrinterService.CancelAllJobsAsync(x.Name);
                Ui?.Toast(Kind.Ok, n == 0 ? "队列里没有任务" : $"已取消 {n} 个任务", x.Name);
            });
        }

        // ================================================================ 命令行
        public Task<bool> CheckForCliAsync() => RunAsync("全面体检", FullCheckCore);

        public Task<bool> FixForCliAsync(string target, string printer) => RunAsync("命令行修复：" + target, async () =>
        {
            await FullCheckCore();
            switch (target)
            {
                case "all": await FixAllCore(Findings.Where(f => f.HasFix && f.FixAction != "bt.ghost")); return;
                case "bluetooth": await BluetoothRepairCore(); break;
                case "spooler": await PrinterService.RestartSpoolerAsync(); break;
                default:
                    var p = printer == null
                        ? Printers.FirstOrDefault(x => x.IsDefault) ?? throw new InvalidOperationException("没有默认打印机，请用 --printer=名称 指定。")
                        : Printers.FirstOrDefault(x => string.Equals(x.Name, printer, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException("没有找到打印机：" + printer);
                    if (target == "queue") await PrinterService.CancelAllJobsAsync(p.Name);
                    else await PrinterRepairCore(p);
                    break;
            }
            await FullCheckCore();
        });

        public bool AnyStepFailed => BtSteps.Concat(PrSteps).Any(s => s.State == StepState.Failed);
    }
}

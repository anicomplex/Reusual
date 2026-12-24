using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Reusual.Core;
using Reusual.Views;

namespace Reusual
{
    public sealed class PaletteCommand
    {
        public string Title { get; set; }
        public string Hint { get; set; }
        public string Glyph { get; set; }
        /// <summary>拼音首字母、同义词与英文，空格分隔。</summary>
        public string Keywords { get; set; }
        public string Badge { get; set; }
        public Action Run { get; set; }
    }

    /// <summary>Ctrl+K 命令面板：没有鼠标时，几个键就能完成任何操作。</summary>
    public partial class MainWindow
    {
        private List<PaletteCommand> _commands;
        private IInputElement _focusBeforePalette;

        private List<PaletteCommand> BuildCommands()
        {
            PaletteCommand C(string glyph, string title, string hint, string keywords, Action run, bool admin = false)
                => new PaletteCommand { Glyph = glyph, Title = title, Hint = hint, Keywords = keywords, Run = run, Badge = admin && !_state.IsAdmin ? "需要管理员" : null };
            PaletteCommand Go(string page, string glyph, string keywords) => C(glyph, "打开" + PageInfo[page].Title, PageInfo[page].Subtitle, keywords, () => SelectNav(page));

            return new List<PaletteCommand>
            {
                C("\uE9D9", "全面体检", "检查蓝牙、打印机与服务，不做修改", "qmtj tj 诊断 检查 check scan", () => _ = _state.FullCheckAsync()),
                C("\uE90F", "一键修复全部", "处理体检发现的所有可修复问题", "yjxfqb xf fix all repair", () => _ = _state.FixAllAsync(), true),
                C("\uE702", "修复蓝牙", "启动服务、重启适配器、重装驱动并复查", "xfly xly 蓝牙坏了 蓝牙断开 bluetooth", () => { SelectNav("bluetooth"); _ = _state.BluetoothRepairAsync(); }, true),
                C("\uE749", "修复打印机", "对当前选中的打印机执行完整修复", "xfdyj xdyj 打印机坏了 不出纸 printer", () => { SelectNav("printers"); _ = _state.PrinterRepairAsync(); }, true),
                C("\uE74D", "清空打印队列", "取消当前打印机的所有任务", "qkdydl qdl qdydl 取消任务 卡住 queue cancel clear", () => _ = _state.ClearQueueAsync()),
                C("\uE72C", "重启后台打印服务", "打印任务提交不了、队列卡死时使用", "cqhtdyfw cqdyfw spooler 打印服务 restart", () => _ = _state.RestartSpoolerActionAsync(), true),
                C("\uE8A5", "打印测试页", "向当前打印机发送 Windows 测试页", "dycsy csy test page", () => _ = _state.RunPrinterActionAsync("打印测试页", p => PrinterService.PrintTestPageAsync(p.Name))),
                C("\uE72D", "处理共享打印报错 0x0000011b", "两台电脑的打印安全级别不一致", "11b 0x11b gxdy 共享 连不上", () => OpenShare("0x0000011b")),
                C("\uE72D", "处理共享打印报错 0x00000709", "打印机名无效，或连接方式不被接受", "709 0x709 gxdy 共享 连不上", () => OpenShare("0x00000709")),
                C("\uE7A7", "撤销最近一项修改", "恢复本工具最近改动的设置", "cxzjyxxg cx hhy 后悔药 恢复 undo", () => _ = UndoLatest(), true),
                Go("dashboard", "\uE80F", "gl sy 首页 home"), Go("bluetooth", "\uE702", "ly bluetooth 电量 dl"), Go("printers", "\uE749", "dyj printer"), Go("share", "\uE72D", "gxdy share"),
                Go("timeline", "\uE81C", "sjx sjxycx 时间线 规律 历史 timeline history"), Go("drivers", "\uE7B8", "qdck driver 驱动"), Go("logs", "\uE9D9", "yxrz log 日志"), Go("settings", "\uE713", "sz 守护 开机自启 settings"),
                C("\uE8A5", "导出诊断报告", "生成 HTML 报告", "dczdbg bg report export", ExportReportInteractive),
                C("\uE74E", "保存日志", "把运行日志存成文本文件", "bcrz log save", LogsView.SaveLogInteractive),
                C("\uE793", "切换深色 / 浅色", "立即切换界面主题", "qhzt ssms dark light theme 主题 夜间", ToggleTheme),
                C("\uE702", "打开 Windows 蓝牙设置", "添加或移除蓝牙设备", "lysz pair 配对 添加设备", () => Shell.Open("ms-settings:bluetooth")),
                C("\uE749", "打开 Windows 打印机设置", "添加或移除打印机", "dyjsz 添加打印机", () => Shell.Open("ms-settings:printers")),
                C("\uE772", "打开设备管理器", "devmgmt.msc", "sbglq device manager", () => Shell.Open(Shell.Sys("mmc.exe"), "devmgmt.msc")),
                C("\uE765", "查看全部快捷键", "F1", "kjj shortcut help 帮助", ShowShortcuts),
            };
        }

        private void OpenShare(string code)
        {
            SelectNav("share");
            (_pages["share"] as ShareView)?.ShowCode(code);
        }

        private async System.Threading.Tasks.Task UndoLatest()
        {
            if (await _state.UndoLastAsync() == null) Toast(Kind.Info, "没有可撤销的修改", "本工具还没有改动过系统设置，或都已经撤销。");
        }

        internal void OpenPalette(string query = "")
        {
            _commands = BuildCommands();
            _focusBeforePalette = Keyboard.FocusedElement;
            PaletteLayer.Visibility = Visibility.Visible;
            PaletteLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
            PaletteInput.Text = query;
            Filter();
            Dispatcher.BeginInvoke(new Action(() => { PaletteInput.Focus(); PaletteInput.CaretIndex = PaletteInput.Text.Length; }), DispatcherPriority.Input);
        }

        internal void ClosePalette()
        {
            PaletteLayer.Visibility = Visibility.Collapsed;
            _focusBeforePalette?.Focus();
        }

        private void Filter()
        {
            if (_commands == null) return;
            var q = PaletteInput.Text;
            var list = _commands.Select((c, i) => (c, i, s: PaletteMatcher.Score(q, c.Title, c.Keywords))).Where(x => x.s > 0)
                .OrderByDescending(x => x.s).ThenBy(x => x.i).Select(x => x.c).ToList();
            PaletteList.ItemsSource = list;
            PaletteList.SelectedIndex = list.Count > 0 ? 0 : -1;
            PaletteEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (list.Count > 0) PaletteList.ScrollIntoView(list[0]);
        }

        private void Palette_TextChanged(object sender, TextChangedEventArgs e) => Filter();

        private void Palette_KeyDown(object sender, KeyEventArgs e)
        {
            int n = PaletteList.Items.Count;
            if (e.Key == Key.Enter) { e.Handled = true; RunSelected(); }
            else if (n > 0 && (e.Key == Key.Down || e.Key == Key.Up || e.Key == Key.Tab))
            {
                int d = e.Key == Key.Up || e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1;
                PaletteList.SelectedIndex = (PaletteList.SelectedIndex + d + n) % n;
                PaletteList.ScrollIntoView(PaletteList.SelectedItem);
                e.Handled = true;
            }
        }

        private void RunSelected()
        {
            if (!(PaletteList.SelectedItem is PaletteCommand c)) return;
            ClosePalette();
            c.Run();
        }

        private void Palette_ItemClick(object sender, MouseButtonEventArgs e)
        {
            if (ItemsControl.ContainerFromElement(PaletteList, e.OriginalSource as DependencyObject) is ListBoxItem) RunSelected();
        }

        private void Palette_Click(object sender, RoutedEventArgs e) => OpenPalette();
        private void PaletteLayer_MouseDown(object sender, MouseButtonEventArgs e) { if (e.OriginalSource == PaletteLayer) ClosePalette(); }
    }
}

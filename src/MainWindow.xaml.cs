using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Reusual.Core;
using Reusual.Views;

namespace Reusual
{
    public sealed class ToastItem
    {
        public string Kind { get; set; }
        public string Title { get; set; }
        public string Message { get; set; }
    }

    public partial class MainWindow : Window, IUiHost
    {
        private readonly AppState _state = AppState.Instance;
        private readonly Dictionary<string, FrameworkElement> _pages = new Dictionary<string, FrameworkElement>();
        private readonly ObservableCollection<ToastItem> _toasts = new ObservableCollection<ToastItem>();
        private TaskCompletionSource<bool> _dialogTcs;
        private string _current;

        private static readonly Dictionary<string, (string Title, string Subtitle)> PageInfo = new Dictionary<string, (string, string)>
        {
            ["dashboard"] = ("概览", "一站式体检蓝牙与打印子系统，发现问题一键修复"),
            ["bluetooth"] = ("蓝牙", "适配器、服务、驱动与设备实例的诊断和修复"),
            ["printers"] = ("打印机", "打印队列、后台打印服务、驱动绑定与 USB 连接的诊断和修复"),
            ["share"] = ("共享打印", "局域网共享打印机连不上时，按错误代码定位并修复"),
            ["timeline"] = ("时间线与撤销", "找出故障规律；本工具改过的设置可以逐项恢复"),
            ["drivers"] = ("驱动仓库", "离线驱动完整性校验、安装，以及系统第三方驱动包管理"),
            ["logs"] = ("运行日志", "所有命令与操作的完整记录，可筛选、搜索、导出"),
            ["settings"] = ("设置", "外观、行为与关于"),
        };

        public MainWindow(string startPage, string autoRun = null)
        {
            InitializeComponent();
            DataContext = _state;
            _state.Ui = this;
            ToastHost.ItemsSource = _toasts;

            if (_state.IsAdmin)
            {
                PermBadge.SetResourceReference(Border.BackgroundProperty, "SuccessSoftBrush");
                PermGlyph.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
                PermGlyph.Text = "\uE73E";
                PermHint.Text = "可执行完整修复";
            }

            StateChanged += (s, e) => UpdateMaximizeState();
            SourceInitialized += (s, e) => ApplyWindowCorners();
            PreviewKeyDown += OnPreviewKeyDown;
            ThemeManager.ThemeChanged += () =>
            {
                ThemeButton.Tag = ThemeManager.IsDark ? "\uE706" : "\uE708";
            };
            ThemeButton.Tag = ThemeManager.IsDark ? "\uE706" : "\uE708";

            Log.Info("系统", $"{AppPaths.AppName} v{AppPaths.Version} 已启动。项目目录：{AppPaths.ProjectDir}");
            Log.Info("系统", _state.IsAdmin ? "当前权限：管理员，可以执行完整修复。" : "当前权限：标准用户。诊断可用，修复前请以管理员身份重启。");
            if (!Shell.IsWindows) Log.Error("系统", "当前不是 Windows 系统，本工具无法执行修复。");

            Loaded += async (s, e) =>
            {
                SelectNav(startPage);
                _state.LoadPackages();
                if (_state.IsDemo) return;
                if (autoRun != null) { await _state.RefreshPrintersAsync(); await _state.RunNamedAsync(autoRun); }
                else if (Settings.GetBool("AutoCheck", true)) await _state.FullCheckAsync();
                else await _state.RefreshPrintersAsync();
            };
        }

        // ================================================================ 导航
        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && rb.CommandParameter is string page) ShowPage(page);
        }

        private void SelectNav(string page)
        {
            RadioButton rb;
            switch (page)
            {
                case "bluetooth": rb = NavBluetooth; break;
                case "printers": rb = NavPrinters; break;
                case "share": rb = NavShare; break;
                case "timeline": rb = NavTimeline; break;
                case "drivers": rb = NavDrivers; break;
                case "logs": rb = NavLogs; break;
                case "settings": rb = NavSettings; break;
                default: rb = NavDashboard; break;
            }
            if (rb.IsChecked == true) ShowPage((string)rb.CommandParameter);
            else rb.IsChecked = true;
        }

        public void Navigate(string page) => SelectNav(page);

        private void ShowPage(string page)
        {
            if (_current == page) return;
            _current = page;
            if (!_pages.TryGetValue(page, out var view))
            {
                switch (page)
                {
                    case "bluetooth": view = new BluetoothView(); break;
                    case "printers": view = new PrinterView(); break;
                    case "share": view = new ShareView(); break;
                    case "timeline": view = new TimelineView(); break;
                    case "drivers": view = new DriversView(); break;
                    case "logs": view = new LogsView(); break;
                    case "settings": view = new SettingsView(); break;
                    default: view = new DashboardView(); break;
                }
                view.DataContext = _state;
                _pages[page] = view;
            }
            var info = PageInfo.TryGetValue(page, out var i) ? i : ("", "");
            PageTitle.Text = info.Item1;
            PageSubtitle.Text = info.Item2;
            PageHost.Content = view;

            // 页面进入动画：淡入 + 上移
            var tt = new TranslateTransform(0, 14);
            view.RenderTransform = tt;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            view.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
        }

        // ================================================================ 键盘
        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (DialogLayer.Visibility == Visibility.Visible)
            {
                if (e.Key == Key.Escape) { CloseDialog(false); e.Handled = true; }
                return;
            }
            if (PaletteLayer.Visibility == Visibility.Visible)
            {
                if (e.Key == Key.Escape || e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control) { ClosePalette(); e.Handled = true; }
                return;
            }
            var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (key == Key.F1) { ShowShortcuts(); e.Handled = true; return; }
            if (key == Key.F5) { _ = DiagnoseCurrent(); e.Handled = true; return; }
            if (!ctrl) return;
            switch (key)
            {
                case Key.D1: case Key.NumPad1: SelectNav("dashboard"); break;
                case Key.D2: case Key.NumPad2: SelectNav("bluetooth"); break;
                case Key.D3: case Key.NumPad3: SelectNav("printers"); break;
                case Key.D4: case Key.NumPad4: SelectNav("share"); break;
                case Key.D5: case Key.NumPad5: SelectNav("timeline"); break;
                case Key.D6: case Key.NumPad6: SelectNav("drivers"); break;
                case Key.D7: case Key.NumPad7: SelectNav("logs"); break;
                case Key.D8: case Key.NumPad8: SelectNav("settings"); break;
                case Key.K: OpenPalette(); break;
                case Key.R: _ = RepairCurrent(); break;
                case Key.T: ToggleTheme(); break;
                case Key.E: ExportReportInteractive(); break;
                case Key.S: LogsView.SaveLogInteractive(); break;
                case Key.L when shift: Log.Clear(); Log.Info("系统", "日志已清空。"); break;
                default: return;
            }
            e.Handled = true;
        }

        private Task DiagnoseCurrent()
        {
            switch (_current)
            {
                case "bluetooth": return _state.DiagnoseBluetoothAsync();
                case "printers": return _state.DiagnosePrinterAsync();
                default: return _state.FullCheckAsync();
            }
        }

        private Task RepairCurrent()
        {
            switch (_current)
            {
                case "bluetooth": return _state.BluetoothRepairAsync();
                case "printers": return _state.PrinterRepairAsync();
                default: return _state.FixAllAsync();
            }
        }

        public void ShowShortcuts()
        {
            var panel = new StackPanel();
            foreach (var sc in ShortcutCatalog.All)
            {
                var k = sc.Keys;
                var d = sc.Description;
                var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                var chip = new ContentControl { Content = k, Style = (Style)FindResource("Chip"), Tag = "accent", HorizontalAlignment = HorizontalAlignment.Left };
                var t = new TextBlock { Text = d, Style = (Style)FindResource("Text.Secondary"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(t, 1);
                g.Children.Add(chip); g.Children.Add(t);
                panel.Children.Add(g);
            }
            _ = ShowDialogAsync("键盘快捷键", "鼠标不可用时，也可以通过以下快捷键完成全部操作：", "知道了", null, Kind.Info, panel);
        }

        // ================================================================ 侧边栏快捷键
        private const double ShortcutRowHeight = 22;          // 与模板中的行高一致
        private const double ShortcutCardChrome = 10 + 10 + 20 + 6; // 内边距 + 标题行 + 标题间距
        private int _shortcutRows = int.MinValue;

        private void ShortcutHost_SizeChanged(object sender, SizeChangedEventArgs e) => FitShortcuts();

        /// <summary>窗口较矮时压缩导航项，把省下的高度留给快捷键卡片。</summary>
        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            double h = ActualHeight < 780 ? 33 : 38;
            foreach (var item in NavPanel.Children.OfType<RadioButton>()) item.Height = h;
        }

        /// <summary>根据侧边栏剩余高度决定显示几行；按重要性保留，显示时仍按清单顺序排列。</summary>
        private void FitShortcuts()
        {
            var all = ShortcutCatalog.Sidebar.ToList();
            var height = ShortcutHost.ActualHeight;
            var rows = (int)Math.Floor((height - ShortcutCardChrome) / ShortcutRowHeight);
            rows = Math.Min(rows, all.Count);
            if (rows < 3) rows = height >= 24 ? -1 : -2; // -1：只显示一行 F1 提示；-2：什么都不显示
            if (rows == _shortcutRows) return;
            _shortcutRows = rows;

            if (rows >= 3)
            {
                var keep = new HashSet<ShortcutInfo>(all.OrderBy(x => x.SidebarPriority).Take(rows));
                ShortcutRows.ItemsSource = all.Where(keep.Contains).ToList();
                ShortcutCard.Visibility = Visibility.Visible;
                ShortcutHint.Visibility = Visibility.Collapsed;
            }
            else
            {
                ShortcutCard.Visibility = Visibility.Collapsed;
                ShortcutHint.Visibility = rows == -1 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        // ================================================================ 窗口
        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void UpdateMaximizeState()
        {
            // 无边框窗口最大化时会超出屏幕边缘，补偿边距
            RootGrid.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
            MaxButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        private void ApplyWindowCorners()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                int round = 2; // DWMWCP_ROUND（Windows 11 圆角）
                DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
            }
            catch { }
        }

        private void Theme_Click(object sender, RoutedEventArgs e) => ToggleTheme();

        private void ToggleTheme()
        {
            var mode = ThemeManager.IsDark ? "light" : "dark";
            Settings.Set("Theme", mode);
            ThemeManager.Apply(mode, ThemeManager.Accent);
            (_pages.TryGetValue("settings", out var s) ? s as SettingsView : null)?.SyncFromSettings();
        }

        private void Help_Click(object sender, RoutedEventArgs e) => ShowShortcuts();
        private void Elevate_Click(object sender, RoutedEventArgs e) => _state.RelaunchAsAdmin(_current);
        private void HideBanner_Click(object sender, RoutedEventArgs e) => AdminBanner.Visibility = Visibility.Collapsed;
        private void OpenLogs_Click(object sender, RoutedEventArgs e) => SelectNav("logs");

        public void ExportReportInteractive()
        {
            try
            {
                var path = _state.ExportReport();
                Log.Ok("系统", "诊断报告已导出：" + path);
                Toast(Kind.Ok, "诊断报告已导出", path);
                if (Settings.GetBool("OpenReport", true)) Shell.Open(path);
            }
            catch (Exception ex) { Toast(Kind.Error, "导出失败", ex.Message); }
        }

        // ================================================================ 通知
        public void Toast(string kind, string title, string message = null)
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => Toast(kind, title, message))); return; }
            var item = new ToastItem { Kind = kind ?? Kind.Info, Title = title, Message = message };
            _toasts.Add(item);
            while (_toasts.Count > 4) _toasts.RemoveAt(0);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(kind == Kind.Error ? 8 : 5) };
            timer.Tick += (s, e) => { timer.Stop(); _toasts.Remove(item); };
            timer.Start();
        }

        private void Toast_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is ToastItem t) _toasts.Remove(t);
        }

        // ================================================================ 供自动截图使用
        internal void ClearToasts() => _toasts.Clear();
        internal void CancelDialog() => CloseDialog(false);
        internal FrameworkElement CurrentView => PageHost.Content as FrameworkElement;

        // ================================================================ 对话框
        public Task<bool> ConfirmAsync(string title, string message, string okText = "确定", bool danger = false, string kind = "warn")
            => ShowDialogAsync(title, message, okText, "取消", danger ? Kind.Error : kind, null, danger);

        public Task<bool> ShowDialogAsync(string title, string message, string okText, string cancelText, string kind, UIElement extra = null, bool danger = false)
        {
            _dialogTcs?.TrySetResult(false);
            _dialogTcs = new TaskCompletionSource<bool>();
            DialogTitle.Text = title;
            DialogMessage.Text = message ?? "";
            DialogMessage.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            DialogOk.Content = okText ?? "确定";
            DialogOk.Style = (Style)FindResource(danger ? "Btn.Danger" : "Btn.Primary");
            DialogCancel.Visibility = cancelText == null ? Visibility.Collapsed : Visibility.Visible;
            DialogCancel.Content = cancelText ?? "取消";
            DialogBadge.Tag = kind;
            DialogIcon.Tag = kind;
            DialogExtra.Children.Clear();
            if (extra != null) DialogExtra.Children.Add(extra);

            DialogLayer.Visibility = Visibility.Visible;
            DialogLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
            var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };
            DialogScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
            DialogScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
            Dispatcher.BeginInvoke(new Action(() => (cancelText == null || !danger ? DialogOk : DialogCancel).Focus()), DispatcherPriority.Input);
            return _dialogTcs.Task;
        }

        private void CloseDialog(bool result)
        {
            DialogLayer.Visibility = Visibility.Collapsed;
            var tcs = _dialogTcs;
            _dialogTcs = null;
            tcs?.TrySetResult(result);
        }

        private void DialogOk_Click(object sender, RoutedEventArgs e) => CloseDialog(true);
        private void DialogCancel_Click(object sender, RoutedEventArgs e) => CloseDialog(false);

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            // 后台守护开启时，关闭窗口只是收到托盘
            if (!e.Cancel && ((App)Application.Current).KeepRunningInTray(this)) e.Cancel = true;
        }

        protected override void OnClosed(EventArgs e)
        {
            if (!_state.IsDemo) _state.SaveOptions();
            base.OnClosed(e);
            if (!ScreenshotRunner.Active) Application.Current.Shutdown();
        }
    }
}

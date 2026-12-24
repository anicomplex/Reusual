using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Reusual.Core;

namespace Reusual.Views
{
    public partial class LogsView : UserControl
    {
        private readonly ListCollectionView _view;
        private string _level = "";
        private string _module = "";
        private string _search = "";
        private readonly DispatcherTimer _searchDelay;
        private bool _scrollPending;

        public LogsView()
        {
            InitializeComponent();
            _view = new ListCollectionView(Log.Entries) { Filter = Match };
            List.ItemsSource = _view;
            _searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            _searchDelay.Tick += (s, e) => { _searchDelay.Stop(); _search = Search.Text.Trim(); Refresh(); };
            Log.Entries.CollectionChanged += Entries_CollectionChanged;
            IsVisibleChanged += (s, e) => { if (IsVisible) { UpdateCounts(); ScrollToEnd(); } };
            UpdateCounts();
        }

        private bool Match(object o)
        {
            var e = (LogEntry)o;
            switch (_level)
            {
                case "step": if (e.Level != LogLevel.Step) return false; break;
                case "problem": if (e.Level != LogLevel.Warning && e.Level != LogLevel.Error) return false; break;
                case "error": if (e.Level != LogLevel.Error) return false; break;
            }
            if (_module.Length > 0 && e.Module != _module) return false;
            if (_search.Length > 0 && (e.Message ?? "").IndexOf(_search, StringComparison.OrdinalIgnoreCase) < 0) return false;
            return true;
        }

        private void Entries_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (!IsVisible) return;
            UpdateCountsDeferred();
            if (AutoScroll.IsChecked == true) ScrollToEnd();
        }

        private bool _countPending;
        private void UpdateCountsDeferred()
        {
            if (_countPending) return;
            _countPending = true;
            Dispatcher.BeginInvoke(new Action(() => { _countPending = false; UpdateCounts(); }), DispatcherPriority.Background);
        }

        private void UpdateCounts()
        {
            int ok = 0, warn = 0, err = 0;
            foreach (var e in Log.Entries)
            {
                if (e.Level == LogLevel.Success) ok++;
                else if (e.Level == LogLevel.Warning) warn++;
                else if (e.Level == LogLevel.Error) err++;
            }
            CountTotal.Text = Log.Entries.Count.ToString("N0");
            CountOk.Text = ok.ToString("N0");
            CountWarn.Text = warn.ToString("N0");
            CountError.Text = err.ToString("N0");
            Empty.Visibility = _view.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ScrollToEnd()
        {
            if (_scrollPending) return;
            _scrollPending = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _scrollPending = false;
                if (_view.Count > 0) List.ScrollIntoView(_view.GetItemAt(_view.Count - 1));
            }), DispatcherPriority.Background);
        }

        private void Refresh()
        {
            _view.Refresh();
            UpdateCounts();
            ScrollToEnd();
        }

        private void Filter_Changed(object sender, TextChangedEventArgs e)
        {
            _searchDelay.Stop();
            _searchDelay.Start();
        }

        private void Level_Checked(object sender, RoutedEventArgs e)
        {
            _level = (sender as RadioButton)?.CommandParameter as string ?? "";
            if (_view != null) Refresh();
        }

        private void Module_Checked(object sender, RoutedEventArgs e)
        {
            _module = (sender as RadioButton)?.CommandParameter as string ?? "";
            if (_view != null) Refresh();
        }

        private void AutoScroll_Checked(object sender, RoutedEventArgs e) { if (_view != null) ScrollToEnd(); }

        private string CurrentText(bool selectedOnly)
        {
            var sb = new StringBuilder();
            var items = selectedOnly && List.SelectedItems.Count > 0
                ? List.SelectedItems.Cast<LogEntry>().OrderBy(x => Log.Entries.IndexOf(x))
                : _view.Cast<LogEntry>();
            foreach (var e in items) sb.AppendLine(e.ToString());
            return sb.ToString();
        }

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            var text = CurrentText(true);
            if (string.IsNullOrEmpty(text)) return;
            try { Clipboard.SetText(text); AppState.Instance.Ui?.Toast(Kind.Ok, "已复制到剪贴板", List.SelectedItems.Count > 0 ? $"{List.SelectedItems.Count} 条选中记录" : $"{_view.Count} 条记录"); }
            catch (Exception ex) { AppState.Instance.Ui?.Toast(Kind.Error, "复制失败", ex.Message); }
        }

        private void List_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) { Copy_Click(sender, e); e.Handled = true; }
            if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control) { List.SelectAll(); e.Handled = true; }
        }

        private void Save_Click(object sender, RoutedEventArgs e) => SaveLogInteractive();

        private void Report_Click(object sender, RoutedEventArgs e) => (Application.Current.MainWindow as MainWindow)?.ExportReportInteractive();

        private async void Clear_Click(object sender, RoutedEventArgs e)
        {
            if (Log.Entries.Count == 0) return;
            if (AppState.Instance.Ui == null || await AppState.Instance.Ui.ConfirmAsync("清空日志", $"清空当前 {Log.Entries.Count:N0} 条日志记录？建议先保存。", "清空", true))
            {
                Log.Clear();
                UpdateCounts();
            }
        }

        /// <summary>弹出保存对话框，把完整日志写成 UTF-8 文本。</summary>
        public static void SaveLogInteractive()
        {
            var dlg = new SaveFileDialog
            {
                Title = "保存日志",
                FileName = $"修复日志-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
                Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
                InitialDirectory = Directory.Exists(AppPaths.ReportDir) ? AppPaths.ReportDir : AppPaths.BaseDir
            };
            if (dlg.ShowDialog(Application.Current.MainWindow) != true) return;
            try
            {
                File.WriteAllText(dlg.FileName, BuildHeader() + Log.ExportText(), new UTF8Encoding(true));
                AppState.Instance.Ui?.Toast(Kind.Ok, "日志已保存", dlg.FileName);
            }
            catch (Exception ex) { AppState.Instance.Ui?.Toast(Kind.Error, "保存失败", ex.Message); }
        }

        /// <summary>退出时自动保存日志到 logs 目录（设置中可关闭）。</summary>
        public static void AutoSave()
        {
            try
            {
                if (Log.Entries.Count < 3) return;
                var dir = Path.Combine(AppPaths.BaseDir, "logs");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, $"log-{DateTime.Now:yyyyMMdd-HHmmss}.txt"), BuildHeader() + Log.ExportText(), new UTF8Encoding(true));
                // 只保留最近 30 份
                foreach (var old in new DirectoryInfo(dir).GetFiles("log-*.txt").OrderByDescending(f => f.Name).Skip(30))
                    old.Delete();
            }
            catch { }
        }

        private static string BuildHeader()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"{AppPaths.AppName} v{AppPaths.Version}");
            sb.AppendLine($"计算机：{Environment.MachineName}    时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}    权限：{(Shell.IsAdmin ? "管理员" : "标准用户")}");
            sb.AppendLine(new string('=', 72));
            return sb.ToString();
        }
    }
}

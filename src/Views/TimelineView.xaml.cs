using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Reusual.Core;

namespace Reusual.Views
{
    public partial class TimelineView : UserControl
    {
        private const int Preview = 12;
        private static AppState S => AppState.Instance;
        private bool _all;

        public TimelineView()
        {
            InitializeComponent();
            S.TimelineChanged += Render;
            HistoryStore.Changed += () => { if (IsVisible) _ = S.LoadTimelineAsync(S.TimelineDays); };
            // 每次切到本页都重新读取，保证看到刚发生的事件
            IsVisibleChanged += (s, e) => { if (IsVisible && Days30.IsLoaded) _ = S.LoadTimelineAsync(S.TimelineDays); };
            Loaded += (s, e) => { if (!AnyChecked) Days30.IsChecked = true; };
        }

        private bool AnyChecked => ((Panel)Days30.Parent).Children.OfType<RadioButton>().Any(r => r.IsChecked == true);

        private void Render()
        {
            Chart.SetData(S.Timeline, S.TimelineDays, DateTime.Now);
            // 唤醒、睡眠和例行体检很多，明细里默认只列值得看的；图上仍然全部显示
            var list = S.Timeline.Where(e => _all || e.Type != EventType.Sleep && e.Type != EventType.Wake && e.Type != EventType.Check).ToList();
            EventList.ItemsSource = _all ? list.Take(400).ToList() : list.Take(Preview).ToList();
            NoEvents.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            MoreButton.Visibility = _all || S.Timeline.Count > Math.Min(Preview, list.Count) ? Visibility.Visible : Visibility.Collapsed;
            MoreButton.Content = _all ? "收起" : $"显示全部 {S.Timeline.Count} 条（含睡眠、唤醒与体检）";
        }

        private void Days_Checked(object sender, RoutedEventArgs e) => _ = S.LoadTimelineAsync(int.Parse((string)((RadioButton)sender).CommandParameter));
        private void Refresh_Click(object sender, RoutedEventArgs e) => _ = S.LoadTimelineAsync(S.TimelineDays);
        private void More_Click(object sender, RoutedEventArgs e) { _all = !_all; Render(); }
        private async void Undo_Click(object sender, RoutedEventArgs e) { if ((sender as FrameworkElement)?.DataContext is ChangeRecord r) await S.UndoAsync(r); }
        private void Rstrui_Click(object sender, RoutedEventArgs e) => Shell.Open(Shell.Sys("rstrui.exe"));
        private void Backups_Click(object sender, RoutedEventArgs e) => Shell.OpenFolder(AppPaths.BackupDir);

        private async void Clear_Click(object sender, RoutedEventArgs e)
        {
            if (S.Ui != null && !await S.Ui.ConfirmAsync("清空故障记录", "只清空本工具自己记录的故障、修复和体检历史，不影响 Windows 系统日志，也不影响右侧的修改记录与撤销。", "清空", true)) return;
            HistoryStore.Clear();
        }
    }
}

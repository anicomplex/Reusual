using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Reusual.Core;
using Reusual.Guard;

namespace Reusual.Views
{
    public partial class SettingsView : UserControl
    {
        private bool _syncing;

        public SettingsView()
        {
            InitializeComponent();

            foreach (var a in ThemeManager.Accents)
            {
                var rb = new RadioButton
                {
                    Style = (Style)FindResource("Swatch"),
                    Background = a.Preview,
                    GroupName = "Accent",
                    Tag = a.Key,
                    ToolTip = a.Name,
                };
                rb.Checked += Accent_Checked;
                Swatches.Children.Add(rb);
            }

            ShortcutList.ItemsSource = ShortcutCatalog.All;

            BaseDirText.Text = AppPaths.ProjectDir;
            BaseDirText.ToolTip = AppPaths.ProjectDir;
            DriversDirText.Text = AppPaths.DriversDir;
            DriversDirText.ToolTip = AppPaths.DriversDir;
            RuntimeText.Text = $".NET Framework {Environment.Version} · {(Environment.Is64BitProcess ? "64" : "32")} 位进程";

            SyncFromSettings();
        }

        /// <summary>从设置文件刷新界面状态（外部切换主题后调用）。</summary>
        public void SyncFromSettings()
        {
            _syncing = true;
            try
            {
                var mode = Settings.Get("Theme", "system");
                ModeSystem.IsChecked = mode != "light" && mode != "dark";
                ModeLight.IsChecked = mode == "light";
                ModeDark.IsChecked = mode == "dark";
                foreach (var rb in Swatches.Children.OfType<RadioButton>())
                    rb.IsChecked = (string)rb.Tag == ThemeManager.Accent;
                AccentName.Text = "当前：" + (ThemeManager.Accents.FirstOrDefault(a => a.Key == ThemeManager.Accent)?.Name ?? "");
                AutoCheck.IsChecked = Settings.GetBool("AutoCheck", true);
                AutoSaveLog.IsChecked = Settings.GetBool("AutoSaveLog", true);
                OpenReport.IsChecked = Settings.GetBool("OpenReport", true);
                RestorePoint.IsChecked = Settings.GetBool("RestorePoint", true);
                BatteryAlert.IsChecked = Settings.GetBool("BatteryAlert", true);
                Guard.IsChecked = TrayGuard.Enabled;
                AutoStart.IsChecked = TrayGuard.AutoStart;
            }
            finally { _syncing = false; }
        }

        private void Mode_Checked(object sender, RoutedEventArgs e)
        {
            if (_syncing || !IsInitialized) return;
            var mode = (sender as RadioButton)?.CommandParameter as string ?? "system";
            Settings.Set("Theme", mode);
            ThemeManager.Apply(mode, ThemeManager.Accent);
        }

        private void Accent_Checked(object sender, RoutedEventArgs e)
        {
            if (_syncing) return;
            var key = (sender as RadioButton)?.Tag as string;
            if (key == null) return;
            Settings.Set("Accent", key);
            ThemeManager.Apply(ThemeManager.Mode, key);
            AccentName.Text = "当前：" + (ThemeManager.Accents.FirstOrDefault(a => a.Key == key)?.Name ?? "");
        }

        private void Toggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_syncing || !(sender is CheckBox cb) || !(cb.Tag is string key)) return;
            Settings.SetBool(key, cb.IsChecked == true);
        }

        private void Guard_Changed(object sender, RoutedEventArgs e)
        {
            if (_syncing) return;
            bool on = Guard.IsChecked == true;
            TrayGuard.Enabled = on;
            if (on) TrayGuard.Start(((App)Application.Current).ShowMain);
            else
            {
                TrayGuard.Stop();
                AutoStart.IsChecked = false; // 守护关了还开机自启没有意义
            }
        }

        private void AutoStart_Changed(object sender, RoutedEventArgs e)
        {
            if (_syncing) return;
            try { TrayGuard.AutoStart = AutoStart.IsChecked == true; }
            catch (Exception ex)
            {
                AppState.Instance.Ui?.Toast(Kind.Error, "设置开机自启失败", ex.Message);
                SyncFromSettings();
            }
        }

        private async void ResetOptions_Click(object sender, RoutedEventArgs e)
        {
            var s = AppState.Instance;
            if (s.Ui != null && !await s.Ui.ConfirmAsync("恢复默认值", "把蓝牙与打印机修复流程中的所有选项恢复为推荐的默认值？", "恢复", false, Kind.Info))
                return;
            var b = s.BtOptions;
            b.StartServices = true; b.RestartAdapters = true; b.ApplyIntelDriver = true;
            b.RebuildProblemAdapters = true; b.AllowDownload = true; b.CleanGhostDevices = false;
            var p = s.PrOptions;
            p.DisableBidi = true; p.RestoreHpProcessor = true; p.ApplyNewestHpDriver = true; p.RestartUsbDevices = true;
            p.DisableUsbSuspend = true; p.StopHpHelpers = true; p.ClearJobs = false; p.DeepCleanSpool = false; p.SetOnline = true;
            s.SaveOptions();
            s.Ui?.Toast(Kind.Ok, "已恢复默认选项");
        }

        private static void OpenDir(string dir)
        {
            try { Directory.CreateDirectory(dir); Shell.OpenFolder(dir); }
            catch (Exception ex) { AppState.Instance.Ui?.Toast(Kind.Error, "无法打开目录", ex.Message); }
        }

        private void OpenSettingsDir_Click(object sender, RoutedEventArgs e) => OpenDir(AppPaths.SettingsDir);
        private void OpenReports_Click(object sender, RoutedEventArgs e) => OpenDir(AppPaths.ReportDir);
        private void OpenBackups_Click(object sender, RoutedEventArgs e) => OpenDir(AppPaths.BackupDir);
        private void OpenLogs_Click(object sender, RoutedEventArgs e) => OpenDir(Path.Combine(AppPaths.BaseDir, "logs"));
        private void Elevate_Click(object sender, RoutedEventArgs e) => AppState.Instance.RelaunchAsAdmin("settings");
    }
}

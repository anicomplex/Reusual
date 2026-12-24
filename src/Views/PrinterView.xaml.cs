using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Reusual.Core;

namespace Reusual.Views
{
    public partial class PrinterView : UserControl
    {
        private AppState S => AppState.Instance;

        public PrinterView() { InitializeComponent(); }

        private async void Refresh_Click(object sender, RoutedEventArgs e) => await S.RefreshPrintersAsync();
        private async void Diagnose_Click(object sender, RoutedEventArgs e) => await S.DiagnosePrinterAsync();
        private async void Repair_Click(object sender, RoutedEventArgs e) => await S.PrinterRepairAsync();
        private void ReloadJobs_Click(object sender, RoutedEventArgs e) => S.ReloadJobs();

        private async void RestartSpooler_Click(object sender, RoutedEventArgs e)
            => await S.RunAsync("重启后台打印服务", async () => { await PrinterService.RestartSpoolerAsync(); await S.RefreshPrintersAsyncInternal(); }, needsAdmin: true, page: "printers");

        private async void TestPage_Click(object sender, RoutedEventArgs e)
            => await S.RunPrinterActionAsync("打印测试页", async p =>
            {
                if (await PrinterService.PrintTestPageAsync(p.Name)) S.Ui.Toast(Kind.Ok, "测试页已提交", $"已向“{p.Name}”发送 Windows 测试页。");
                await System.Threading.Tasks.Task.Delay(5000);
                await PrinterService.LogRecentEventsAsync(p.Name, 20);
            });

        private async void Pdf_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Title = "选择要打印的 PDF 文件", Filter = "PDF 文件 (*.pdf)|*.pdf|所有文件 (*.*)|*.*" };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
            var file = dlg.FileName;
            await S.RunPrinterActionAsync("提交 PDF 打印", async p =>
            {
                if (await PrinterService.PrintPdfAsync(p.Name, file)) S.Ui.Toast(Kind.Ok, "PDF 打印已提交", Path.GetFileName(file));
            });
        }

        private async void CancelAll_Click(object sender, RoutedEventArgs e)
        {
            var p = S.SelectedPrinter;
            if (p == null) return;
            if (!await S.Ui.ConfirmAsync("取消所有打印任务", $"确定要取消“{p.Name}”队列中的所有打印任务吗？\n正在打印的文档也会被取消。", "全部取消", true)) return;
            await S.RunPrinterActionAsync("取消所有打印任务", async x =>
            {
                var n = await PrinterService.CancelAllJobsAsync(x.Name);
                S.Ui.Toast(Kind.Ok, "打印队列已处理", $"已提交取消 {n} 个任务。");
            });
        }

        private async void SetDefault_Click(object sender, RoutedEventArgs e) => await S.RunPrinterActionAsync("设为默认打印机", p => PrinterService.SetDefaultAsync(p.Name));
        private async void Online_Click(object sender, RoutedEventArgs e) => await S.RunPrinterActionAsync("恢复联机", p => PrinterService.SetOnlineAsync(p.Name), needsAdmin: true);
        private async void PauseResume_Click(object sender, RoutedEventArgs e) => await S.RunPrinterActionAsync("暂停/继续打印机", p => PrinterService.PauseResumeAsync(p.Name, !p.IsPaused), needsAdmin: true);

        private void Prefs_Click(object sender, RoutedEventArgs e) { if (S.SelectedPrinter != null) PrinterService.OpenPrinterPreferences(S.SelectedPrinter.Name); }
        private void Props_Click(object sender, RoutedEventArgs e) { if (S.SelectedPrinter != null) PrinterService.OpenPrinterProperties(S.SelectedPrinter.Name); }
        private void Queue_Click(object sender, RoutedEventArgs e) { if (S.SelectedPrinter != null) PrinterService.OpenQueueWindow(S.SelectedPrinter.Name); }

        private async void JobPause_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is PrintJobInfo j)) return;
            await PrinterService.PauseResumeJobAsync(j, !j.IsPaused);
            S.ReloadJobs();
        }

        private async void JobCancel_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is PrintJobInfo j)) return;
            if (!await S.Ui.ConfirmAsync("取消打印任务", $"取消任务 #{j.JobId}“{j.Document}”？", "取消任务", true)) return;
            if (!await PrinterService.CancelJobAsync(j)) S.Ui.Toast(Kind.Warn, "取消失败", "其他用户的任务可能需要管理员权限。");
            S.ReloadJobs();
        }

        private async void HpInstaller_Click(object sender, RoutedEventArgs e)
        {
            if (!File.Exists(PrinterService.HpFullInstaller) && !File.Exists(PrinterService.HpBasicInstaller))
            {
                if (await S.Ui.ConfirmAsync("未找到 HP 离线安装包", "精简包未包含 HP 安装程序。可以把 LJCP1025_Series_Full_Solution_Ver4_2.exe 放到：\n" +
                                            Path.GetDirectoryName(PrinterService.HpFullInstaller) + "\n\n现在打开 HP 官方驱动下载页吗？", "打开官网", false, Kind.Info))
                    Shell.Open("https://support.hp.com/cn-zh/drivers");
                return;
            }
            await PrinterService.RunHpInstallerAsync();
        }

        private async void ApplyHpDriver_Click(object sender, RoutedEventArgs e)
            => await S.RunAsync("应用 CP1020 驱动", PrinterService.ApplyNewestCp1020DriverAsync, needsAdmin: true, page: "printers");

        private async void DeepClean_Click(object sender, RoutedEventArgs e)
        {
            if (!await S.Ui.ConfirmAsync("深度清理后台打印缓存", "将停止后台打印服务，删除 spool\\PRINTERS 中的全部缓存文件后重新启动。\n所有打印机队列中的未完成任务都会被清除。继续吗？", "清理", true)) return;
            await S.RunAsync("深度清理打印缓存", async () =>
            {
                await PrinterService.StopSpoolerAsync();
                var n = await PrinterService.DeepCleanSpoolAsync();
                await PrinterService.StartSpoolerAsync();
                await S.RefreshPrintersAsyncInternal();
                S.Ui.Toast(Kind.Ok, "缓存已清理", $"删除 {n} 个缓存文件，后台打印服务已重新启动。");
            }, needsAdmin: true, page: "printers");
        }

        private async void EnableLog_Click(object sender, RoutedEventArgs e)
            => await S.RunAsync("启用打印服务日志", PrinterService.EnablePrintServiceLogAsync, needsAdmin: true, page: "printers");

        private async void Backup_Click(object sender, RoutedEventArgs e)
            => await S.RunPrinterActionAsync("备份打印机注册表", async p =>
            {
                var path = await PrinterService.BackupRegistryAsync(p.Name);
                if (path != null) S.Ui.Toast(Kind.Ok, "注册表已备份", Path.GetFileName(path));
            }, needsAdmin: false, refresh: false);

        private void BackupFolder_Click(object sender, RoutedEventArgs e) => Shell.OpenFolder(AppPaths.BackupDir);
        private void PrinterSettings_Click(object sender, RoutedEventArgs e) => Shell.Open("ms-settings:printers");
        private void PrintMgmt_Click(object sender, RoutedEventArgs e) => Shell.Open(Shell.Sys("mmc.exe"), "printmanagement.msc");
        private void DevMgr_Click(object sender, RoutedEventArgs e) => Shell.Open(Shell.Sys("mmc.exe"), "devmgmt.msc");
    }
}

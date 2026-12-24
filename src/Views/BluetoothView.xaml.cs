using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Reusual.Core;

namespace Reusual.Views
{
    public partial class BluetoothView : UserControl
    {
        private AppState S => AppState.Instance;

        public BluetoothView() { InitializeComponent(); }

        private async void Diagnose_Click(object sender, RoutedEventArgs e) => await S.DiagnoseBluetoothAsync();
        private async void Repair_Click(object sender, RoutedEventArgs e) => await S.BluetoothRepairAsync();
        private async void RestartAll_Click(object sender, RoutedEventArgs e) => await S.RunBtActionAsync("重启蓝牙适配器", BluetoothService.RestartAllRadiosAsync);
        private async void StartServices_Click(object sender, RoutedEventArgs e) => await S.RunBtActionAsync("启动蓝牙服务", BluetoothService.StartServicesAsync);
        private async void Scan_Click(object sender, RoutedEventArgs e) => await S.RunBtActionAsync("扫描硬件改动", BluetoothService.ScanDevicesAsync);

        private async void RestartOne_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is PnpDeviceInfo d)
                await S.RunBtActionAsync("重启适配器", () => BluetoothService.RestartDeviceAsync(d));
        }

        private async void RebuildOne_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is PnpDeviceInfo d)) return;
            if (!await S.Ui.ConfirmAsync("删除并重建适配器", $"将删除“{d.Name}”的设备实例并重新扫描硬件，期间蓝牙会短暂断开。\n已配对的设备记录通常会保留。继续吗？", "删除并重建", true))
                return;
            await S.RunBtActionAsync("重建适配器", async () =>
            {
                await BluetoothService.RemoveDeviceAsync(d);
                await System.Threading.Tasks.Task.Delay(2000);
                await BluetoothService.ScanDevicesAsync();
            });
        }

        private void CopyId_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is PnpDeviceInfo d)
            {
                try { Clipboard.SetText(d.InstanceId ?? ""); S.Ui.Toast(Kind.Ok, "已复制实例 ID", d.InstanceId); } catch { }
            }
        }

        private async void Ghost_Click(object sender, RoutedEventArgs e)
        {
            if (!await S.Ui.ConfirmAsync("清理历史蓝牙实例", "将删除所有“未连接”的蓝牙设备实例（旧网卡、已移除的适配器残留）。\n当前连接的设备不受影响。继续吗？", "清理", true))
                return;
            await S.RunBtActionAsync("清理历史蓝牙实例", async () => { await BluetoothService.CleanGhostDevicesAsync(); });
        }

        private async void InstallInf_Click(object sender, RoutedEventArgs e)
        {
            await S.RunBtActionAsync("安装 Intel 离线驱动", async () =>
            {
                var infs = BluetoothService.FindIntelInfs();
                if (infs.Count == 0) { Log.Warn(BluetoothService.M, "项目和本机都没有 Intel 蓝牙 INF。"); S.Ui.Toast(Kind.Warn, "未找到 Intel 驱动 INF", "可尝试下载官方安装包。"); return; }
                bool ok = true;
                foreach (var inf in infs) ok &= await BluetoothService.InstallInfAsync(inf, BluetoothService.M);
                S.Ui.Toast(ok ? Kind.Ok : Kind.Warn, ok ? "驱动已应用" : "驱动应用存在问题", ok ? "Intel 蓝牙驱动已安装到系统。" : "请查看日志了解详情。");
            });
        }

        private async void Installer_Click(object sender, RoutedEventArgs e)
        {
            if (!File.Exists(BluetoothService.InstallerPath))
            {
                if (await S.Ui.ConfirmAsync("未找到离线安装包", "精简包中未包含 Intel 安装包（约 100 MB）。\n现在从 Intel 官网下载吗？下载后会校验 Intel 数字签名。", "立即下载", false, Kind.Info))
                    Download_Click(sender, e);
                return;
            }
            await S.RunBtActionAsync("运行 Intel 离线安装包", async () => { await BluetoothService.RunIntelInstallerAsync(false); }, rediagnose: false);
        }

        private async void Download_Click(object sender, RoutedEventArgs e)
        {
            await S.RunAsync("下载 Intel 驱动", async () =>
            {
                var progress = new System.Progress<double>(p => { S.ActivityProgress = p; S.Activity = $"正在下载 Intel 驱动 {p:0}%"; });
                if (await BluetoothService.DownloadIntelInstallerAsync(progress))
                    S.Ui.Toast(Kind.Ok, "下载完成", "安装包已保存到驱动目录，签名校验通过。");
                else
                    S.Ui.Toast(Kind.Error, "下载失败", "请检查网络，或手动从 Intel 官网下载。");
            });
        }

        private void Settings_Click(object sender, RoutedEventArgs e) => Shell.Open("ms-settings:bluetooth");
        private void DevMgr_Click(object sender, RoutedEventArgs e) => Shell.Open(Shell.Sys("mmc.exe"), "devmgmt.msc");
        private void IntelPage_Click(object sender, RoutedEventArgs e) => Shell.Open(BluetoothService.IntelDriverPage);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Reusual.Core;

namespace Reusual.Views
{
    public partial class DriversView : UserControl
    {
        private AppState S => AppState.Instance;
        private List<DriverStoreEntry> _store = new List<DriverStoreEntry>();

        public DriversView()
        {
            InitializeComponent();
            RootText.Text = AppPaths.DriversDir;
        }

        private static DriverPackage Pkg(object sender) => (sender as FrameworkElement)?.DataContext as DriverPackage;

        private async void Verify_Click(object sender, RoutedEventArgs e)
        {
            var p = Pkg(sender);
            if (p == null) return;
            if (p.NotBundled) { await ExplainNotBundledAsync(p); return; }
            await S.RunAsync("校验驱动包", async () => { await DriverRepository.VerifyAsync(p); });
        }

        private async System.Threading.Tasks.Task ExplainNotBundledAsync(DriverPackage p)
        {
            var text = $"这一份程序没有附带“{p.Name}”的驱动文件，所以不能离线安装。其他功能不受影响。\n\n可以从官网下载安装程序，或者把驱动文件放到：\n{p.RootPath}";
            if (string.IsNullOrEmpty(p.SupportPage)) { S.Ui.Toast(Kind.Warn, "没有附带驱动文件", p.RootPath); return; }
            if (await S.Ui.ConfirmAsync("没有附带驱动文件", text, "打开官网", false, Kind.Info)) Shell.Open(p.SupportPage);
        }

        private async void VerifyAll_Click(object sender, RoutedEventArgs e)
        {
            if (S.Packages.Count > 0 && S.Packages.All(p => p.NotBundled))
            {
                S.Ui.Toast(Kind.Warn, "没有离线驱动文件", "这一份程序没有附带驱动文件，没有可校验的内容。");
                return;
            }
            await S.RunAsync("校验全部驱动包", async () =>
            {
                int bad = 0;
                foreach (var p in S.Packages.ToList())
                {
                    var r = await DriverRepository.VerifyAsync(p);
                    bad += r.bad + r.missing;
                }
                S.Ui.Toast(bad == 0 ? Kind.Ok : Kind.Error, bad == 0 ? "全部驱动文件完整" : $"发现 {bad} 个问题文件", bad == 0 ? "所有文件的 SHA256 与清单一致。" : "请查看日志，并重新获取损坏或缺失的驱动文件。");
            });
        }

        private async void Install_Click(object sender, RoutedEventArgs e)
        {
            var p = Pkg(sender);
            if (p == null) return;
            if (p.NotBundled) { await ExplainNotBundledAsync(p); return; }
            if (!p.InfExists) { S.Ui.Toast(Kind.Error, "INF 文件不存在", p.InfPath); return; }
            if (!await S.Ui.ConfirmAsync("安装驱动到系统", $"将使用 pnputil 把“{p.Name}”添加到系统驱动库，并安装到匹配的设备。\n\n{p.InfPath}", "安装", false, Kind.Info))
                return;
            await S.RunAsync("安装驱动包", async () =>
            {
                var ok = await BluetoothService.InstallInfAsync(p.InfPath, DriverRepository.M);
                S.Ui.Toast(ok ? Kind.Ok : Kind.Warn, ok ? "驱动安装完成" : "驱动安装未完全成功", ok ? p.Name : "请查看日志了解 pnputil 输出。");
            }, needsAdmin: true, page: "drivers");
        }

        private async void Installer_Click(object sender, RoutedEventArgs e)
        {
            var p = Pkg(sender);
            if (p == null) return;
            if (p.InstallerExists)
            {
                var path = p.InstallerPath;
                var sig = await System.Threading.Tasks.Task.Run(() => Signature.Verify(path));
                Log.Info(DriverRepository.M, $"安装包签名：{sig}");
                if (!sig.Valid && !await S.Ui.ConfirmAsync("签名无效", $"该安装包没有有效的数字签名：\n{path}\n\n仍要运行吗？", "仍然运行", true))
                    return;
                Shell.Open(path);
                Log.Ok(DriverRepository.M, $"已启动安装包：{Path.GetFileName(path)}");
                return;
            }
            // 未打包：下载或手动选择
            if (p.CanDownload && p.Category == "bluetooth" && await S.Ui.ConfirmAsync("下载官方安装包", $"精简包未包含安装程序。现在从官方地址下载吗？\n{p.InstallerUrl}", "下载", false, Kind.Info))
            {
                await S.RunAsync("下载安装包", async () =>
                {
                    var progress = new Progress<double>(v => { S.ActivityProgress = v; S.Activity = $"正在下载 {v:0}%"; });
                    if (await BluetoothService.DownloadIntelInstallerAsync(progress)) S.Ui.Toast(Kind.Ok, "下载完成", "签名校验通过，可以运行安装包。");
                    RefreshPackages();
                });
                return;
            }
            var dlg = new OpenFileDialog { Title = "选择本地安装包（将复制到驱动目录）", Filter = "安装程序 (*.exe)|*.exe" };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
            try
            {
                var target = AppPaths.Resolve(p.Installer);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(dlg.FileName, target, true);
                var sig = Signature.Verify(target);
                Log.Info(DriverRepository.M, $"已导入安装包：{target}（签名：{sig}）");
                S.Ui.Toast(sig.Valid ? Kind.Ok : Kind.Warn, "安装包已导入", sig.Valid ? sig.Subject : "注意：该文件没有有效的数字签名。");
                RefreshPackages();
            }
            catch (Exception ex) { S.Ui.Toast(Kind.Error, "导入失败", ex.Message); }
        }

        private void RefreshPackages() => S.LoadPackages();

        private void Folder_Click(object sender, RoutedEventArgs e)
        {
            var p = Pkg(sender);
            if (p != null) Shell.OpenFolder(p.RootPath);
        }

        private void Support_Click(object sender, RoutedEventArgs e)
        {
            var p = Pkg(sender);
            if (p != null && !string.IsNullOrEmpty(p.SupportPage)) Shell.Open(p.SupportPage);
        }

        private void OpenRoot_Click(object sender, RoutedEventArgs e) => Shell.OpenFolder(AppPaths.DriversDir);

        // ---------------------------------------------------------------- 系统驱动库
        private async void LoadStore_Click(object sender, RoutedEventArgs e)
        {
            await S.RunAsync("读取系统驱动库", async () =>
            {
                _store = await DriverRepository.EnumerateDriverStoreAsync();
                Log.Info(DriverRepository.M, $"系统驱动库中共有 {_store.Count} 个第三方驱动包。");
                ApplyFilter();
            });
        }

        private void StoreSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();
        private void Filter_Checked(object sender, RoutedEventArgs e) => ApplyFilter();

        private void ApplyFilter()
        {
            if (StoreList == null) return;
            IEnumerable<DriverStoreEntry> q = _store;
            var text = StoreSearch?.Text?.Trim();
            if (!string.IsNullOrEmpty(text))
                q = q.Where(x => (x.PublishedName + " " + x.OriginalName + " " + x.Provider + " " + x.ClassName).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
            if (FilterBt?.IsChecked == true) q = q.Where(x => x.ClassKind == Kind.Info);
            if (FilterPr?.IsChecked == true) q = q.Where(x => x.ClassKind == Kind.Ok);
            var list = q.ToList();
            StoreList.ItemsSource = list;
            StoreHint.Text = _store.Count == 0 ? "点击“读取驱动库”列出系统中已安装的第三方驱动包（pnputil /enum-drivers）。" : $"显示 {list.Count} / {_store.Count} 个驱动包";
        }

        private async void DeleteDriver_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is DriverStoreEntry d)) return;
            if (!await S.Ui.ConfirmAsync("删除驱动包", $"从系统驱动库删除 {d.PublishedName}（{d.OriginalName}，{d.Provider}）？\n如果仍有设备在使用该驱动，删除会失败且不会造成影响。", "删除", true))
                return;
            await S.RunAsync("删除驱动包", async () =>
            {
                if (await DriverRepository.DeleteDriverPackageAsync(d.PublishedName))
                {
                    _store.Remove(d);
                    ApplyFilter();
                    S.Ui.Toast(Kind.Ok, "驱动包已删除", d.PublishedName);
                }
                else S.Ui.Toast(Kind.Warn, "删除失败", "驱动可能仍被设备使用。");
            }, needsAdmin: true, page: "drivers");
        }
    }
}

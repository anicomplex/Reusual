using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Reusual.Core;

namespace Reusual.Views
{
    public partial class ShareView : UserControl
    {
        private static AppState S => AppState.Instance;

        public ShareView()
        {
            InitializeComponent();
            HostItems.ItemsSource = ShareFix.Items.Where(i => i.IsHost).ToList();
            ClientItems.ItemsSource = ShareFix.Items.Where(i => !i.IsHost).ToList();
            foreach (var code in new[] { "0x0000011b", "0x00000709", "0x00000005", "0x00000035", "0x000006ba" })
            {
                var b = new Button { Content = code, Style = (Style)FindResource("Btn.Small"), Margin = new Thickness(0, 0, 8, 8) };
                b.Click += (s, e) => { CodeBox.Text = code; CodeBox.CaretIndex = code.Length; };
                CodeChips.Children.Add(b);
            }
            PathBox.Text = Settings.Get("SharePath");
            Loaded += async (s, e) => { if (!S.IsDemo) await ShareFix.RefreshAsync(); };
        }

        public void ShowCode(string code) => CodeBox.Text = code;

        private void Code_Changed(object sender, TextChangedEventArgs e)
        {
            var err = PrintErrorCatalog.Lookup(CodeBox.Text);
            ErrorCard.Visibility = err != null ? Visibility.Visible : Visibility.Collapsed;
            ErrorUnknown.Visibility = err == null && PrintErrorCatalog.ParseCode(CodeBox.Text) != null ? Visibility.Visible : Visibility.Collapsed;
            foreach (var i in ShareFix.Items) i.Recommended = err != null && err.Fixes.Contains(i.Id);
            if (err == null) return;
            ErrorCode.Content = err.CodeText;
            ErrorTitle.Text = err.Title;
            ErrorCause.Text = err.Cause;
            ErrorSteps.Text = err.StepsText;
        }

        private bool TryPath(out string host, out string share)
        {
            if (SharePath.TryParse(PathBox.Text, out host, out share)) { Settings.Set("SharePath", PathBox.Text.Trim()); return true; }
            S.Ui?.Toast(Kind.Warn, "地址格式不对", @"请填写 \\电脑名\共享名，例如 \\DESKTOP-01\HP1025。");
            return false;
        }

        private void Path_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; Check_Click(sender, e); } }

        private async void Check_Click(object sender, RoutedEventArgs e)
        {
            if (!TryPath(out var host, out var share)) return;
            CheckResults.ItemsSource = null;
            await S.RunAsync("检测共享连接", async () => CheckResults.ItemsSource = await ShareFix.CheckAsync(host, share));
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            if (!TryPath(out var host, out var share)) return;
            if (share.Length == 0) { S.Ui?.Toast(Kind.Warn, "还缺共享名", @"添加打印机需要完整地址：\\电脑名\共享名。"); return; }
            ShareFix.AddPrinter(host, share);
        }

        private void Cred_Click(object sender, RoutedEventArgs e) => Shell.Open(Shell.Sys("control.exe"), "/name Microsoft.CredentialManager");
        private async void Refresh_Click(object sender, RoutedEventArgs e) => await ShareFix.RefreshAsync();

        private async void Item_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is ShareFixItem i)) return;
            if (i.On == true)
            {
                await S.RunAsync("恢复默认：" + i.Title, async () => { await ShareFix.RevertAsync(i); S.Ui?.Toast(Kind.Ok, "已恢复 Windows 默认设置", i.Title); }, needsAdmin: true, page: "share");
                return;
            }
            if (i.IsRisky && S.IsAdmin && S.Ui != null &&
                !await S.Ui.ConfirmAsync("这一项会降低安全性", i.Risk + "\n\n应用时会重启后台打印服务。之后可以随时恢复。", "我了解风险，应用", true)) return;
            await S.RunAsync(i.Title, async () => { await ShareFix.ApplyAsync(i); S.Ui?.Toast(Kind.Ok, "已生效", i.Title + "。请在另一台电脑上重试。"); }, needsAdmin: true, page: "share");
        }
    }
}

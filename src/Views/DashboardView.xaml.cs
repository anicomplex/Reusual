using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Reusual.Core;

namespace Reusual.Views
{
    public partial class DashboardView : UserControl
    {
        private AppState S => AppState.Instance;

        public DashboardView() { InitializeComponent(); }

        private async void Check_Click(object sender, RoutedEventArgs e) => await S.FullCheckAsync();
        private async void FixAll_Click(object sender, RoutedEventArgs e) => await S.FixAllAsync();

        private async void Fix_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is Finding f) await S.FixAsync(f);
        }

        private void GoBluetooth(object sender, MouseButtonEventArgs e) => S.Ui?.Navigate("bluetooth");
        private void GoPrinters(object sender, MouseButtonEventArgs e) => S.Ui?.Navigate("printers");

        private void Quick_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button b) || !(b.CommandParameter is string target)) return;
            if (target.EndsWith(".msc")) Shell.Open(Shell.Sys("mmc.exe"), target);
            else Shell.Open(target);
        }

        private void Report_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.ExportReportInteractive();
        private void Hero_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is FrameworkElement fe)
                fe.Clip = new System.Windows.Media.RectangleGeometry(new Rect(e.NewSize), 20, 20);
        }

        private void Folder_Click(object sender, RoutedEventArgs e) => Shell.OpenFolder(AppPaths.ProjectDir);
    }
}

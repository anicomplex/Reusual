using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Reusual.Core;
using Reusual.Guard;

namespace Reusual
{
    /// <summary>
    /// --shots=目录：依次打开每个页面并截图，同时收集界面异常与数据绑定错误。供自动构建检查界面用。
    /// 截图由 WPF 自己渲染，不依赖桌面是否可见；有任何错误时退出码为 1。
    /// </summary>
    public static class ScreenshotRunner
    {
        public static bool Active { get; private set; }
        public static readonly List<string> Errors = new List<string>();

        private sealed class BindingListener : TraceListener
        {
            private readonly StringBuilder _line = new StringBuilder();
            public override void Write(string m) => _line.Append(m);
            public override void WriteLine(string m) { Errors.Add("绑定错误：" + _line + m); _line.Clear(); }
        }

        public static async Task<int> RunAsync(CliOptions o)
        {
            Active = true;
            Directory.CreateDirectory(o.ShotsDir);
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Listeners.Add(new BindingListener());
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;

            var state = AppState.Instance;
            var prefix = o.Demo ? "demo-" : "real-";
            try
            {
                if (o.Demo) state.LoadDemo();
                ThemeManager.Apply("light", "indigo");
                var w = new MainWindow("dashboard") { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
                if (o.Demo) w.Title += "（演示数据）";
                w.Show();
                await Task.Delay(1500);
                for (int i = 0; i < 120 && state.IsBusy; i++) await Task.Delay(500);

                foreach (var theme in o.ShotsTheme != null ? new[] { o.ShotsTheme } : new[] { "light", "dark" })
                {
                    ThemeManager.Apply(theme, "indigo");
                    foreach (var page in new[] { "dashboard", "bluetooth", "printers", "share", "timeline", "drivers", "logs", "settings" })
                    {
                        w.Navigate(page);
                        await Task.Delay(700);
                        if (page == "share") ((Views.ShareView)w.CurrentView).ShowCode("0x0000011b");
                        for (int i = 0; i < 60 && state.TimelineLoading; i++) await Task.Delay(500);
                        w.ClearToasts();
                        await Task.Delay(500);
                        Save(w, Path.Combine(o.ShotsDir, $"{prefix}{theme}-{page}.png"));
                        await SaveScrolled(w, Path.Combine(o.ShotsDir, $"{prefix}{theme}-{page}-2.png"));
                    }
                    w.OpenPalette("清队列"); await Task.Delay(500);
                    Save(w, Path.Combine(o.ShotsDir, $"{prefix}{theme}-palette.png")); w.ClosePalette();
                    var dialog = w.ConfirmAsync("这一项会降低安全性", ShareFix.Get("host.rpcprivacy").Risk, "我了解风险，应用", true); await Task.Delay(500);
                    Save(w, Path.Combine(o.ShotsDir, $"{prefix}{theme}-dialog.png")); w.CancelDialog(); await dialog;
                    var alert = new AlertWindow(new GuardAlert { Module = "蓝牙", Title = "蓝牙适配器出现故障", Detail = "设备无法启动（代码 10）。蓝牙鼠标、键盘和耳机可能已经断开。", FixAction = "bt.repair", FixLabel = "修复蓝牙" });
                    alert.Show(); await Task.Delay(700);
                    Save(alert, Path.Combine(o.ShotsDir, $"{prefix}{theme}-alert.png")); alert.Close();
                }
                w.Width = w.MinWidth; w.Height = w.MinHeight;
                ThemeManager.Apply("light", "indigo");
                foreach (var page in o.ShotsTheme == "dark" ? new string[0] : new[] { "dashboard", "printers", "timeline" })
                {
                    w.Navigate(page); await Task.Delay(900); w.ClearToasts(); await Task.Delay(200);
                    Save(w, Path.Combine(o.ShotsDir, $"{prefix}small-{page}.png"));
                }
                w.Close();
            }
            catch (Exception ex) { Errors.Add("截图过程异常：" + ex); }

            var distinct = Errors.Distinct().ToList();
            if (o.ShotsTheme != null) prefix += o.ShotsTheme + "-";
            File.WriteAllLines(Path.Combine(o.ShotsDir, prefix + "errors.txt"), distinct, new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(o.ShotsDir, prefix + "log.txt"), Log.ExportText(), new UTF8Encoding(true));
            return distinct.Count == 0 ? 0 : 1;
        }

        private static async Task SaveScrolled(MainWindow w, string path)
        {
            var sv = FindAll<ScrollViewer>(w.CurrentView).OrderByDescending(x => x.ScrollableHeight).FirstOrDefault();
            if (sv == null || sv.ScrollableHeight < 40) return;
            sv.ScrollToBottom(); await Task.Delay(300);
            Save(w, path);
            sv.ScrollToTop();
        }

        private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) yield break;
            if (root is T hit) yield return hit;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                foreach (var r in FindAll<T>(VisualTreeHelper.GetChild(root, i))) yield return r;
        }

        private static void Save(Window w, string path)
        {
            var root = (FrameworkElement)w.Content;
            const double scale = 1.5;
            int pw = (int)Math.Ceiling(w.ActualWidth * scale), ph = (int)Math.Ceiling(w.ActualHeight * scale);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var bounds = new Rect(0, 0, w.ActualWidth, w.ActualHeight);
                if (w.Background != null) dc.DrawRectangle(w.Background, null, bounds);
                var content = VisualTreeHelper.GetDescendantBounds(root);
                if (!content.IsEmpty)
                    dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, bounds);
            }
            var bmp = new RenderTargetBitmap(pw, ph, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bmp.Render(visual);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = File.Create(path)) enc.Save(f);
        }
    }
}

using System;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Reusual.Cli;
using Reusual.Core;
using Reusual.Guard;

namespace Reusual
{
    public partial class App : Application
    {
        // 名称沿用改名前的，避免新旧版本同时在托盘里运行
        private const string InstanceName = @"Local\OneClickRepair.Instance", ShowName = @"Local\OneClickRepair.Show";
        private Mutex _instance;
        private EventWaitHandle _showEvent;
        private RegisteredWaitHandle _showWait;
        private bool _exiting;

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            DispatcherUnhandledException += OnUnhandled;
            AppDomain.CurrentDomain.UnhandledException += (s, a) => Log.Error("系统", "未处理的异常：" + a.ExceptionObject);

            var cli = CliOptions.Parse(e.Args);
            if (cli.Mode == RunMode.Invalid && !Shell.HasParentConsole) { MessageBox.Show(cli.Error + "\n\n" + CliOptions.HelpText, AppPaths.AppName, MessageBoxButton.OK, MessageBoxImage.Warning); Shutdown(CliRunner.BadArgs); return; }

            var state = AppState.Instance; // 加载设置
            ChangeJournal.Load();
            if (cli.IsConsole) { Shutdown(await CliRunner.RunAsync(cli)); return; }

            ThemeManager.Apply(Settings.Get("Theme", "system"), Settings.Get("Accent", "indigo"));
            if (cli.Mode == RunMode.Screenshots) { Shutdown(await ScreenshotRunner.RunAsync(cli)); return; }
            ThemeManager.WatchSystem();
            if (!AcquireInstance(cli.Takeover)) { Shutdown(0); return; }

            TrayGuard.RefreshAutoStart();
            if (TrayGuard.Enabled) TrayGuard.Start(ShowMain);
            // 开机自启时只留在托盘；守护已被关闭则没有必要驻留
            if (cli.Tray) { if (TrayGuard.Current == null) Shutdown(0); return; }
            OpenMain(cli.Page ?? "dashboard", cli.AutoRun);
        }

        private void OpenMain(string page, string autoRun = null)
        {
            var window = new MainWindow(page, autoRun);
            MainWindow = window;
            window.Show();
        }

        /// <summary>显示主窗口并执行一个固定动作（来自守护提醒或托盘菜单）。</summary>
        public void ShowMainAndRun(string page, string action)
        {
            // 窗口第一次打开时会自动体检并占住任务，后发起的修复会被拒绝；所以把动作交给窗口，由它代替体检执行
            if (!(MainWindow is MainWindow)) { OpenMain(page, action); return; }
            ShowMain();
            AppState.Instance.Ui?.Navigate(page);
            _ = AppState.Instance.RunNamedAsync(action);
        }

        public void ShowMain()
        {
            if (!(MainWindow is MainWindow w)) { OpenMain("dashboard"); return; }
            w.Show();
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
        }

        /// <summary>主窗口关闭时调用。守护开启时只隐藏窗口；返回 true 表示窗口应当保留。</summary>
        public bool KeepRunningInTray(Window w)
        {
            if (_exiting || TrayGuard.Current == null) return false;
            w.Hide();
            TrayGuard.Current.NotifyStillRunning();
            return true;
        }

        public void ExitCompletely()
        {
            _exiting = true;
            TrayGuard.Stop();
            Shutdown();
        }

        // ================================================================ 单实例
        /// <summary>已有实例时让它显示窗口并返回 false。takeover 用于提权重启：等旧实例退出后接手。</summary>
        private bool AcquireInstance(bool takeover)
        {
            try
            {
                // 显式授权当前用户，否则管理员实例创建的对象普通权限实例打不开
                var me = WindowsIdentity.GetCurrent().User;
                var ms = new MutexSecurity(); ms.AddAccessRule(new MutexAccessRule(me, MutexRights.FullControl, AccessControlType.Allow));
                _instance = new Mutex(false, InstanceName, out _, ms);
                bool owned;
                try { owned = _instance.WaitOne(takeover ? TimeSpan.FromSeconds(20) : TimeSpan.Zero); }
                catch (AbandonedMutexException) { owned = true; }

                var es = new EventWaitHandleSecurity(); es.AddAccessRule(new EventWaitHandleAccessRule(me, EventWaitHandleRights.FullControl, AccessControlType.Allow));
                _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName, out _, es);
                if (!owned) { _showEvent.Set(); return false; }
                _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (s, t) => Dispatcher.BeginInvoke(new Action(ShowMain)), null, Timeout.Infinite, false);
                return true;
            }
            catch (Exception ex)
            {
                // 多用户或权限特殊时放弃单实例限制，保证程序总能打开
                Log.Warn("系统", "单实例检查失败：" + ex.Message);
                return true;
            }
        }

        private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Error("系统", "界面异常：" + e.Exception.Message);
            ScreenshotRunner.Errors.Add("界面异常：" + e.Exception);
            AppState.Instance.Ui?.Toast(Kind.Error, "发生异常", e.Exception.Message);
            e.Handled = true;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            TrayGuard.Stop();
            if (!AppState.Instance.IsDemo)
            {
                AppState.Instance.SaveOptions();
                if (Settings.GetBool("AutoSaveLog", true) && Log.Entries.Count > 0) Views.LogsView.AutoSave();
            }
            _showWait?.Unregister(null);
            try { _instance?.ReleaseMutex(); } catch (ApplicationException) { }
            base.OnExit(e);
        }
    }
}

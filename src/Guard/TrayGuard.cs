using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Reusual.Core;
using Forms = System.Windows.Forms;

namespace Reusual.Guard
{
    /// <summary>
    /// 托盘守护：定时采集蓝牙、打印服务、打印任务和电量，交给 GuardEngine 判断，发现问题就在右下角询问是否修复。
    /// 只读检查，绝不自动修改系统。
    /// </summary>
    public sealed class TrayGuard : IDisposable
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunName = "OneClickRepair";
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(20);

        public static TrayGuard Current { get; private set; }

        private readonly GuardEngine _engine = new GuardEngine();
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = Interval };
        private readonly Forms.NotifyIcon _icon;
        private readonly Forms.ToolStripMenuItem _pauseItem;
        private readonly Action _openMain;
        private AlertWindow _alert;
        private DateTime _pausedUntil = DateTime.MinValue;
        private DateTime _lastWmiRadio = DateTime.MinValue;
        private RadioState _wmiRadio = RadioState.Unknown;
        private string _wmiDetail;
        private int _round;
        private bool _sampling, _wasBusy;

        // ================================================================ 开关
        public static bool Enabled
        {
            get => Settings.GetBool("Guard", false);
            set => Settings.SetBool("Guard", value);
        }

        public static bool AutoStart
        {
            get
            {
                try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k?.GetValue(RunName) is string; }
                catch { return false; }
            }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue(RunName, $"\"{System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName}\" --tray");
                    else k.DeleteValue(RunName, false);
                }
            }
        }

        /// <summary>程序换了位置或文件名（例如升级到新版本）时，让开机自启指向当前这一份。</summary>
        public static void RefreshAutoStart()
        {
            try { if (AutoStart) AutoStart = true; }
            catch (Exception ex) { Log.Warn("守护", "更新开机自启路径失败：" + ex.Message); }
        }

        public static void Start(Action openMain)
        {
            if (Current == null) Current = new TrayGuard(openMain);
        }

        public static void Stop()
        {
            Current?.Dispose();
            Current = null;
        }

        private TrayGuard(Action openMain)
        {
            _openMain = openMain;
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("打开主界面", null, (s, e) => _openMain());
            menu.Items.Add("重启后台打印服务", null, (s, e) => RunFix("pr.spooler", "printers"));
            menu.Items.Add("修复蓝牙", null, (s, e) => RunFix("bt.repair", "bluetooth"));
            menu.Items.Add(new Forms.ToolStripSeparator());
            _pauseItem = new Forms.ToolStripMenuItem("暂停提醒 1 小时", null, (s, e) => TogglePause());
            menu.Items.Add(_pauseItem);
            menu.Items.Add("退出", null, (s, e) => ((App)Application.Current).ExitCompletely());

            _icon = new Forms.NotifyIcon { Text = AppPaths.AppName + " · 守护中", ContextMenuStrip = menu, Icon = LoadIcon(), Visible = true };
            _icon.DoubleClick += (s, e) => _openMain();
            _icon.BalloonTipClicked += (s, e) => _openMain();

            _timer.Tick += async (s, e) => await TickAsync();
            _timer.Start();
            SystemEvents.PowerModeChanged += OnPower;
            Log.Info("守护", "后台守护已开启，每 20 秒检查一次蓝牙与打印服务（只读）。");
        }

        private static System.Drawing.Icon LoadIcon()
        {
            using (var s = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico")).Stream)
                return new System.Drawing.Icon(s, Forms.SystemInformation.SmallIconSize);
        }

        public void NotifyStillRunning()
        {
            if (Settings.GetBool("GuardHintShown", false)) return;
            Settings.SetBool("GuardHintShown", true);
            _icon.ShowBalloonTip(6000, "还在后台守护", "窗口已关闭，守护仍在运行。双击托盘图标可以重新打开，右键可以退出。", Forms.ToolTipIcon.Info);
        }

        private void TogglePause()
        {
            bool paused = DateTime.Now < _pausedUntil;
            _pausedUntil = paused ? DateTime.MinValue : DateTime.Now.AddHours(1);
            UpdatePauseText();
        }

        private void UpdatePauseText()
        {
            bool paused = DateTime.Now < _pausedUntil;
            _pauseItem.Text = paused ? $"恢复提醒（已暂停到 {_pausedUntil:HH:mm}）" : "暂停提醒 1 小时";
            _icon.Text = AppPaths.AppName + (paused ? " · 提醒已暂停" : " · 守护中");
        }

        private void OnPower(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume) _timer.Dispatcher.BeginInvoke(new Action(() => { _engine.OnResume(DateTime.Now); _lastWmiRadio = DateTime.MinValue; }));
        }

        // ================================================================ 采样
        private async Task TickAsync()
        {
            if (_sampling) return;
            // 本工具正在修复时会主动停服务、重启适配器，不能当成故障
            if (AppState.Instance.IsBusy) { _wasBusy = true; return; }
            if (_wasBusy) { _wasBusy = false; _engine.ResetDebounce(); _lastWmiRadio = DateTime.MinValue; }
            if (_pausedUntil != DateTime.MinValue && DateTime.Now >= _pausedUntil) { _pausedUntil = DateTime.MinValue; UpdatePauseText(); }
            _sampling = true;
            try
            {
                int round = _round++;
                var sample = await Task.Run(() => Collect(round));
                if (AppState.Instance.IsBusy) { _wasBusy = true; return; }
                foreach (var a in _engine.Observe(sample))
                {
                    HistoryStore.FromGuard(a);
                    if (a.Recovered) { Log.Ok("守护", a.Title); if (_alert?.Alert.Code == a.Code) _alert.Close(); continue; }
                    Log.Warn("守护", a.Title + "：" + a.Detail);
                    if (a.Code == "bt.battery" && !Settings.GetBool("BatteryAlert", true)) continue;
                    if (DateTime.Now >= _pausedUntil) Show(a);
                }
            }
            catch (Exception ex) { Log.Warn("守护", "检查失败：" + ex.Message); }
            finally { _sampling = false; }
        }

        private GuardSample Collect(int round)
        {
            var s = new GuardSample { Now = DateTime.Now, Spooler = ReadSpooler(), Radio = ReadRadio(out var detail), RadioDetail = detail };
            if (round % 3 == 0 && s.Spooler == "Running")   // 每分钟看一次打印队列
            {
                try
                {
                    s.Jobs = PrinterService.GetJobs(null).Select(j => new GuardJob
                    { Printer = j.PrinterName, JobId = j.JobId, Document = j.Document, HasError = j.HasError, Paused = j.IsPaused, PagesPrinted = j.PagesPrinted }).ToList();
                }
                catch { }
            }
            if (round % 15 == 0)                            // 每 5 分钟看一次电量
                s.Batteries = BatteryService.Read().Select(b => new GuardBattery { Key = b.Address, Name = b.Name, Percent = b.Percent, Connected = b.Connected }).ToList();
            return s;
        }

        private static string ReadSpooler()
        {
            try
            {
                using (var sc = new ServiceController("Spooler"))
                    return sc.Status != ServiceControllerStatus.Running && BluetoothService.StartTypeOf(sc) == "Disabled" ? "Disabled" : sc.Status.ToString();
            }
            catch { return "Missing"; }
        }

        [StructLayout(LayoutKind.Sequential)] private struct FindRadioParams { public int Size; }
        [DllImport("bthprops.cpl", SetLastError = true)] private static extern IntPtr BluetoothFindFirstRadio(ref FindRadioParams p, out IntPtr radio);
        [DllImport("bthprops.cpl")] private static extern bool BluetoothFindRadioClose(IntPtr find);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

        /// <summary>
        /// 先用很轻量的蓝牙 API 判断适配器是否可用；不可用时才用 WMI 看设备状态，
        /// 以区分“用户自己关了蓝牙”（设备正常）和真正的故障。
        /// </summary>
        private RadioState ReadRadio(out string detail)
        {
            detail = null;
            try
            {
                var p = new FindRadioParams { Size = Marshal.SizeOf(typeof(FindRadioParams)) };
                var find = BluetoothFindFirstRadio(ref p, out var radio);
                if (find != IntPtr.Zero)
                {
                    CloseHandle(radio); BluetoothFindRadioClose(find);
                    _wmiRadio = RadioState.Unknown;
                    return RadioState.Ok;
                }
            }
            catch (DllNotFoundException) { return RadioState.Unknown; }
            catch (EntryPointNotFoundException) { return RadioState.Unknown; }

            // WMI 枚举较重：状态刚变化时连续确认，之后每 5 分钟一次
            if (_wmiRadio == RadioState.Unknown || _wmiRadio == RadioState.Fault && DateTime.Now - _lastWmiRadio > TimeSpan.FromMinutes(1) || DateTime.Now - _lastWmiRadio > TimeSpan.FromMinutes(5))
            {
                _lastWmiRadio = DateTime.Now;
                List<PnpDeviceInfo> radios;
                try { radios = BluetoothService.EnumerateAllPnp().Where(d => d.Present && BluetoothService.IsPhysicalRadio(d)).ToList(); }
                catch { return RadioState.Unknown; }
                var bad = radios.FirstOrDefault(r => !r.IsOk);
                _wmiRadio = radios.Count == 0 ? RadioState.None : radios.Any(r => r.ProblemCode == 22) || bad == null ? RadioState.Off : RadioState.Fault;
                _wmiDetail = _wmiRadio == RadioState.Fault ? bad.ProblemText : null;
            }
            detail = _wmiDetail;
            return _wmiRadio;
        }

        // ================================================================ 提醒
        internal void Show(GuardAlert a)
        {
            _alert?.Close();
            _alert = new AlertWindow(a);
            _alert.Accepted += x =>
            {
                if (x.FixAction == "bt.repair") RunFix("bt.repair", "bluetooth");
                else if (x.FixAction == "pr.spooler") RunFix("pr.spooler", "printers");
                else { Settings.Set("LastPrinter", x.Target ?? ""); _openMain(); AppState.Instance.Ui?.Navigate("printers"); }
            };
            _alert.Closed += (s, e) => { if (ReferenceEquals(s, _alert)) _alert = null; };
            _alert.Show();
        }

        private void RunFix(string action, string page)
        {
            var state = AppState.Instance;
            // 点“修复”就是确认：没有管理员权限时直接弹系统的 UAC，提权后自动执行这一项
            if (!state.IsAdmin) { state.RelaunchAsAdmin(page, action); return; }
            _openMain();
            state.Ui?.Navigate(page);
            _ = state.RunNamedAsync(action);
        }

        public void Dispose()
        {
            _timer.Stop();
            SystemEvents.PowerModeChanged -= OnPower;
            _alert?.Close();
            _icon.Visible = false;
            _icon.Dispose();
        }
    }
}

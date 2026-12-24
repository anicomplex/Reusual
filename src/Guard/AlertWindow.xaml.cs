using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Reusual.Core;

namespace Reusual.Guard
{
    /// <summary>
    /// 右下角提醒。不抢焦点；显示期间注册 Ctrl+Alt+R，蓝牙鼠标断开时只用键盘也能触发修复。
    /// </summary>
    public partial class AlertWindow : Window
    {
        private const int HotkeyId = 0x4F43, WmHotkey = 0x0312;
        private const uint ModAlt = 1, ModControl = 2, ModNoRepeat = 0x4000, VkR = 0x52;
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

        private readonly DispatcherTimer _timeout = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        private HwndSource _source;
        private bool _hotkey, _done;

        public GuardAlert Alert { get; }
        public event Action<GuardAlert> Accepted;

        public AlertWindow(GuardAlert alert)
        {
            InitializeComponent();
            Alert = alert;
            Badge.Tag = Icon1.Tag = alert.Kind;
            TitleText.Text = alert.Title;
            DetailText.Text = alert.Detail;
            if (alert.FixAction == null) Actions.Visibility = Visibility.Collapsed;
            else FixButton.Content = alert.FixLabel;
            _timeout.Tick += (s, e) => Close();
            _timeout.Start();
            SourceInitialized += (s, e) =>
            {
                if (alert.FixAction == null) return;
                _source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
                _source?.AddHook(Hook);
                _hotkey = RegisterHotKey(new WindowInteropHelper(this).Handle, HotkeyId, ModAlt | ModControl | ModNoRepeat, VkR);
                if (!_hotkey) HotkeyHint.Visibility = Visibility.Collapsed; // 被别的软件占用时不显示做不到的提示
            };
            Loaded += (s, e) =>
            {
                var area = SystemParameters.WorkArea;
                Left = area.Right - ActualWidth;
                Top = area.Bottom - ActualHeight;
                var tt = new TranslateTransform(60, 0);
                Card.RenderTransform = tt;
                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(60, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                Card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
            };
        }

        private IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == WmHotkey && w.ToInt32() == HotkeyId) { handled = true; Accept(); }
            return IntPtr.Zero;
        }

        private void Accept()
        {
            if (_done) return;
            _done = true;
            Close();
            Accepted?.Invoke(Alert);
        }

        private void Fix_Click(object sender, RoutedEventArgs e) => Accept();
        private void Ignore_Click(object sender, RoutedEventArgs e) => Close();

        protected override void OnClosed(EventArgs e)
        {
            _timeout.Stop();
            if (_hotkey) UnregisterHotKey(new WindowInteropHelper(this).Handle, HotkeyId);
            _source?.RemoveHook(Hook);
            base.OnClosed(e);
        }
    }
}

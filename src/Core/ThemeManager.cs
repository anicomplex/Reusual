using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Reusual.Core
{
    public sealed class AccentOption
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public Color Start { get; set; }
        public Color Mid { get; set; }
        public Color End { get; set; }
        public Brush Preview => new LinearGradientBrush(Start, End, 45);
    }

    /// <summary>主题（跟随系统/亮/暗）与强调色管理。</summary>
    public static class ThemeManager
    {
        public static event Action ThemeChanged;
        public static bool IsDark { get; private set; }
        public static string Mode { get; private set; } = "system";
        public static string Accent { get; private set; } = "indigo";

        private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

        public static readonly List<AccentOption> Accents = new List<AccentOption>
        {
            new AccentOption { Key = "indigo", Name = "靛蓝", Start = C("#6366F1"), Mid = C("#3B82F6"), End = C("#06B6D4") },
            new AccentOption { Key = "violet", Name = "星紫", Start = C("#8B5CF6"), Mid = C("#A855F7"), End = C("#EC4899") },
            new AccentOption { Key = "ocean",  Name = "海蓝", Start = C("#2563EB"), Mid = C("#0EA5E9"), End = C("#22D3EE") },
            new AccentOption { Key = "jade",   Name = "翠绿", Start = C("#059669"), Mid = C("#10B981"), End = C("#84CC16") },
            new AccentOption { Key = "amber",  Name = "琥珀", Start = C("#EA580C"), Mid = C("#F59E0B"), End = C("#FACC15") },
            new AccentOption { Key = "rose",   Name = "玫红", Start = C("#E11D48"), Mid = C("#F43F5E"), End = C("#FB923C") },
        };

        public static bool SystemPrefersDark()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    var v = key?.GetValue("AppsUseLightTheme");
                    if (v is int i) return i == 0;
                }
            }
            catch { }
            return false;
        }

        public static void Apply(string mode, string accent)
        {
            Mode = string.IsNullOrEmpty(mode) ? "system" : mode;
            Accent = Accents.Any(a => a.Key == accent) ? accent : "indigo";
            IsDark = Mode == "dark" || (Mode == "system" && SystemPrefersDark());

            var app = Application.Current;
            var dict = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Reusual;component/Themes/{(IsDark ? "Dark" : "Light")}.xaml") };
            var merged = app.Resources.MergedDictionaries;
            // 约定：第 0 个合并字典是调色板
            if (merged.Count > 0) merged[0] = dict; else merged.Add(dict);

            var a = Accents.First(x => x.Key == Accent);
            var res = app.Resources;
            res["AccentColor"] = a.Start;
            res["AccentBrush"] = Freeze(new SolidColorBrush(IsDark ? Lighten(a.Start, 0.12) : a.Start));
            res["AccentTextBrush"] = Freeze(new SolidColorBrush(IsDark ? Lighten(a.Start, 0.35) : Darken(a.Start, 0.08)));
            res["AccentSoftBrush"] = Freeze(new SolidColorBrush(Color.FromArgb((byte)(IsDark ? 0x30 : 0x1C), a.Start.R, a.Start.G, a.Start.B)));
            var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            grad.GradientStops.Add(new GradientStop(a.Start, 0));
            grad.GradientStops.Add(new GradientStop(a.Mid, 0.55));
            grad.GradientStops.Add(new GradientStop(a.End, 1));
            res["AccentGradientBrush"] = Freeze(grad);
            ThemeChanged?.Invoke();
        }

        private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

        private static Color Lighten(Color c, double amount)
            => Color.FromRgb((byte)(c.R + (255 - c.R) * amount), (byte)(c.G + (255 - c.G) * amount), (byte)(c.B + (255 - c.B) * amount));

        private static Color Darken(Color c, double amount)
            => Color.FromRgb((byte)(c.R * (1 - amount)), (byte)(c.G * (1 - amount)), (byte)(c.B * (1 - amount)));

        /// <summary>系统主题变化时（跟随系统模式）自动刷新。</summary>
        public static void WatchSystem()
        {
            SystemEvents.UserPreferenceChanged += (s, e) =>
            {
                if (e.Category != UserPreferenceCategory.General || Mode != "system") return;
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (SystemPrefersDark() != IsDark) Apply(Mode, Accent);
                }));
            };
        }
    }
}

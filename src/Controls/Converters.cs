using System;
using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Reusual.Controls
{
    /// <summary>bool → Visibility；参数 "invert" 取反。</summary>
    public sealed class BoolToVisibility : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool b = value is bool v && v;
            if (string.Equals(parameter as string, "invert", StringComparison.OrdinalIgnoreCase)) b = !b;
            return b ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => value is Visibility vis && vis == Visibility.Visible;
    }

    /// <summary>数量/集合/字符串/对象 → Visibility：非空可见；参数 "invert" 取反。</summary>
    public sealed class AnyToVisibility : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool any;
            switch (value)
            {
                case null: any = false; break;
                case int i: any = i > 0; break;
                case double d: any = d > 0; break;
                case string s: any = s.Length > 0; break;
                case ICollection c: any = c.Count > 0; break;
                default: any = true; break;
            }
            if (string.Equals(parameter as string, "invert", StringComparison.OrdinalIgnoreCase)) any = !any;
            return any ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    public sealed class InverseBool : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => !(value is bool b && b);
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => !(value is bool b && b);
    }
}

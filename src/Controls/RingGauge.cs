using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Reusual.Controls
{
    /// <summary>环形仪表（健康度），数值变化带缓动动画。</summary>
    public sealed class RingGauge : FrameworkElement
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            nameof(Value), typeof(double), typeof(RingGauge), new PropertyMetadata(0d, OnValueChanged));

        private static readonly DependencyProperty AnimatedValueProperty = DependencyProperty.Register(
            "AnimatedValue", typeof(double), typeof(RingGauge), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
            nameof(Thickness), typeof(double), typeof(RingGauge), new FrameworkPropertyMetadata(10d, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
            nameof(TrackBrush), typeof(Brush), typeof(RingGauge), new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)), FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ArcBrushProperty = DependencyProperty.Register(
            nameof(ArcBrush), typeof(Brush), typeof(RingGauge), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
        public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
        public Brush TrackBrush { get => (Brush)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }
        public Brush ArcBrush { get => (Brush)GetValue(ArcBrushProperty); set => SetValue(ArcBrushProperty, value); }

        private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var g = (RingGauge)d;
            var anim = new DoubleAnimation((double)e.NewValue, TimeSpan.FromMilliseconds(900))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            g.BeginAnimation(AnimatedValueProperty, anim);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double size = Math.Min(ActualWidth, ActualHeight);
            if (size <= 0) return;
            double t = Thickness;
            double r = (size - t) / 2;
            var center = new Point(ActualWidth / 2, ActualHeight / 2);

            var trackPen = new Pen(TrackBrush, t);
            dc.DrawEllipse(null, trackPen, center, r, r);

            double v = Math.Max(0, Math.Min(100, (double)GetValue(AnimatedValueProperty)));
            if (v <= 0.05) return;
            var arcPen = new Pen(ArcBrush, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (v >= 99.95)
            {
                dc.DrawEllipse(null, arcPen, center, r, r);
                return;
            }
            double angle = v / 100 * 360;
            double start = -90;
            double end = start + angle;
            Point P(double deg) => new Point(center.X + r * Math.Cos(deg * Math.PI / 180), center.Y + r * Math.Sin(deg * Math.PI / 180));
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(P(start), false, false);
                ctx.ArcTo(P(end), new Size(r, r), 0, angle > 180, SweepDirection.Clockwise, true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(null, arcPen, geo);
        }
    }

    /// <summary>旋转的加载指示器。</summary>
    public sealed class Spinner : FrameworkElement
    {
        public static readonly DependencyProperty BrushProperty = DependencyProperty.Register(
            nameof(Brush), typeof(Brush), typeof(Spinner), new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

        public Brush Brush { get => (Brush)GetValue(BrushProperty); set => SetValue(BrushProperty, value); }

        private readonly RotateTransform _rotate = new RotateTransform();

        public Spinner()
        {
            RenderTransform = _rotate;
            RenderTransformOrigin = new Point(0.5, 0.5);
            IsVisibleChanged += (s, e) => Toggle();
            Loaded += (s, e) => Toggle();
            Unloaded += (s, e) => _rotate.BeginAnimation(RotateTransform.AngleProperty, null);
        }

        private void Toggle()
        {
            if (IsVisible)
                _rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
            else
                _rotate.BeginAnimation(RotateTransform.AngleProperty, null);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double size = Math.Min(ActualWidth, ActualHeight);
            if (size <= 0) return;
            double t = Math.Max(2, size / 7);
            double r = (size - t) / 2;
            var c = new Point(ActualWidth / 2, ActualHeight / 2);
            var faint = Brush.CloneCurrentValue();
            faint.Opacity = 0.2;
            dc.DrawEllipse(null, new Pen(faint, t), c, r, r);
            var pen = new Pen(Brush, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(c.X, c.Y - r), false, false);
                ctx.ArcTo(new Point(c.X + r, c.Y), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
        }
    }
}

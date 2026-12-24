using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Reusual.Core;

namespace Reusual.Controls
{
    /// <summary>
    /// 泳道时间图：每类事件一行，横轴是时间，用来一眼看出“故障是不是总跟在某件事后面”。
    /// 故障与更新画圆点，唤醒 / 开机次数多，画细刻度；位置相近的圆点合并并标出数量。
    /// </summary>
    public sealed class TimelineChart : FrameworkElement
    {
        private const double LabelWidth = 96, LaneHeight = 34, AxisHeight = 26, RightPad = 14, Radius = 5;

        private sealed class Lane { public string Name; public Func<TimelineEvent, bool> Match; public Func<TimelineChart, Brush> Brush; public bool Tick; }
        private sealed class Mark { public Point Center; public double R; public List<TimelineEvent> Events; }

        private static readonly Lane[] Lanes =
        {
            new Lane { Name = "蓝牙故障", Match = e => e.Type == EventType.Fault && e.Module == "蓝牙", Brush = c => c.FaultBrush },
            new Lane { Name = "打印故障", Match = e => e.Type == EventType.Fault && e.Module != "蓝牙", Brush = c => c.FaultBrush },
            new Lane { Name = "修复", Match = e => e.Type == EventType.Repair, Brush = c => c.RepairBrush },
            new Lane { Name = "唤醒 / 开机", Match = e => e.Type == EventType.Wake || e.Type == EventType.Boot, Brush = c => c.NeutralBrush, Tick = true },
            new Lane { Name = "系统更新", Match = e => e.Type == EventType.Update, Brush = c => c.UpdateBrush },
        };

        private static DependencyProperty Reg(string name) => DependencyProperty.Register(name, typeof(Brush), typeof(TimelineChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty FaultBrushProperty = Reg(nameof(FaultBrush)), RepairBrushProperty = Reg(nameof(RepairBrush)), NeutralBrushProperty = Reg(nameof(NeutralBrush)),
            UpdateBrushProperty = Reg(nameof(UpdateBrush)), GridBrushProperty = Reg(nameof(GridBrush)), TextBrushProperty = Reg(nameof(TextBrush)), SurfaceBrushProperty = Reg(nameof(SurfaceBrush));
        public Brush FaultBrush { get => (Brush)GetValue(FaultBrushProperty); set => SetValue(FaultBrushProperty, value); }
        public Brush RepairBrush { get => (Brush)GetValue(RepairBrushProperty); set => SetValue(RepairBrushProperty, value); }
        public Brush NeutralBrush { get => (Brush)GetValue(NeutralBrushProperty); set => SetValue(NeutralBrushProperty, value); }
        public Brush UpdateBrush { get => (Brush)GetValue(UpdateBrushProperty); set => SetValue(UpdateBrushProperty, value); }
        public Brush GridBrush { get => (Brush)GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }
        public Brush TextBrush { get => (Brush)GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }
        public Brush SurfaceBrush { get => (Brush)GetValue(SurfaceBrushProperty); set => SetValue(SurfaceBrushProperty, value); }

        private List<TimelineEvent> _events = new List<TimelineEvent>();
        private DateTime _from = DateTime.Now.AddDays(-30), _to = DateTime.Now;
        private readonly List<Mark> _marks = new List<Mark>();
        private readonly ToolTip _tip = new ToolTip { Placement = System.Windows.Controls.Primitives.PlacementMode.Relative };
        private Mark _hover;

        public void SetData(IEnumerable<TimelineEvent> events, int days, DateTime now)
        {
            _events = events.ToList(); _to = now; _from = now.AddDays(-days);
            _hover = null; _tip.IsOpen = false;
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size a) => new Size(double.IsInfinity(a.Width) ? 600 : a.Width, Lanes.Length * LaneHeight + AxisHeight);

        protected override void OnRender(DrawingContext dc)
        {
            _marks.Clear();
            double w = ActualWidth - LabelWidth - RightPad, bottom = Lanes.Length * LaneHeight;
            if (w < 60) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // 让空白处也能响应鼠标
            var grid = new Pen(GridBrush, 1);
            double X(DateTime t) => LabelWidth + (t - _from).TotalMinutes / (_to - _from).TotalMinutes * w;

            // 日期刻度：保证相邻标签至少隔 64 像素
            double days = (_to - _from).TotalDays;
            int step = new[] { 1, 2, 5, 7, 10, 14, 30 }.First(s => s >= 30 || w / days * s >= 64);
            for (var d = _to.Date; d >= _from; d = d.AddDays(-step))
            {
                double x = Math.Round(X(d)) + 0.5;
                dc.DrawLine(grid, new Point(x, 0), new Point(x, bottom));
                var t = Text(d == _to.Date ? "今天" : d.ToString("M/d"), 11);
                dc.DrawText(t, new Point(Math.Min(x - t.Width / 2, ActualWidth - t.Width), bottom + 7));
            }

            for (int i = 0; i < Lanes.Length; i++)
            {
                var lane = Lanes[i];
                double y = i * LaneHeight + LaneHeight / 2;
                var label = Text(lane.Name, 12);
                dc.DrawText(label, new Point(0, y - label.Height / 2));
                dc.DrawLine(grid, new Point(LabelWidth, Math.Round(y) + 0.5), new Point(LabelWidth + w, Math.Round(y) + 0.5));
                var items = _events.Where(e => e.Time >= _from && e.Time <= _to && lane.Match(e)).OrderBy(e => e.Time).ToList();
                if (lane.Tick) DrawTicks(dc, lane, items, y, X); else DrawDots(dc, lane, items, y, X);
            }
            if (_hover != null) dc.DrawEllipse(null, new Pen(TextBrush, 1.5), _hover.Center, _hover.R + 3, _hover.R + 3);
        }

        private void DrawTicks(DrawingContext dc, Lane lane, List<TimelineEvent> items, double y, Func<DateTime, double> x)
        {
            var brush = lane.Brush(this);
            foreach (var g in items.GroupBy(e => Math.Round(x(e.Time) / 3) * 3))
            {
                dc.DrawRoundedRectangle(brush, null, new Rect(g.Key - 1, y - 6, 2, 12), 1, 1);
                _marks.Add(new Mark { Center = new Point(g.Key, y), R = 4, Events = g.ToList() });
            }
        }

        private void DrawDots(DrawingContext dc, Lane lane, List<TimelineEvent> items, double y, Func<DateTime, double> x)
        {
            var brush = lane.Brush(this);
            var ring = new Pen(SurfaceBrush, 2);
            var group = new List<TimelineEvent>();
            void Flush()
            {
                if (group.Count == 0) return;
                double cx = group.Average(e => x(e.Time)), r = group.Count == 1 ? Radius : 8.5;
                dc.DrawEllipse(brush, ring, new Point(cx, y), r + 1, r + 1);
                if (group.Count > 1)
                {
                    var n = Text(group.Count > 99 ? "99" : group.Count.ToString(), 10.5, SurfaceBrush, FontWeights.Bold);
                    dc.DrawText(n, new Point(cx - n.Width / 2, y - n.Height / 2));
                }
                _marks.Add(new Mark { Center = new Point(cx, y), R = r, Events = group.ToList() });
                group.Clear();
            }
            foreach (var e in items)
            {
                if (group.Count > 0 && x(e.Time) - x(group[0].Time) > 16) Flush();
                group.Add(e);
            }
            Flush();
        }

        private FormattedText Text(string s, double size, Brush brush = null, FontWeight? weight = null)
            => new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface((FontFamily)TryFindResource("UiFont") ?? new FontFamily("Segoe UI"), FontStyles.Normal, weight ?? FontWeights.Normal, FontStretches.Normal),
                size, brush ?? TextBrush ?? Brushes.Gray, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        // 命中范围比图形大：取 14 像素内最近的标记
        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            var hit = _marks.Select(m => (m, d: (m.Center - p).Length)).Where(t => t.d <= Math.Max(14, t.m.R + 4)).OrderBy(t => t.d).Select(t => t.m).FirstOrDefault();
            if (hit == _hover) return;
            _hover = hit;
            _tip.IsOpen = false;
            if (hit != null)
            {
                _tip.Content = string.Join("\n", hit.Events.OrderByDescending(x => x.Time).Take(6).Select(x => $"{x.TimeText}  {x.Title}")) + (hit.Events.Count > 6 ? $"\n……共 {hit.Events.Count} 条" : "");
                _tip.PlacementTarget = this;
                _tip.HorizontalOffset = hit.Center.X + 12;
                _tip.VerticalOffset = hit.Center.Y + 14;
                _tip.IsOpen = true;
            }
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            if (_hover == null) return;
            _hover = null; _tip.IsOpen = false; InvalidateVisual();
        }
    }
}

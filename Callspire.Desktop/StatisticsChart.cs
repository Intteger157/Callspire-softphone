#if WINDOWS
using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Softphone
{
    public sealed class StatisticsChart : FrameworkElement
    {
        public static readonly DependencyProperty LabelBrushProperty = RegisterBrush(nameof(LabelBrush));
        public static readonly DependencyProperty GridBrushProperty = RegisterBrush(nameof(GridBrush));
        public static readonly DependencyProperty SeriesBrushProperty = RegisterBrush(nameof(SeriesBrush));

        public Brush LabelBrush { get => (Brush)GetValue(LabelBrushProperty); set => SetValue(LabelBrushProperty, value); }
        public Brush GridBrush { get => (Brush)GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }
        public Brush SeriesBrush { get => (Brush)GetValue(SeriesBrushProperty); set => SetValue(SeriesBrushProperty, value); }

        private record Bar(string Label, string Description, int Total, int Answered = 0);
        private Bar[] _bars = Array.Empty<Bar>();
        private bool _stacked;
        private int _hovered = -1;
        private Rect _plot;
        private static readonly Typeface ChartTypeface = new("Segoe UI");

        public StatisticsChart() => ToolTipService.SetInitialShowDelay(this, 220);

        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

        private static DependencyProperty RegisterBrush(string name) =>
            DependencyProperty.Register(name, typeof(Brush), typeof(StatisticsChart),
                new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

        internal string SetTimeline(CallStatisticsReport report)
        {
            int count = report.DailyBuckets.Count;
            int daysPerBar = count > 180 ? 14 : count > 45 ? 7 : 1;
            var bars = report.DailyBuckets.Chunk(daysPerBar).Select(days =>
            {
                string first = days[0].Date.ToString("MMM d", CultureInfo.InvariantCulture);
                string last = days[^1].Date.ToString("MMM d", CultureInfo.InvariantCulture);
                int total = days.Sum(day => day.Total);
                int answered = days.Sum(day => day.Answered);
                string dates = days.Length > 1 ? $"{first} – {last}" : first;
                return new Bar(first, $"{dates}  •  {total:N0} calls  •  {answered:N0} answered", total, answered);
            });
            SetBars(bars.ToArray(), stacked: true, "Call activity over time");
            return daysPerBar == 1 ? "By day" : daysPerBar == 7 ? "By 7-day interval" : "By 14-day interval";
        }

        internal void SetHours(CallStatisticsReport report)
        {
            SetBars(report.HourlyBuckets.Select(hour => new Bar(hour.Label,
                $"{hour.Hour:00}:00–{hour.Hour:00}:59  •  {hour.Total:N0} calls", hour.Total)).ToArray(),
                stacked: false, "Call activity by hour");
        }

        private void SetBars(Bar[] bars, bool stacked, string name)
        {
            _bars = bars;
            _stacked = stacked;
            _hovered = -1;
            ToolTip = null;
            AutomationProperties.SetName(this, $"{name}, {bars.Sum(bar => bar.Total):N0} calls");
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            int max = _bars.Select(bar => bar.Total).DefaultIfEmpty().Max();
            if (max == 0 || ActualWidth < 96 || ActualHeight < 42)
            {
                _plot = Rect.Empty;
                var empty = Format("No calls for these filters", 12);
                dc.DrawText(empty, new Point(Math.Max(0, (ActualWidth - empty.Width) / 2), Math.Max(0, (ActualHeight - empty.Height) / 2)));
                return;
            }

            double magnitude = Math.Pow(10, Math.Floor(Math.Log10(Math.Ceiling(max / 3.0))));
            double step = Math.Ceiling(max / (3 * magnitude)) * magnitude;
            double scaleMax = step * 3;
            double left = Math.Max(22, Format(scaleMax.ToString("N0"), 10).Width + 10);
            _plot = new Rect(left, 9, Math.Max(1, ActualWidth - left - 2), ActualHeight - 33);
            var lines = new Pen(GridBrush, 1);
            double bottom = _plot.Bottom;
            for (int tick = 0; tick <= 3; tick++)
            {
                double y = bottom - tick * _plot.Height / 3;
                dc.DrawLine(lines, new Point(_plot.Left, y), new Point(_plot.Right, y));
                var label = Format((step * tick).ToString("N0"), 10);
                dc.DrawText(label, new Point(_plot.Left - label.Width - 7, y - label.Height / 2));
            }

            double slot = _plot.Width / _bars.Length;
            double width = Math.Clamp(slot * 0.65, 1, 38);
            int labelStep = _stacked ? Math.Max(1, (int)Math.Ceiling(54 / slot)) : 3;
            for (int i = 0; i < _bars.Length; i++)
            {
                var bar = _bars[i];
                double center = _plot.Left + (i + 0.5) * slot;
                double x = center - width / 2;
                if (i == _hovered)
                {
                    dc.PushOpacity(0.10);
                    dc.DrawRectangle(SeriesBrush, null, new Rect(center - slot / 2, _plot.Top, slot, _plot.Height));
                    dc.Pop();
                }

                if (bar.Total > 0)
                {
                    double height = Math.Max(1, _plot.Height * bar.Total / scaleMax);
                    var bounds = new Rect(x, bottom - height, width, height);
                    double radius = Math.Min(3, width / 3);
                    if (_stacked)
                        dc.PushOpacity(0.42);
                    dc.DrawRoundedRectangle(_stacked ? LabelBrush : SeriesBrush, null, bounds, radius, radius);
                    if (_stacked)
                    {
                        dc.Pop();
                        if (bar.Answered > 0)
                        {
                            double answeredHeight = height * bar.Answered / bar.Total;
                            dc.DrawRoundedRectangle(SeriesBrush, null,
                                new Rect(x, bottom - answeredHeight, width, answeredHeight), radius, radius);
                        }
                    }
                }

                if (i % labelStep == 0)
                {
                    var label = Format(bar.Label, 10);
                    dc.DrawText(label, new Point(Math.Clamp(center - label.Width / 2, 0, Math.Max(0, ActualWidth - label.Width)), bottom + 7));
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var point = e.GetPosition(this);
            int index = _plot.Contains(point)
                ? Math.Min(_bars.Length - 1, (int)((point.X - _plot.Left) / _plot.Width * _bars.Length)) : -1;
            if (_hovered == index) return;
            _hovered = index;
            ToolTip = index >= 0 ? _bars[index].Description : null;
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            _hovered = -1;
            ToolTip = null;
            InvalidateVisual();
        }

        private FormattedText Format(string value, double size) => new(value, CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, ChartTypeface, size, LabelBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }
}
#endif

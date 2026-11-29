using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using NodePilot.Core;

namespace NodePilot.App;

internal sealed class MetricPlot : FrameworkElement
{
    private static readonly Brush TextBrush = FrozenBrush(Color.FromRgb(174, 191, 204));
    private static readonly Pen GridPen = FrozenPen(Color.FromRgb(58, 73, 85), 1);
    private static readonly Pen LinePen = FrozenPen(Color.FromRgb(131, 220, 189), 1.8);
    private static readonly Brush DotBrush = LinePen.Brush;
    private MetricPoint[] points = [];
    private DateTimeOffset end;
    private MetricsPeriod period;
    private MetricKind metric;
    private string placeholder = "";

    public void Update(MetricPoint[] series, DateTimeOffset until, MetricsPeriod window, MetricKind kind, string emptyMessage)
    {
        points = series;
        end = until;
        period = window;
        metric = kind;
        placeholder = emptyMessage;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        if (ActualWidth < 120 || ActualHeight < 55) return;
        var valid = points.Where(point => point.Value.HasValue).ToArray();
        if (valid.Length == 0)
        {
            var message = Label(placeholder);
            drawing.DrawText(message, new Point(Math.Max(0, (ActualWidth - message.Width) / 2),
                (ActualHeight - message.Height) / 2));
            return;
        }

        var peak = valid.Max(point => point.Value!.Value);
        var maximum = IsRate(metric) ? Math.Max(1024, peak * 1.12) : Math.Max(1, peak);
        var high = Label(Format(metric, maximum));
        var low = Label(Format(metric, 0));
        var left = Math.Max(high.Width, low.Width) + 8;
        var top = 7d;
        var bottom = ActualHeight - 17;
        var width = ActualWidth - left - 2;
        drawing.DrawText(high, new Point(0, top - 5));
        drawing.DrawText(low, new Point(0, bottom - 6));
        for (var line = 0; line < 3; line++)
        {
            var y = top + (bottom - top) * line / 2;
            drawing.DrawLine(GridPen, new Point(left, y), new Point(left + width, y));
        }
        var duration = Metrics.Duration(period);
        var start = end - duration;
        DrawTime(drawing, start, left, alignRight: false);
        DrawTime(drawing, end, left + width, alignRight: true);

        var intervals = points.Zip(points.Skip(1), (a, b) => (b.Time - a.Time).TotalSeconds)
            .Where(seconds => seconds > 0).Order().ToArray();
        var maxGap = intervals.Length == 0 ? 0 : intervals[intervals.Length / 2] * 1.6;
        Point? previous = null;
        DateTimeOffset previousTime = default;
        drawing.PushClip(new RectangleGeometry(new Rect(left - 2, top - 2, width + 4, bottom - top + 4)));
        foreach (var sample in points)
        {
            if (sample.Value is not { } value) { previous = null; continue; }
            var x = left + width * (sample.Time - start).TotalSeconds / duration.TotalSeconds;
            var point = new Point(x, bottom - (bottom - top) * value / maximum);
            if (previous is { } from && (sample.Time - previousTime).TotalSeconds <= maxGap)
                drawing.DrawLine(LinePen, from, point);
            else
                drawing.DrawEllipse(DotBrush, null, point, 1.6, 1.6);
            previousTime = sample.Time;
            previous = point;
        }
        if (previous is { } last) drawing.DrawEllipse(DotBrush, null, last, 2.5, 2.5);
        drawing.Pop();
    }

    private void DrawTime(DrawingContext drawing, DateTimeOffset value, double x, bool alignRight)
    {
        var date = value.LocalDateTime;
        var label = Label(date.ToString(period == MetricsPeriod.Hour ? "HH:mm" : "dd/MM HH:mm", CultureInfo.CurrentCulture));
        drawing.DrawText(label, new Point(alignRight ? x - label.Width : x, ActualHeight - 15));
    }

    private FormattedText Label(string text) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface("Segoe UI"), 10, TextBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    internal static string Format(MetricKind kind, double? value) => value switch
    {
        null => "—",
        var number when !IsRate(kind) => number.Value.ToString("P0"),
        >= 1_048_576 => $"{value.Value / 1_048_576:N1} Mio/s",
        >= 1024 => $"{value.Value / 1024:N0} Kio/s",
        _ => $"{value.Value:N0} o/s"
    };

    private static bool IsRate(MetricKind kind) => kind is MetricKind.Network or MetricKind.DiskThroughput;

    private static Brush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Color color, double width)
    {
        var pen = new Pen(FrozenBrush(color), width);
        pen.Freeze();
        return pen;
    }
}

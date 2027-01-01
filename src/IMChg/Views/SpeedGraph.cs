using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace IMChg.Views;

/// <summary>速度の移り変わりを、面のグラフで表示する</summary>
public sealed class SpeedGraph : Control
{
    private static readonly IBrush Fill = new SolidColorBrush(Color.Parse("#4CA0E0"), 0.35).ToImmutable();
    private static readonly IPen Line = new Pen(new SolidColorBrush(Color.Parse("#4CA0E0")), 1.5).ToImmutable();
    private const int MaxPoints = 120;

    private readonly Queue<double> _values = new();

    public void Add(double value)
    {
        _values.Enqueue(value);
        if (_values.Count > MaxPoints)
            _values.Dequeue();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var (width, height) = (Bounds.Width, Bounds.Height);
        if (_values.Count < 2 || width < 2 || height < 4)
            return;

        var max = Math.Max(_values.Max(), 0.001);
        var points = _values.Select((value, i) => new Point(width * i / (_values.Count - 1), height - 2 - (height - 4) * value / max)).ToArray();
        context.DrawGeometry(Fill, null, CreateGeometry([new(0, height), .. points, new(width, height)], true));
        context.DrawGeometry(null, Line, CreateGeometry(points, false));
    }

    private static StreamGeometry CreateGeometry(Point[] points, bool fill)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        context.BeginFigure(points[0], fill);
        foreach (var point in points.AsSpan(1))
            context.LineTo(point);
        context.EndFigure(fill);
        return geometry;
    }
}

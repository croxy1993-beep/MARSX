using System.Windows;
using System.Windows.Media;

namespace MarsX;

// Küçük canlı grafik: son N değeri çizgi + gölgeli alan olarak gösterir (en yeni sağda)
public class Sparkline : FrameworkElement
{
    private readonly List<double> _v = new();

    public int Capacity { get; set; } = 60;
    public double Max { get; set; } = 100;   // 0 verilirse otomatik ölçeklenir

    private static readonly Pen LinePen;
    private static readonly Brush FillBrush;
    private static readonly Brush BgBrush;

    static Sparkline()
    {
        var line = new LinearGradientBrush(Color.FromRgb(200, 16, 46), Color.FromRgb(255, 90, 100), 0);
        line.Freeze();
        LinePen = new Pen(line, 1.8) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        LinePen.Freeze();

        var fill = new LinearGradientBrush(Color.FromArgb(90, 255, 45, 58), Color.FromArgb(0, 255, 45, 58), 90);
        fill.Freeze();
        FillBrush = fill;

        var bg = new SolidColorBrush(Color.FromArgb(70, 26, 10, 14));
        bg.Freeze();
        BgBrush = bg;
    }

    public Sparkline() { IsHitTestVisible = false; }

    public void Push(double value)
    {
        _v.Add(value);
        while (_v.Count > Capacity) _v.RemoveAt(0);
        InvalidateVisual();
    }

    public void Clear() { _v.Clear(); InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 4 || h < 4) return;
        dc.DrawRoundedRectangle(BgBrush, null, new Rect(0, 0, w, h), 5, 5);
        if (_v.Count < 2) return;

        double max = Max > 0 ? Max : Math.Max(1, _v.Max() * 1.15);
        double step = w / Math.Max(1, Capacity - 1);

        var pts = new List<Point>(_v.Count);
        for (int i = 0; i < _v.Count; i++)
        {
            double x = w - (_v.Count - 1 - i) * step;
            double y = h - 2 - Math.Min(_v[i], max) / max * (h - 4);
            pts.Add(new Point(x, y));
        }

        // dolgu
        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(new Point(pts[0].X, h), true, true);
            ctx.LineTo(pts[0], false, false);
            for (int i = 1; i < pts.Count; i++) ctx.LineTo(pts[i], false, false);
            ctx.LineTo(new Point(pts[^1].X, h), false, false);
        }
        area.Freeze();
        dc.DrawGeometry(FillBrush, null, area);

        // çizgi
        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(pts[0], false, false);
            for (int i = 1; i < pts.Count; i++) ctx.LineTo(pts[i], true, true);
        }
        line.Freeze();
        dc.DrawGeometry(null, LinePen, line);
    }
}

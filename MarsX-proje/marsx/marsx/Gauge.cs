using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace MarsX;

// 270 derecelik yay gösterge. Value (0-100) animasyonla değiştirilebilir.
public class Gauge : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(Gauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    private static readonly Pen TrackPen;
    private static readonly Pen ValuePen;

    static Gauge()
    {
        var track = new SolidColorBrush(Color.FromArgb(70, 255, 45, 58)); track.Freeze();
        TrackPen = new Pen(track, 11) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        TrackPen.Freeze();

        var grad = new LinearGradientBrush(Color.FromRgb(255, 90, 100), Color.FromRgb(200, 16, 46), 45);
        grad.Freeze();
        ValuePen = new Pen(grad, 11) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        ValuePen.Freeze();
    }

    public Gauge()
    {
        IsHitTestVisible = false;
        Effect = new DropShadowEffect { Color = Color.FromRgb(255, 30, 50), BlurRadius = 16, ShadowDepth = 0, Opacity = 0.6 };
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        double r = Math.Min(w, h) / 2 - 12;
        if (r <= 0) return;
        var c = new Point(w / 2, h / 2);

        dc.DrawGeometry(null, TrackPen, Arc(c, r, 270));
        double sweep = 270 * Math.Max(0, Math.Min(100, Value)) / 100.0;
        if (sweep > 0.5) dc.DrawGeometry(null, ValuePen, Arc(c, r, sweep));
    }

    // 135° (sol alt) başlangıçlı, saat yönünde yay
    private static Geometry Arc(Point c, double r, double sweep)
    {
        double a0 = 135 * Math.PI / 180, a1 = (135 + sweep) * Math.PI / 180;
        var p0 = new Point(c.X + r * Math.Cos(a0), c.Y + r * Math.Sin(a0));
        var p1 = new Point(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(p0, false, false);
            ctx.ArcTo(p1, new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }
}

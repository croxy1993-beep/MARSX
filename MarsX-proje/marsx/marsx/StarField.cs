using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace MarsX;

// Hafif yıldız alanı: tek element, tek OnRender, her karede 60 FPS'e göre güncellenir
public class StarField : FrameworkElement
{
    private struct Star { public double X, Y, Speed, Size; public int Idx; }

    private readonly Star[] _stars = new Star[130];
    private readonly Brush[] _brushes = new Brush[8];
    private readonly Random _rnd = new Random(7);
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private double _last;
    private bool _init;

    public StarField()
    {
        IsHitTestVisible = false;
        for (int i = 0; i < _brushes.Length; i++)
        {
            var b = new SolidColorBrush(Color.FromArgb((byte)(70 + i * 22), 255, (byte)(130 + i * 8), (byte)(120 + i * 8)));
            b.Freeze();
            _brushes[i] = b;
        }
        Loaded += (s, e) => CompositionTarget.Rendering += OnRendering;
        Unloaded += (s, e) => CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object sender, EventArgs e)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 1 || h < 1) return;

        double now = _sw.Elapsed.TotalSeconds;
        double dt = Math.Min(now - _last, 0.05);
        _last = now;

        if (!_init)
        {
            for (int i = 0; i < _stars.Length; i++) Respawn(i, w, h, true);
            _init = true;
        }

        for (int i = 0; i < _stars.Length; i++)
        {
            _stars[i].X -= _stars[i].Speed * dt;
            if (_stars[i].X < -4) Respawn(i, w, h, false);
        }
        InvalidateVisual();
    }

    private void Respawn(int i, double w, double h, bool anywhere)
    {
        int idx = _rnd.Next(_brushes.Length);
        _stars[i].X = anywhere ? _rnd.NextDouble() * w : w + 4;
        _stars[i].Y = _rnd.NextDouble() * h;
        _stars[i].Idx = idx;
        _stars[i].Size = 0.6 + idx * 0.18;
        _stars[i].Speed = 12 + idx * 16; // parlak yıldız = yakın = hızlı (paralaks)
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!_init) return;
        for (int i = 0; i < _stars.Length; i++)
        {
            var s = _stars[i];
            dc.DrawEllipse(_brushes[s.Idx], null, new Point(s.X, s.Y), s.Size, s.Size);
        }
    }
}

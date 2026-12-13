using System.Diagnostics;
using System.Globalization;

namespace MarsX;

// PresentMon'u arka planda çalıştırıp canlı FPS ve %1 low hesaplar (overlay için)
public sealed class LiveFps
{
    private Process _p;
    private readonly List<double> _ft = new();
    private readonly object _lock = new();
    private int _col = -1;
    private List<double> _rec;
    private double _ema;                        // kare süresinin yavaş ortalaması
    private readonly List<DateTime> _spikes = new();   // belirli bir süre boyunca kare sürelerini toplar

    public bool Running
    {
        get { try { return _p != null && !_p.HasExited; } catch { return false; } }
    }

    public bool Start(string processName)
    {
        Stop();
        try
        {
            var psi = new ProcessStartInfo(Perf.ToolPath,
                $"--process_name {processName}.exe --output_stdout --no_console_stats --stop_existing_session --session_name MarsXLive")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            _p = Process.Start(psi);
            if (_p == null) return false;
            _p.OutputDataReceived += OnLine;
            _p.ErrorDataReceived += (s, e) => { };
            _p.BeginOutputReadLine();
            _p.BeginErrorReadLine();
            return true;
        }
        catch { _p = null; return false; }
    }

    public void Stop()
    {
        try { if (_p != null && !_p.HasExited) _p.Kill(); } catch { }
        try { _p?.Dispose(); } catch { }
        _p = null;
        lock (_lock) { _ft.Clear(); _col = -1; _ema = 0; _spikes.Clear(); }
    }

    private void OnLine(object sender, DataReceivedEventArgs e)
    {
        string line = e.Data;
        if (string.IsNullOrEmpty(line)) return;
        var c = line.Split(',');

        if (_col < 0) // başlık satırı: kare süresi sütununu bul
        {
            _col = Array.FindIndex(c, h =>
                h.Equals("MsBetweenPresents", StringComparison.OrdinalIgnoreCase) ||
                h.Equals("FrameTime", StringComparison.OrdinalIgnoreCase));
            return;
        }
        if (c.Length <= _col) return;
        if (double.TryParse(c[_col], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0 && v < 1000)
        {
            lock (_lock)
            {
                _rec?.Add(v);
                // Takılma: kare süresi ortalamanın 3 katından uzun ve 25 ms'den büyük
                if (_ema > 0 && v > 3 * _ema && v > 25 && _spikes.Count < 500) _spikes.Add(DateTime.UtcNow);
                _ema = _ema == 0 ? v : _ema * 0.98 + v * 0.02;
                _ft.Add(v);
                if (_ft.Count > 6000) _ft.RemoveRange(0, 1000);
            }
        }
    }

    public List<DateTime> DrainSpikes()
    {
        lock (_lock)
        {
            var r = new List<DateTime>(_spikes);
            _spikes.Clear();
            return r;
        }
    }

    public void StartRecording() { lock (_lock) _rec = new List<double>(); }

    public PerfResult StopRecording()
    {
        List<double> r;
        lock (_lock) { r = _rec; _rec = null; }
        return Perf.FromFrameTimes(r);
    }

    // FPS: son 1 sn, %1 low: son 10 sn
    public (double fps, double low1) Snapshot()
    {
        lock (_lock)
        {
            if (_ft.Count < 10) return (0, 0);

            double sum = 0; int n = 0;
            for (int i = _ft.Count - 1; i >= 0 && sum < 1000; i--) { sum += _ft[i]; n++; }
            double fps = sum > 0 ? n * 1000.0 / sum : 0;

            double sum2 = 0;
            var win = new List<double>();
            for (int i = _ft.Count - 1; i >= 0 && sum2 < 10000; i--) { sum2 += _ft[i]; win.Add(_ft[i]); }
            win.Sort();
            int cut = (int)Math.Floor(win.Count * 0.99);
            double worst = win.Skip(cut).DefaultIfEmpty(win[^1]).Average();
            return (fps, worst > 0 ? 1000.0 / worst : 0);
        }
    }
}

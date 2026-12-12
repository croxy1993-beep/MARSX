using System.Diagnostics;
using System.Globalization;

namespace MarsX;

public sealed class GpuStats
{
    public double Temp = -1, Util = -1, Clock = -1, MaxClock = -1, Power = -1;
    public string Throttle = ""; // "", "Isı sınırı", "Güç sınırı"
}

// NVIDIA ekran kartı için sıcaklık, saat hızı, güç ve yavaşlama (throttle) sebebi.
// Ek sürücü gerekmez: nvidia-smi sürücüyle birlikte gelir.
public sealed class GpuMonitor
{
    private static string _exe;
    private string _reasonField;
    private DateTime _reasonStamp = DateTime.MinValue;
    private string _lastThrottle = "";
    private bool _missing;

    public GpuStats Read()
    {
        if (_missing) return null;
        string o = Query("temperature.gpu,utilization.gpu,clocks.gr,clocks.max.gr,power.draw");
        if (o == null) { if (_exe == null) _missing = true; return null; }

        var p = o.Trim().Split(',');
        if (p.Length < 5) return null;
        var s = new GpuStats { Temp = Num(p[0]), Util = Num(p[1]), Clock = Num(p[2]), MaxClock = Num(p[3]), Power = Num(p[4]) };

        if ((DateTime.UtcNow - _reasonStamp).TotalSeconds >= 6)
        {
            _reasonStamp = DateTime.UtcNow;
            _lastThrottle = ReadThrottle();
        }
        s.Throttle = _lastThrottle;
        return s;
    }

    private static double Num(string t) =>
        double.TryParse(t.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : -1;

    private string ReadThrottle()
    {
        // Yeni sürücülerde alan adı clocks_event_reasons olarak değişti
        string[] fields = _reasonField != null
            ? new[] { _reasonField }
            : new[] { "clocks_event_reasons.active", "clocks_throttle_reasons.active" };

        foreach (var f in fields)
        {
            string o = Query(f);
            if (o == null) continue;
            _reasonField = f;
            string t = o.Trim();
            try
            {
                if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                {
                    long m = Convert.ToInt64(t.Substring(2), 16);
                    if ((m & 0x60) != 0) return "Isı sınırı";   // yazılım / donanım ısı yavaşlatması
                    if ((m & 0x8C) != 0) return "Güç sınırı";   // güç sınırı, donanım yavaşlatma, güç freni
                }
            }
            catch { }
            return "";
        }
        return "";
    }

    private static string Query(string fields)
    {
        var candidates = new List<string>();
        if (_exe != null) candidates.Add(_exe);
        candidates.Add("nvidia-smi");
        candidates.Add(@"C:\Program Files\NVIDIA Corporation\NVSMI\nvidia-smi.exe");

        foreach (var exe in candidates)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, $"--query-gpu={fields} --format=csv,noheader,nounits")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var p = Process.Start(psi);
                if (p == null) continue;
                var err = p.StandardError.ReadToEndAsync();
                string o = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(3000)) { try { p.Kill(); } catch { } continue; }
                if (p.ExitCode == 0 && o.Trim().Length > 0) { _exe = exe; return o; }
            }
            catch { }
        }
        return null;
    }
}

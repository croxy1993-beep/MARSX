using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;

namespace MarsX;

public sealed class PerfResult
{
    public double AvgFps, Low1Fps;
    public int Frames;
    public override string ToString() => $"ort. {AvgFps:0} FPS · %1 low {Low1Fps:0} FPS ({Frames} kare)";
}

// Intel PresentMon (MIT lisanslı) ile gerçek kare süresi ölçümü
public static class Perf
{
    private const string Url =
        "https://github.com/GameTechDev/PresentMon/releases/download/v2.6.1/PresentMon-2.6.1-x64.exe";
    private static readonly string Tool = Path.Combine(Booster.DataDir, "tools", "PresentMon.exe");
    public static string ToolPath => Tool;

    public static async Task<bool> EnsureToolAsync()
    {
        try
        {
            if (File.Exists(Tool) && new FileInfo(Tool).Length > 500_000) return true;
            Directory.CreateDirectory(Path.GetDirectoryName(Tool));
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("MarsX");
            using var s = await http.GetStreamAsync(Url);
            using (var f = File.Create(Tool)) await s.CopyToAsync(f);
            return new FileInfo(Tool).Length > 500_000;
        }
        catch { return false; }
    }

    public static async Task<PerfResult> CaptureAsync(string processName, int seconds)
    {
        string csv = Path.Combine(Path.GetTempPath(), "marsx_pm.csv");
        try { if (File.Exists(csv)) File.Delete(csv); } catch { }

        // Önce hafif bayraklarla, olmazsa varsayılan bayraklarla dene
        foreach (var extra in new[] { " --no_track_gpu --no_track_input", "" })
        {
            try
            {
                string args = $"--process_name {processName}.exe --output_file \"{csv}\" --timed {seconds} " +
                              "--terminate_after_timed --no_console_stats --stop_existing_session --session_name MarsX" + extra;
                var psi = new ProcessStartInfo(Tool, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var p = Process.Start(psi);
                if (p == null) continue;
                _ = p.StandardOutput.ReadToEndAsync(); // tampon dolmasın
                _ = p.StandardError.ReadToEndAsync();
                bool exited = await Task.Run(() => p.WaitForExit((seconds + 20) * 1000));
                if (!exited) { try { p.Kill(); } catch { } }
            }
            catch { }
            if (File.Exists(csv) && new FileInfo(csv).Length > 100) break;
        }
        return Parse(csv);
    }

    private static PerfResult Parse(string csv)
    {
        try
        {
            if (!File.Exists(csv)) return null;
            var lines = File.ReadAllLines(csv);
            if (lines.Length < 3) return null;

            var head = lines[0].Split(',');
            int col = Array.FindIndex(head, h =>
                h.Equals("MsBetweenPresents", StringComparison.OrdinalIgnoreCase) ||
                h.Equals("FrameTime", StringComparison.OrdinalIgnoreCase));
            if (col < 0) return null;

            var ft = new List<double>();
            for (int i = 1; i < lines.Length; i++)
            {
                var c = lines[i].Split(',');
                if (c.Length <= col) continue;
                if (double.TryParse(c[col], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0 && v < 1000)
                    ft.Add(v);
            }
            return FromFrameTimes(ft);
        }
        catch { return null; }
    }

    // Kare sürelerinden (ms) ortalama FPS ve %1 low hesaplar
    public static PerfResult FromFrameTimes(List<double> frameTimes)
    {
        if (frameTimes == null || frameTimes.Count < 30) return null;
        var ft = new List<double>(frameTimes);
        ft.Sort(); // küçükten büyüğe
        double avg = ft.Average();
        int cut = (int)Math.Floor(ft.Count * 0.99);
        double worst = ft.Skip(cut).DefaultIfEmpty(ft[^1]).Average(); // en kötü %1'in ortalaması
        return new PerfResult { AvgFps = 1000.0 / avg, Low1Fps = 1000.0 / worst, Frames = ft.Count };
    }
}

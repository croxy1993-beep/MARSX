using System.Diagnostics;
using System.IO;
using System.Management;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MarsX;

// Oyun öncesi hazırlık kontrolü: oyunu bozacak şeyleri oyundan ÖNCE yakalar
public static class Readiness
{
    public static List<(bool ok, string text)> Run(GpuStats gpu)
    {
        var r = new List<(bool ok, string text)>();

        // 1) bekleyen yeniden başlatma
        try
        {
            using var a = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            using var b = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            if (a != null || b != null)
                r.Add((false, "Windows yeniden başlatma bekliyor. Oyundan önce bilgisayarı yeniden başlat; bekleyen güncelleme oyun sırasında CPU yiyebilir."));
            else r.Add((true, "Bekleyen yeniden başlatma yok"));
        }
        catch { }

        // 2) sistem diski doluluğu
        try
        {
            string root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            var d = new DriveInfo(root);
            double freeGb = d.AvailableFreeSpace / 1073741824.0;
            double pct = d.AvailableFreeSpace * 100.0 / d.TotalSize;
            if (pct < 15 || freeGb < 20) r.Add((false, $"Sistem diski dolu: {freeGb:0} GB boş (%{pct:0}). Windows ve oyun yavaşlar, yer aç."));
            else r.Add((true, $"Sistem diski: {freeGb:0} GB boş"));
        }
        catch { }

        // 3) Windows güncelleme kurulumu şu an çalışıyor mu
        try
        {
            string found = null;
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (found == null && (p.ProcessName.Equals("TiWorker", StringComparison.OrdinalIgnoreCase)
                                       || p.ProcessName.Equals("MoUsoCoreWorker", StringComparison.OrdinalIgnoreCase)))
                        found = p.ProcessName;
                }
                catch { }
                p.Dispose();
            }
            if (found != null) r.Add((false, "Windows güncellemesi arka planda çalışıyor (" + found + "). Bitmesini bekle ya da oyun modu servisi durdursun."));
            else r.Add((true, "Windows güncellemesi arka planda çalışmıyor"));
        }
        catch { }

        // 4) RAM doluluğu
        try
        {
            var (pct, used, total) = Sensors.RamInfo();
            if (pct >= 75) r.Add((false, $"RAM zaten %{pct:0} dolu ({used:0.0}/{total:0.0} GB). Gereksiz uygulamaları kapat."));
            else r.Add((true, $"RAM: %{pct:0} dolu"));
        }
        catch { }

        // 5) güç planı
        try
        {
            string plan = Sys.Run("powercfg", "/getactivescheme").ToLowerInvariant();
            if (plan.Contains("power saver") || plan.Contains("tasarruf"))
                r.Add((false, "Güç planı Tasarruf modunda. Oyun modu bunu otomatik yükseltir ama genel kullanımda Dengeli/Yüksek performans seç."));
            else r.Add((true, "Güç planı uygun"));
        }
        catch { }

        // 6) GPU boştaki sıcaklığı
        if (gpu != null && gpu.Temp >= 0)
        {
            if (gpu.Temp >= 75) r.Add((false, $"Ekran kartı şu an {gpu.Temp:0}°C. Oyundan önce bu kadar sıcaksa kasa havalandırmasını kontrol et."));
            else r.Add((true, $"Ekran kartı sıcaklığı: {gpu.Temp:0}°C"));
        }

        // 7) Wi-Fi sinyali ve bandı (kablolu bağlantıda bu satır çıkmaz)
        try
        {
            string o = Sys.Run("netsh", "wlan show interfaces");
            var sig = Regex.Match(o, @"(?im)^\s*(Signal|Sinyal)\s*:\s*(\d+)\s*%");
            var ch = Regex.Match(o, @"(?im)^\s*(Channel|Kanal)\s*:\s*(\d+)");
            if (sig.Success)
            {
                int s = int.Parse(sig.Groups[2].Value);
                bool band24 = ch.Success && int.Parse(ch.Groups[2].Value) <= 14;
                if (s < 70 || band24)
                    r.Add((false, $"Wi-Fi sinyali %{s}{(band24 ? ", 2,4 GHz bandında" : "")}. Online oyunda ping sıçraması yapar; kablo ya da 5 GHz kullan."));
                else r.Add((true, $"Wi-Fi sinyali %{s} (5 GHz)"));
            }
            else r.Add((true, "Kablolu bağlantı (Wi-Fi arayüzü yok ya da bağlı değil)"));
        }
        catch { }

        // 8) arka planda CPU yiyenler (2 sn ölçüm)
        try
        {
            var before = new Dictionary<int, (string name, TimeSpan cpu)>();
            foreach (var p in Process.GetProcesses())
            {
                try { before[p.Id] = (p.ProcessName, p.TotalProcessorTime); } catch { }
                p.Dispose();
            }
            Thread.Sleep(2000);
            double cores = Math.Max(1, Environment.ProcessorCount);
            var heavy = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (before.TryGetValue(p.Id, out var b) && b.name == p.ProcessName && !Booster.IsSafeName(b.name))
                    {
                        double pct = (p.TotalProcessorTime - b.cpu).TotalSeconds / (2.0 * cores) * 100.0;
                        if (pct >= 2 && b.name != "Idle" && b.name != "System")
                            heavy[b.name] = heavy.TryGetValue(b.name, out double cur) ? cur + pct : pct;
                    }
                }
                catch { }
                p.Dispose();
            }
            var top = heavy.Where(kv => kv.Value >= 4).OrderByDescending(kv => kv.Value).Take(3).ToList();
            if (top.Count > 0)
                r.Add((false, "Arka planda CPU yiyenler: " + string.Join(", ", top.Select(kv => $"{kv.Key} %{kv.Value:0}")) + ". Kapatmayı düşün."));
            else r.Add((true, "Arka planda belirgin CPU yükü yok"));
        }
        catch { }

        // 9) FPS sınırı ipucu
        try
        {
            using var s = new ManagementObjectSearcher("SELECT CurrentRefreshRate FROM Win32_VideoController");
            foreach (ManagementObject o in s.Get())
            {
                int hz = o["CurrentRefreshRate"] == null ? 0 : Convert.ToInt32(o["CurrentRefreshRate"]);
                if (hz > 0)
                {
                    r.Add((true, $"İpucu: ekran {hz} Hz. Oyunda FPS sınırını {hz}-{hz * 2} arası tut; fazla kareler ısı ve gecikme olarak geri döner."));
                    break;
                }
            }
        }
        catch { }

        return r;
    }
}

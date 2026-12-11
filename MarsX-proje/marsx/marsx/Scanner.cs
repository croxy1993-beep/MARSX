using System.Management;

namespace MarsX;

public sealed class ScanResult
{
    public string Cpu = "Bilinmiyor", Gpu = "Bilinmiyor", Os = "Windows", Disk = "Bilinmiyor";
    public int Cores, Threads, Score;
    public double RamGb;
    public string Verdict = "", Advice = "";
}

// İlk açılış taraması: donanımı okur, oyun için uygunluk puanı verir
public static class Scanner
{
    public static ScanResult Run()
    {
        var r = new ScanResult();

        try
        {
            using var s = new ManagementObjectSearcher("SELECT Name,NumberOfCores,NumberOfLogicalProcessors FROM Win32_Processor");
            foreach (ManagementObject o in s.Get())
            {
                r.Cpu = (o["Name"] as string ?? "Bilinmiyor").Trim();
                r.Cores = Convert.ToInt32(o["NumberOfCores"]);
                r.Threads = Convert.ToInt32(o["NumberOfLogicalProcessors"]);
                break;
            }
        }
        catch { }

        try
        {
            string best = null;
            using var s = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
            foreach (ManagementObject o in s.Get())
            {
                string n = (o["Name"] as string ?? "").Trim();
                if (n.Length == 0) continue;
                if (best == null || (IsDedicated(n) && !IsDedicated(best))) best = n;
            }
            if (best != null) r.Gpu = best;
        }
        catch { }

        try
        {
            using var s = new ManagementObjectSearcher("SELECT Caption FROM Win32_OperatingSystem");
            foreach (ManagementObject o in s.Get()) { r.Os = (o["Caption"] as string ?? "Windows").Trim(); break; }
        }
        catch { }

        r.RamGb = Math.Round(Sensors.RamInfo().totalGb, 1);

        try
        {
            var scope = new ManagementScope(@"\\.\root\microsoft\windows\storage");
            scope.Connect();
            using var ds = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT MediaType FROM MSFT_PhysicalDisk"));
            bool ssd = false, hdd = false;
            foreach (ManagementObject o in ds.Get())
            {
                int mt = Convert.ToInt32(o["MediaType"]);
                if (mt == 4) ssd = true; else if (mt == 3) hdd = true;
            }
            r.Disk = ssd ? (hdd ? "SSD + HDD" : "SSD") : hdd ? "HDD" : "Bilinmiyor";
        }
        catch { }

        Score(r);
        return r;
    }

    private static bool IsDedicated(string n)
    {
        string u = n.ToUpperInvariant();
        return u.Contains("NVIDIA") || u.Contains("GEFORCE") || u.Contains("RTX") || u.Contains("GTX")
            || u.Contains("RADEON RX") || u.Contains(" ARC ");
    }

    private static void Score(ScanResult r)
    {
        int cpu = r.Threads >= 16 ? 30 : r.Threads >= 12 ? 26 : r.Threads >= 8 ? 20 : r.Threads >= 6 ? 15 : 8;
        int ram = r.RamGb >= 30 ? 20 : r.RamGb >= 15 ? 16 : r.RamGb >= 11 ? 11 : r.RamGb >= 7 ? 8 : 3;

        string g = r.Gpu.ToUpperInvariant();
        int gpu;
        if (g.Contains("RTX")) gpu = 32;
        else if (g.Contains("GTX 16") || g.Contains("GTX 10")) gpu = 22;
        else if (g.Contains("GTX")) gpu = 16;
        else if (g.Contains("RADEON RX")) gpu = 26;
        else if (g.Contains("UHD") || g.Contains("IRIS") || g.Contains("VEGA") || g.Contains("RADEON(TM) GRAPHICS")
              || g.Contains("RADEON GRAPHICS") || g.Contains("INTEL")) gpu = 8;
        else gpu = 12;

        int disk = r.Disk.Contains("SSD") ? 15 : r.Disk == "HDD" ? 4 : 9;

        r.Score = Math.Min(100, cpu + ram + gpu + disk);

        r.Verdict = r.Score >= 75 ? "Mükemmel: Valorant / CS2 gibi oyunlarda yüksek FPS beklenir."
                  : r.Score >= 55 ? "İyi: Çoğu rekabetçi oyun rahat çalışır, optimizasyon fark yaratır."
                  : r.Score >= 35 ? "Orta: Düşük ayarlarda akıcı. MARSX'ın oyun modu belirgin fark yaratır."
                  : "Zayıf: Donanım sınırda. Oyun modu yardımcı olur ama mucize beklenmemeli.";

        // En zayıf halka = olası darboğaz
        var parts = new (string name, double ratio, string tip)[]
        {
            ("İşlemci", cpu / 30.0, "Arka plan yükünü kes, oyun modunu kullan."),
            ("RAM",     ram / 20.0, "Arka plan uygulamalarını kapat; RAM yükseltmesi fark yaratır."),
            ("Ekran kartı", gpu / 35.0, "Oyunda grafik ayarlarını ve çözünürlüğü düşür."),
            ("Disk",    disk / 15.0, "Oyunu SSD'ye taşı.")
        };
        var weak = parts[0];
        foreach (var p in parts) if (p.ratio < weak.ratio) weak = p;
        r.Advice = $"Olası darboğaz: {weak.name}. {weak.tip}";
    }
}

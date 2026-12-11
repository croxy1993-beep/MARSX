using System.Management;
using Microsoft.Win32;

namespace MarsX;

// FPS'i sessizce düşüren yanlış ayarları bulur
public static class Health
{
    public static List<(bool ok, string text)> Run()
    {
        var r = new List<(bool ok, string text)>();

        // Ekran yenileme hızı + sürücü yaşı
        try
        {
            using var s = new ManagementObjectSearcher(
                "SELECT Name,CurrentRefreshRate,MaxRefreshRate,DriverDate FROM Win32_VideoController");
            foreach (ManagementObject o in s.Get())
            {
                string name = o["Name"] as string ?? "";
                int cur = o["CurrentRefreshRate"] == null ? 0 : Convert.ToInt32(o["CurrentRefreshRate"]);
                int max = o["MaxRefreshRate"] == null ? 0 : Convert.ToInt32(o["MaxRefreshRate"]);
                if (name.Length == 0 || cur <= 0) continue;

                if (max > cur + 5)
                    r.Add((false, $"Ekran {cur} Hz'de çalışıyor, {max} Hz'e kadar destekleyebilir. Windows → Ekran → Gelişmiş ekran'dan yenileme hızını yükselt."));
                else
                    r.Add((true, $"Ekran yenileme hızı: {cur} Hz"));

                try
                {
                    string dd = o["DriverDate"] as string;
                    if (!string.IsNullOrEmpty(dd))
                    {
                        DateTime d = ManagementDateTimeConverter.ToDateTime(dd);
                        int age = (int)(DateTime.Now - d).TotalDays;
                        if (age > 180)
                            r.Add((false, $"Ekran kartı sürücüsü {d:dd.MM.yyyy} tarihli ({age} gün önce). Güncel sürücü var mı kontrol et."));
                        else
                            r.Add((true, $"Ekran kartı sürücüsü güncel ({d:dd.MM.yyyy})"));
                    }
                }
                catch { }
                break;
            }
        }
        catch { }

        // RAM çubuk sayısı ve hız
        try
        {
            int sticks = 0, speed = 0;
            using var s = new ManagementObjectSearcher("SELECT ConfiguredClockSpeed FROM Win32_PhysicalMemory");
            foreach (ManagementObject o in s.Get())
            {
                sticks++;
                if (o["ConfiguredClockSpeed"] != null) speed = Math.Max(speed, Convert.ToInt32(o["ConfiguredClockSpeed"]));
            }
            if (sticks == 1)
                r.Add((false, "Tek RAM çubuğu takılı: tek kanal çalışıyor. İkinci çubuk (dual channel) FPS'i belirgin artırır."));
            else if (sticks > 1)
                r.Add((true, $"{sticks} RAM çubuğu takılı (çok kanallı çalışabilir)"));

            if (speed > 0 && speed < 2666)
                r.Add((false, $"RAM {speed} MHz'de çalışıyor. BIOS'ta XMP / EXPO profilini açmayı dene."));
            else if (speed > 0)
                r.Add((true, $"RAM hızı: {speed} MHz"));
        }
        catch { }

        // Donanım hızlandırmalı GPU zamanlama
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
            object v = k?.GetValue("HwSchMode");
            if (v is int h)
            {
                if (h == 2) r.Add((true, "Donanım hızlandırmalı GPU zamanlama: açık"));
                else r.Add((false, "Donanım hızlandırmalı GPU zamanlama kapalı. Ayarlar → Ekran → Grafikler → Varsayılan grafik ayarları'ndan açabilirsin (yeniden başlatma gerekir)."));
            }
        }
        catch { }

        // Windows Oyun Modu
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar");
            object v = k?.GetValue("AutoGameModeEnabled");
            if (v is int g && g == 0)
                r.Add((false, "Windows Oyun Modu kapalı. Oyun modunu açınca MARSX bunu geçici olarak açar."));
            else
                r.Add((true, "Windows Oyun Modu: açık"));
        }
        catch { }

        if (r.Count == 0) r.Add((false, "Kontrol yapılamadı."));
        return r;
    }
}

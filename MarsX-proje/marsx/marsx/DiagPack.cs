using System.IO;
using System.IO.Compression;
using System.Security.Principal;
using System.Text;

namespace MarsX;

// Tanı paketi: bir şey bozulunca tek zip ile sistem bilgisi, ayarlar ve kayıtları paylaşmak için
public static class DiagPack
{
    public static string Create(IEnumerable<string> logLines, string scanSummary)
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string tmp = Path.Combine(Path.GetTempPath(), "marsx_diag_" + stamp);
        Directory.CreateDirectory(tmp);

        var sb = new StringBuilder();
        sb.AppendLine("MARSX tanı paketi");
        sb.AppendLine("Sürüm: " + Updater.Current);
        sb.AppendLine("Zaman: " + DateTime.Now);
        sb.AppendLine("Windows: " + Environment.OSVersion + " (64 bit işletim sistemi: " + Environment.Is64BitOperatingSystem + ")");
        sb.AppendLine("Yönetici olarak çalışıyor: " + IsAdmin());
        sb.AppendLine("Çalışan dosya: " + Environment.ProcessPath);
        sb.AppendLine("Tarama özeti: " + scanSummary);
        sb.AppendLine();

        sb.AppendLine("--- Aktif güç planı ---");
        sb.AppendLine(Sys.Run("powercfg", "/getactivescheme").Trim());
        sb.AppendLine();

        sb.AppendLine("--- İlgili servislerin durumu ---");
        foreach (var name in new[] { "SysMain", "WSearch", "DiagTrack", "wuauserv", "DoSvc", "WerSvc", "MapsBroker", "Spooler" })
            sb.AppendLine(name + ": " + StateOf(name));
        sb.AppendLine();

        sb.AppendLine("--- Sağlık kontrolü ---");
        try { foreach (var (ok, text) in Health.Run()) sb.AppendLine((ok ? "[tamam] " : "[uyarı] ") + text); }
        catch (Exception ex) { sb.AppendLine("okunamadı: " + ex.Message); }
        sb.AppendLine();

        sb.AppendLine("--- Araçlar ---");
        sb.AppendLine("PresentMon indirilmiş: " + File.Exists(Perf.ToolPath));
        sb.AppendLine("Veri klasörü: " + Booster.DataDir);

        File.WriteAllText(Path.Combine(tmp, "sistem.txt"), sb.ToString());
        File.WriteAllLines(Path.Combine(tmp, "kayit.txt"), logLines);

        // Ayar ve hata dosyaları (kişisel veri içermez)
        foreach (var f in new[] { "settings.json", "games.txt", "error.log", "state.txt", "deepscan_backup.txt" })
        {
            try
            {
                string src = Path.Combine(Booster.DataDir, f);
                if (File.Exists(src)) File.Copy(src, Path.Combine(tmp, f), true);
            }
            catch { }
        }

        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string zip = Path.Combine(desktop, $"MARSX-tani-{stamp}.zip");
        ZipFile.CreateFromDirectory(tmp, zip);
        try { Directory.Delete(tmp, true); } catch { }
        return zip;
    }

    private static string StateOf(string service)
    {
        string o = Sys.Run("sc", "query " + service);
        foreach (var line in o.Split('\n'))
            if (line.Contains("STATE") || line.Contains("DURUM")) return line.Trim();
        return o.Trim().Length == 0 ? "yok" : "bilinmiyor";
    }

    private static bool IsAdmin()
    {
        try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
        catch { return false; }
    }
}

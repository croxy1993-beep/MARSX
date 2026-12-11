using System.IO;

namespace MarsX;

// Windows ile başlatma: yönetici izinli uygulamalar Run anahtarından başlayamaz,
// bu yüzden "en yüksek yetkiyle" zamanlanmış görev kullanılır.
public static class Startup
{
    public static void Set(bool on)
    {
        if (on)
        {
            string target = File.Exists(Installer.InstalledExe) ? Installer.InstalledExe : Environment.ProcessPath;
            Sys.Run("schtasks",
                $"/create /tn MARSX /tr \"\\\"{target}\\\" --minimized\" /sc onlogon /rl highest /f");
        }
        else
        {
            Sys.Run("schtasks", "/delete /tn MARSX /f");
        }
    }
}

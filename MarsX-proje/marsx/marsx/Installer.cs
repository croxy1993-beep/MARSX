using System.Diagnostics;
using System.IO;

namespace MarsX;

// İlk çalıştırmada kendini %LocalAppData%\MarsX içine kurar, masaüstü + başlat menüsü kısayolu açar.
// Sonrasında kısayoldan açılır; indirilen exe'yi silebilirsin.
public static class Installer
{
    public static readonly string InstallDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MarsX");
    public static readonly string InstalledExe = Path.Combine(InstallDir, "MarsX.exe");

    // true dönerse kurulu kopya başlatıldı, bu süreç kapanmalı
    public static bool EnsureInstalled()
    {
        try
        {
            string self = Environment.ProcessPath;
            if (string.IsNullOrEmpty(self)) return false;

            bool inPlace = string.Equals(Path.GetFullPath(self), Path.GetFullPath(InstalledExe),
                                         StringComparison.OrdinalIgnoreCase);
            if (inPlace)
            {
                EnsureShortcuts();   // kısayol silindiyse ya da hiç oluşmadıysa yeniden dene
                return false;
            }

            bool fresh = !File.Exists(InstalledExe);
            Directory.CreateDirectory(InstallDir);

            // Kurulu kopya yoksa ya da bu sürüm daha yeniyse üzerine yaz
            if (fresh || InstalledVersion() < Updater.Current)
                File.Copy(self, InstalledExe, true);

            EnsureShortcuts();

            Process.Start(new ProcessStartInfo(InstalledExe) { UseShellExecute = true, WorkingDirectory = InstallDir });
            return true;
        }
        catch { return false; } // kurulamazsa olduğu yerden çalışsın
    }

    private static Version InstalledVersion()
    {
        try
        {
            string v = FileVersionInfo.GetVersionInfo(InstalledExe).FileVersion;
            if (Version.TryParse(v, out var ver)) return ver;
        }
        catch { }
        return new Version(0, 0);
    }

    // Masaüstü ve Başlat menüsü kısayolu yoksa oluşturur. Masaüstü kısayolu varsa true döner.
    public static bool EnsureShortcuts()
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        bool ok = false;
        foreach (var dir in new[] { desktop, programs })
        {
            try
            {
                if (string.IsNullOrEmpty(dir)) continue;
                string lnk = Path.Combine(dir, "MARSX.lnk");
                if (!File.Exists(lnk)) CreateShortcut(lnk);
                if (dir == desktop) ok = File.Exists(lnk);
            }
            catch { }
        }
        return ok;
    }

    private static void CreateShortcut(string lnk)
    {
        string target = File.Exists(InstalledExe) ? InstalledExe : Environment.ProcessPath;

        // 1) WScript.Shell (COM)
        try
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            dynamic sh = Activator.CreateInstance(t);
            dynamic s = sh.CreateShortcut(lnk);
            s.TargetPath = target;
            s.WorkingDirectory = Path.GetDirectoryName(target);
            s.IconLocation = target + ",0";
            s.Description = "MARSX Oyun Performans Motoru";
            s.Save();
        }
        catch { }
        if (File.Exists(lnk)) return;

        // 2) Yedek yöntem: PowerShell
        string q(string x) => x.Replace("'", "''");
        string ps = $"$s=(New-Object -ComObject WScript.Shell).CreateShortcut('{q(lnk)}');" +
                    $"$s.TargetPath='{q(target)}';$s.WorkingDirectory='{q(Path.GetDirectoryName(target))}';" +
                    $"$s.IconLocation='{q(target)},0';$s.Save()";
        Sys.Run("powershell", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps.Replace("\"", "\\\"") + "\"");
    }
}

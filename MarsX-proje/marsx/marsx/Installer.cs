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
            if (inPlace) return false;

            bool fresh = !File.Exists(InstalledExe);
            Directory.CreateDirectory(InstallDir);

            // Kurulu kopya yoksa ya da bu sürüm daha yeniyse üzerine yaz
            if (fresh || InstalledVersion() < Updater.Current)
                File.Copy(self, InstalledExe, true);

            if (fresh) MakeShortcuts();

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

    private static void MakeShortcuts()
    {
        string[] dirs =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs)
        };
        foreach (var d in dirs)
        {
            try
            {
                string lnk = Path.Combine(d, "MARSX.lnk");
                if (File.Exists(lnk)) continue;
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                dynamic sh = Activator.CreateInstance(t);
                dynamic s = sh.CreateShortcut(lnk);
                s.TargetPath = InstalledExe;
                s.WorkingDirectory = InstallDir;
                s.IconLocation = InstalledExe + ",0";
                s.Description = "MARSX Oyun Performans Motoru";
                s.Save();
            }
            catch { }
        }
    }
}

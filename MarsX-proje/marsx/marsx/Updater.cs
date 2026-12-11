using System.Net.Http;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace MarsX;

// GitHub Releases'teki en son sürümü kontrol eder, yeniyse indirip kendini değiştirir.
public static class Updater
{
    public const string Repo = "croxy1993-beep/MARSX";

    public static Version Current => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0, 0);

    public sealed class Info { public Version Latest; public string Tag; public string Url; }

    public static async Task<Info> CheckAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("MarsX-Updater");
            string json = await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tag = root.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest)) return null;

            foreach (var a in root.GetProperty("assets").EnumerateArray())
            {
                if (string.Equals(a.GetProperty("name").GetString(), "MarsX.exe", StringComparison.OrdinalIgnoreCase))
                    return new Info { Latest = latest, Tag = tag, Url = a.GetProperty("browser_download_url").GetString() };
            }
        }
        catch { }
        return null;
    }

    // Yeni exe'yi indirir; uygulama kapanınca bir bat dosyası eskisinin yerine koyup yeniden başlatır
    public static async Task<bool> ApplyAsync(Info info)
    {
        try
        {
            string exe = Environment.ProcessPath;
            string tmp = Path.Combine(Path.GetTempPath(), "MarsX_new.exe");

            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("MarsX-Updater");
                using var s = await http.GetStreamAsync(info.Url);
                using var f = File.Create(tmp);
                await s.CopyToAsync(f);
            }
            if (new FileInfo(tmp).Length < 1_000_000) return false; // bozuk indirme

            string bat = Path.Combine(Path.GetTempPath(), "marsx_update.bat");
            string script =
                "@echo off\r\n" +
                "set n=0\r\n" +
                ":retry\r\n" +
                "set /a n+=1\r\n" +
                "move /y \"{TMP}\" \"{EXE}\" >nul 2>&1\r\n" +
                "if not errorlevel 1 goto done\r\n" +
                "if %n% GEQ 30 exit\r\n" +
                "ping 127.0.0.1 -n 2 >nul\r\n" +
                "goto retry\r\n" +
                ":done\r\n" +
                "start \"\" \"{EXE}\"\r\n" +
                "del \"%~f0\"\r\n";
            File.WriteAllText(bat, script.Replace("{TMP}", tmp).Replace("{EXE}", exe));

            Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + bat + "\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });
            return true;
        }
        catch { return false; }
    }
}

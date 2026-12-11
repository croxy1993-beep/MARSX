using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace MarsX;

// Oyun modu motoru: gereksizleri kapatır, oyunu öne çıkarır, çıkınca geri alır
public sealed class Booster
{
    // Asla dokunulmayacak süreçler (sistem, güvenlik, oyun başlatıcıları, sürücüler)
    private static readonly HashSet<string> Safe = new(StringComparer.OrdinalIgnoreCase)
    {
        "system","idle","registry","smss","csrss","wininit","winlogon","services","lsass","svchost",
        "fontdrvhost","dwm","explorer","sihost","taskhostw","ctfmon","audiodg","msmpeng","nissrv",
        "securityhealthservice","securityhealthsystray","vgc","vgtray","steam","steamwebhelper",
        "steamservice","epicgameslauncher","battle.net","discord","nvcontainer","nvdisplay.container",
        "amdrssrcext","radeonsoftware","marsx","conhost","dllhost","wudfhost","spoolsv",
        "riotclientservices","riotclientux","riotclientuxrender","riotclientcrashhandler"
    };

    // Normal modda kapatılacak bilinen gereksizler
    private static readonly string[] KillList =
    {
        "msedge","chrome","firefox","opera","brave","vivaldi","onedrive","teams","ms-teams","skype",
        "skypeapp","outlook","olk","slack","dropbox","googledrivefs","acrobat","acrobatnotificationclient",
        "adobeipcbroker","creative cloud","ccxprocess","cclibrary","coresync","adobecollabsync",
        "widgets","widgetservice","phoneexperiencehost","yourphone","gamebar","gamebarftserver",
        "gamebarpresencewriter","cortana","teamviewer","zoom","whatsapp","itunes","ituneshelper"
    };

    // Agresif modda bile dokunulmayacak yol parçaları (sürücü / çevre birimi yazılımları)
    private static readonly string[] ProtectedPaths =
    {
        "\\nvidia", "\\amd", "\\riot", "\\windows defender", "\\vanguard", "\\logitech",
        "\\razer", "\\corsair", "\\steelseries", "\\msi", "\\rivatuner"
    };

    public static readonly string DataDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MarsX");
    public static readonly string GamesFile = Path.Combine(DataDir, "games.txt");

    private static readonly string[] DefaultGames =
    {
        "VALORANT-Win64-Shipping","cs2","FortniteClient-Win64-Shipping","r5apex","RocketLeague","GTA5",
        "RDR2","Overwatch","LeagueofLegends","dota2","TslGame","Cyberpunk2077","eldenring",
        "RainbowSix","RainbowSix_Vulkan","destiny2","cod"
    };

    private readonly List<string> _restore = new();
    private string _oldScheme;

    public bool Active { get; private set; }

    // games.txt: satır başına bir süreç adı (.exe olmadan). Yoksa varsayılanla oluşturulur.
    public static HashSet<string> LoadGames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            Directory.CreateDirectory(DataDir);
            if (!File.Exists(GamesFile))
                File.WriteAllText(GamesFile, "# Oyun süreç adları (.exe olmadan), satır başına bir tane\n" + string.Join("\n", DefaultGames) + "\n");
            foreach (var line in File.ReadAllLines(GamesFile))
            {
                string t = line.Trim();
                if (t.Length > 0 && !t.StartsWith("#")) set.Add(t.Replace(".exe", "", StringComparison.OrdinalIgnoreCase));
            }
        }
        catch { foreach (var g in DefaultGames) set.Add(g); }
        return set;
    }

    public static Process FindGame(HashSet<string> names)
    {
        Process found = null;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (found == null && names.Contains(p.ProcessName)) { found = p; continue; }
            }
            catch { }
            p.Dispose();
        }
        return found;
    }

    public List<string> Apply(Process game, bool aggressive, HashSet<string> gameNames)
    {
        var log = new List<string>();
        Active = true;
        _restore.Clear();

        try
        {
            if (game != null)
            {
                game.PriorityClass = ProcessPriorityClass.High;
                log.Add($"Oyun önceliği yükseltildi: {game.ProcessName}");
            }
        }
        catch { log.Add("Oyun önceliği ayarlanamadı."); }

        _oldScheme = ReadScheme();
        Run("powercfg", "/setactive SCHEME_MIN");
        log.Add("Güç planı: Yüksek performans");

        int me = Environment.ProcessId;
        int session = Process.GetCurrentProcess().SessionId;
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        long freed = 0;
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == me || (game != null && p.Id == game.Id)) continue;
                string name = p.ProcessName;
                if (Safe.Contains(name) || gameNames.Contains(name)) continue;

                bool listed = Array.Exists(KillList, k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
                long ws = p.WorkingSet64;
                string path = null;
                try { path = p.MainModule?.FileName; } catch { }

                if (!listed)
                {
                    // Agresif mod: kullanıcı oturumundaki, 200 MB üstü, sistem dışı uygulamalar
                    if (!aggressive || p.SessionId != session || ws < 200L * 1024 * 1024) continue;
                    if (path == null || path.StartsWith(win, StringComparison.OrdinalIgnoreCase)) continue;
                    if (IsProtected(path)) continue;
                }

                bool hasWindow = p.MainWindowHandle != IntPtr.Zero;
                p.Kill();
                freed += ws;
                counts[name] = counts.TryGetValue(name, out int c) ? c + 1 : 1;
                if (hasWindow && path != null && !_restore.Contains(path)) _restore.Add(path);
            }
            catch { }
            finally { p.Dispose(); }
        }

        foreach (var kv in counts) log.Add($"Kapatıldı: {kv.Key}" + (kv.Value > 1 ? $" ×{kv.Value}" : ""));
        log.Add(counts.Count == 0
            ? "Kapatılacak gereksiz uygulama bulunamadı."
            : $"~{freed / 1048576} MB RAM serbest bırakıldı.");
        return log;
    }

    public List<string> Revert(bool reopen)
    {
        var log = new List<string>();
        if (!Active) return log;
        Active = false;

        if (!string.IsNullOrEmpty(_oldScheme))
        {
            Run("powercfg", "/setactive " + _oldScheme);
            log.Add("Güç planı eski haline döndü.");
        }
        if (reopen)
        {
            foreach (var path in _restore)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                    log.Add("Yeniden açıldı: " + Path.GetFileNameWithoutExtension(path));
                }
                catch { }
            }
        }
        _restore.Clear();
        log.Add("Oyun modu kapandı.");
        return log;
    }

    private static bool IsProtected(string path)
    {
        string l = path.ToLowerInvariant();
        foreach (var f in ProtectedPaths) if (l.Contains(f)) return true;
        return false;
    }

    private static string ReadScheme()
    {
        string o = Run("powercfg", "/getactivescheme");
        var m = Regex.Match(o, @"[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}");
        return m.Success ? m.Value : null;
    }

    private static string Run(string exe, string args)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true
            };
            using var pr = Process.Start(psi);
            string o = pr.StandardOutput.ReadToEnd();
            pr.WaitForExit(3000);
            return o;
        }
        catch { return ""; }
    }
}

using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace MarsX;

// Oyun modu motoru: gereksizleri kapatır, kalanları düşük öncelike alıp RAM'ini sıkıştırır
public sealed class Booster
{
    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottling { public uint Version; public uint ControlMask; public uint StateMask; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr hProcess, int infoClass, ref PowerThrottling info, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr hProcess, int infoClass, ref uint info, int size);

    [DllImport("ntdll.dll")]
    private static extern int NtSetInformationProcess(IntPtr hProcess, int infoClass, ref int info, int size);

    // Arka plan süreci: verimlilik modu (EcoQoS), en düşük bellek ve disk önceliği
    private static void LowerExtras(IntPtr h)
    {
        try { var pt = new PowerThrottling { Version = 1, ControlMask = 1, StateMask = 1 }; SetProcessInformation(h, 4, ref pt, Marshal.SizeOf<PowerThrottling>()); } catch { }
        try { uint mp = 1; SetProcessInformation(h, 0, ref mp, sizeof(uint)); } catch { }
        try { int io = 0; NtSetInformationProcess(h, 33, ref io, sizeof(int)); } catch { }
    }

    private static void RestoreExtras(IntPtr h)
    {
        try { var pt = new PowerThrottling { Version = 1, ControlMask = 0, StateMask = 0 }; SetProcessInformation(h, 4, ref pt, Marshal.SizeOf<PowerThrottling>()); } catch { }
        try { uint mp = 5; SetProcessInformation(h, 0, ref mp, sizeof(uint)); } catch { }
        try { int io = 2; NtSetInformationProcess(h, 33, ref io, sizeof(int)); } catch { }
    }

    private readonly List<(int pid, string name, ProcessPriorityClass pc)> _lowered = new();

    // Asla dokunulmayacak süreçler (sistem, güvenlik, başlatıcılar, sürücüler, yayın/sesli sohbet)
    private static readonly HashSet<string> Safe = new(StringComparer.OrdinalIgnoreCase)
    {
        "system","idle","registry","smss","csrss","wininit","winlogon","services","lsass","svchost",
        "fontdrvhost","dwm","explorer","sihost","taskhostw","ctfmon","audiodg","msmpeng","nissrv",
        "securityhealthservice","securityhealthsystray","vgc","vgtray","steam","steamwebhelper",
        "steamservice","epicgameslauncher","battle.net","discord","nvcontainer","nvdisplay.container",
        "amdrssrcext","radeonsoftware","marsx","conhost","dllhost","wudfhost","spoolsv",
        "riotclientservices","riotclientux","riotclientuxrender","riotclientcrashhandler",
        "obs64","obs32","streamlabs","streamlabsobs","medal","overwolf","spotify",
        "teamspeak","ts3client_win64","mumble","presentmon"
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

    // Dokunulmayacak yol parçaları (sürücü / çevre birimi yazılımları)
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

    public bool Active { get; private set; }

    // Son oturumun özeti (rapor için)
    public int LastKilled { get; private set; }
    public int LastLowered { get; private set; }
    public long LastFreedMb { get; private set; }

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

    public static bool IsSafeName(string name) => Safe.Contains(name);

    // Tasarruf modu: sadece oyun önceliği, hiçbir şey kapatılmaz
    public List<string> Light(Process game)
    {
        var log = new List<string>();
        Active = true;
        _restore.Clear(); _lowered.Clear();
        LastKilled = 0; LastLowered = 0; LastFreedMb = 0;
        try
        {
            if (game != null)
            {
                game.PriorityClass = ProcessPriorityClass.AboveNormal;
                log.Add($"Oyun önceliği yükseltildi: {game.ProcessName}");
            }
        }
        catch { log.Add("Oyun önceliği ayarlanamadı."); }
        log.Add("Tasarruf modu: hiçbir uygulama kapatılmadı.");
        return log;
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

    public List<string> Apply(Process game, bool aggressive, HashSet<string> gameNames, int minMb = 200, bool lowIo = true, bool trim = true)
    {
        var log = new List<string>();
        Active = true;
        _restore.Clear();
        _lowered.Clear();
        LastKilled = 0; LastLowered = 0; LastFreedMb = 0;

        try
        {
            if (game != null)
            {
                game.PriorityClass = ProcessPriorityClass.High;
                log.Add($"Oyun önceliği yükseltildi: {game.ProcessName}");
            }
        }
        catch { log.Add("Oyun önceliği ayarlanamadı."); }

        int me = Environment.ProcessId;
        int session = Process.GetCurrentProcess().SessionId;
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        long freed = 0;
        int lowered = 0, trimmed = 0;
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        var extraKill = AppSettings.Lines(AppSettings.Current.ExtraKill);
        var extraSafe = AppSettings.Lines(AppSettings.Current.ExtraSafe);

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == me || (game != null && p.Id == game.Id)) continue;
                string name = p.ProcessName;
                if (Safe.Contains(name) || extraSafe.Contains(name) || gameNames.Contains(name)) continue;

                bool listed = extraKill.Contains(name) || Array.Exists(KillList, k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
                long ws = p.WorkingSet64;
                bool mine = p.SessionId == session;

                // Yol sadece kullanıcı oturumundaki ve anlamlı boyuttaki süreçler için okunur
                string path = null;
                if (listed || (mine && ws >= 30L * 1024 * 1024))
                {
                    try { path = p.MainModule?.FileName; } catch { }
                }
                bool userApp = mine && path != null
                               && !path.StartsWith(win, StringComparison.OrdinalIgnoreCase)
                               && !IsProtected(path);

                // Kapatılacak mı? Listedeki ya da (agresif modda) 200 MB üstü kullanıcı uygulaması
                bool kill = listed || (aggressive && userApp && ws >= minMb * 1048576L);

                if (kill)
                {
                    bool hasWindow = p.MainWindowHandle != IntPtr.Zero;
                    p.Kill();
                    freed += ws;
                    counts[name] = counts.TryGetValue(name, out int c) ? c + 1 : 1;
                    if (hasWindow && path != null && !_restore.Contains(path)) _restore.Add(path);
                }
                else if (userApp)
                {
                    // Kapatmıyoruz: düşük öncelik, verimlilik modu, düşük disk/RAM önceliği, RAM'i sıkıştır
                    try
                    {
                        var orig = p.PriorityClass;
                        p.PriorityClass = ProcessPriorityClass.BelowNormal;
                        lowered++;
                        _lowered.Add((p.Id, name, orig));
                        if (lowIo) LowerExtras(p.Handle);
                    }
                    catch { }
                    if (trim) { try { if (EmptyWorkingSet(p.Handle)) trimmed++; } catch { } }
                }
            }
            catch { }
            finally { p.Dispose(); }
        }

        foreach (var kv in counts) log.Add($"Kapatıldı: {kv.Key}" + (kv.Value > 1 ? $" ×{kv.Value}" : ""));
        log.Add(counts.Count == 0
            ? "Kapatılacak gereksiz uygulama bulunamadı."
            : $"~{freed / 1048576} MB RAM serbest bırakıldı.");
        if (lowered > 0) log.Add($"{lowered} arka plan uygulaması düşük önceliğe alındı, RAM'leri sıkıştırıldı ({trimmed}).");

        LastKilled = counts.Values.Sum();
        LastLowered = lowered;
        LastFreedMb = freed / 1048576;
        return log;
    }

    public List<string> Revert(bool reopen)
    {
        var log = new List<string>();
        if (!Active) return log;
        Active = false;

        // Düşük öncelik, verimlilik modu, disk/RAM önceliği eski haline
        foreach (var l in _lowered)
        {
            try
            {
                using var p = Process.GetProcessById(l.pid);
                if (p.ProcessName != l.name) continue;
                p.PriorityClass = l.pc;
                RestoreExtras(p.Handle);
            }
            catch { }
        }
        _lowered.Clear();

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
}

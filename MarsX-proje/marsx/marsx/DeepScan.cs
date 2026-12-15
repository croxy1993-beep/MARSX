using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace MarsX;

public sealed class DeepItem
{
    public string Kind = "";     // startup | service | task | temp
    public string Group = "";
    public string Title = "", Detail = "";
    public bool Checked;
    public string Hive = "", Key = "", Name = "";   // başlangıç: HKCU/HKLM, Run/Run32/StartupFolder, değer/dosya adı
    public string Path = "";                         // zamanlanmış görev yolu / kayıt defteri yolu (ilke)
    public int Value;                                // ilke: yazılacak değer
}

// Derin tarama: başlangıç programları, gereksiz Windows servisleri, telemetri görevleri, geçici dosyalar.
// Kapatılan her şey yedeklenir ve geri açılabilir (geçici dosya temizliği hariç).
public static class DeepScan
{
    private static readonly string BackupFile = System.IO.Path.Combine(Booster.DataDir, "deepscan_backup.txt");
    private const string ApprovedRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    // Dokunulmaz: güvenlik, sürücü, çevre birimi ve MARSX'ın kendisi
    private static readonly string[] Guarded =
    {
        "securityhealth", "windows defender", "windowsdefender", "realtek", "nvidia", "nvcontainer", "radeon",
        "synaptics", "logitech", "razer", "corsair", "steelseries", "marsx", "ctfmon"
    };

    // Genelde gereksiz: varsayılan olarak işaretli gelir
    private static readonly string[] Bloat =
    {
        "discord", "spotify", "onedrive", "teams", "skype", "adobe", "dropbox", "epicgames", "ubisoft",
        "battle.net", "zoom", "itunes", "cortana", "microsoftedge", "msedge", "googleupdate", "java", "opera",
        "brave", "steam", "whatsapp", "telegram", "viber", "acrobat", "ccleaner", "utorrent", "bittorrent"
    };

    // (servis adı, açıklama, önerilen mi)
    private static readonly (string name, string title, bool rec)[] Services =
    {
        ("DiagTrack", "Bağlı Kullanıcı Deneyimleri ve Telemetri (veri toplama)", true),
        ("dmwappushservice", "WAP Push mesaj yönlendirme (telemetri)", true),
        ("MapsBroker", "İndirilen haritalar yöneticisi", true),
        ("WerSvc", "Windows hata raporlama", true),
        ("RetailDemo", "Mağaza demo modu", true),
        ("Fax", "Faks", true),
        ("lfsvc", "Konum hizmeti", true),
        ("TrkWks", "Dağıtılmış bağlantı izleme", true),
        ("XblAuthManager", "Xbox Live kimlik doğrulama (Game Pass/Xbox kullanıyorsan açık bırak)", false),
        ("XblGameSave", "Xbox bulut kayıtları", false),
        ("XboxNetApiSvc", "Xbox ağ hizmeti", false),
        ("Spooler", "Yazdırma biriktiricisi (yazıcın yoksa kapat)", false),
        ("SysMain", "SysMain / Superfetch", false),
        ("WSearch", "Windows Search dizinleme (arama yavaşlar)", false)
    };

    private static readonly string[] Tasks =
    {
        @"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser",
        @"\Microsoft\Windows\Application Experience\ProgramDataUpdater",
        @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator",
        @"\Microsoft\Windows\Customer Experience Improvement Program\UsbCeip",
        @"\Microsoft\Windows\Windows Error Reporting\QueueReporting",
        @"\Microsoft\Windows\Feedback\Siuf\DmClient",
        @"\Microsoft\Windows\DiskDiagnostic\Microsoft-Windows-DiskDiagnosticDataCollector",
        @"\Microsoft\Windows\Maps\MapsUpdateTask"
    };

    private static (int code, string output) Exec(string exe, string args)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            var err = p.StandardError.ReadToEndAsync();
            string o = p.StandardOutput.ReadToEnd();
            p.WaitForExit(8000);
            return (p.HasExited ? p.ExitCode : -1, o);
        }
        catch { return (-1, ""); }
    }

    // ---------------------------------------------------------------- tarama
    public static List<DeepItem> Scan()
    {
        var list = new List<DeepItem>();
        try { ScanStartup(list); } catch { }
        try { ScanServices(list); } catch { }
        try { ScanTasks(list); } catch { }
        try { ScanPolicies(list); } catch { }
        try { ScanTemp(list); } catch { }
        return list;
    }

    private static bool Has(string text, string[] words)
    {
        string l = text.ToLowerInvariant();
        foreach (var w in words) if (l.Contains(w)) return true;
        return false;
    }

    private static bool IsDisabledMark(RegistryKey approved, string name)
    {
        var b = approved?.GetValue(name) as byte[];
        return b != null && b.Length > 0 && (b[0] & 1) == 1;
    }

    private static void ScanStartup(List<DeepItem> list)
    {
        var sources = new (string hive, RegistryKey root, string sub, string approved)[]
        {
            ("HKCU", Registry.CurrentUser,  @"Software\Microsoft\Windows\CurrentVersion\Run", "Run"),
            ("HKLM", Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", "Run"),
            ("HKLM", Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32")
        };

        foreach (var src in sources)
        {
            using var k = src.root.OpenSubKey(src.sub);
            if (k == null) continue;
            using var a = src.root.OpenSubKey(ApprovedRoot + src.approved);
            foreach (var name in k.GetValueNames())
            {
                string cmd = k.GetValue(name)?.ToString() ?? "";
                if (IsDisabledMark(a, name) || Has(name + " " + cmd, Guarded)) continue;
                list.Add(new DeepItem
                {
                    Kind = "startup", Group = "BAŞLANGIÇ PROGRAMLARI", Title = name, Detail = cmd,
                    Hive = src.hive, Key = src.approved, Name = name, Checked = Has(name + " " + cmd, Bloat)
                });
            }
        }

        var folders = new (string hive, string path)[]
        {
            ("HKCU", Environment.GetFolderPath(Environment.SpecialFolder.Startup)),
            ("HKLM", Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup))
        };
        foreach (var f in folders)
        {
            if (!Directory.Exists(f.path)) continue;
            var root = f.hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
            using var a = root.OpenSubKey(ApprovedRoot + "StartupFolder");
            foreach (var file in Directory.GetFiles(f.path))
            {
                string name = System.IO.Path.GetFileName(file);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                if (IsDisabledMark(a, name) || Has(name, Guarded)) continue;
                list.Add(new DeepItem
                {
                    Kind = "startup", Group = "BAŞLANGIÇ PROGRAMLARI", Title = name, Detail = "Başlangıç klasörü",
                    Hive = f.hive, Key = "StartupFolder", Name = name, Checked = Has(name, Bloat)
                });
            }
        }
    }

    private static string StartType(string service)
    {
        var (code, o) = Exec("sc", "qc " + service);
        if (code != 0) return null;                     // servis yok
        string u = o.ToUpperInvariant();
        if (u.Contains("DISABLED")) return "disabled";
        if (u.Contains("DELAYED")) return "delayed-auto";
        if (u.Contains("AUTO_START")) return "auto";
        if (u.Contains("DEMAND_START")) return "demand";
        return "demand";
    }

    private static void ScanServices(List<DeepItem> list)
    {
        foreach (var s in Services)
        {
            string t = StartType(s.name);
            if (t == null || t == "disabled") continue;
            list.Add(new DeepItem
            {
                Kind = "service", Group = "WINDOWS SERVİSLERİ", Title = s.title,
                Detail = $"{s.name} · şu an: {t}", Name = s.name, Checked = s.rec
            });
        }
    }

    private static void ScanTasks(List<DeepItem> list)
    {
        foreach (var t in Tasks)
        {
            var (code, o) = Exec("schtasks", $"/query /tn \"{t}\" /fo csv /nh");
            if (code != 0 || string.IsNullOrWhiteSpace(o)) continue;
            if (o.Contains("Disabled", StringComparison.OrdinalIgnoreCase) || o.Contains("Devre", StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(new DeepItem
            {
                Kind = "task", Group = "ZAMANLANMIŞ GÖREVLER (telemetri)", Title = System.IO.Path.GetFileName(t.Replace('\\', '/')),
                Detail = t, Path = t, Checked = true
            });
        }
    }

    // Tarayıcı arka plan modları, Widgets, Copilot: tepsideki gereksizlerin kaynağında kapatılması
    private static readonly (string hive, string path, string name, int value, string title, string detail)[] Policies =
    {
        ("HKLM", @"SOFTWARE\Policies\Microsoft\Edge", "StartupBoostEnabled", 0, "Edge başlangıç hızlandırma",
            "Edge'in Windows açılışında arka planda hazır beklemesini kapatır (tarayıcıda 'kuruluş tarafından yönetiliyor' yazısı çıkabilir)"),
        ("HKLM", @"SOFTWARE\Policies\Microsoft\Edge", "BackgroundModeEnabled", 0, "Edge arka plan modu",
            "Edge kapatıldıktan sonra tepside çalışmaya devam etmesini kapatır"),
        ("HKLM", @"SOFTWARE\Policies\Google\Chrome", "BackgroundModeEnabled", 0, "Chrome arka plan modu",
            "Chrome kapatıldıktan sonra tepside çalışmaya devam etmesini kapatır"),
        ("HKLM", @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0, "Windows Widgets (Pano)",
            "Widgets sürecini ve haber akışını kapatır"),
        ("HKCU", @"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1, "Windows Copilot",
            "Copilot'u kapatır")
    };

    private static void ScanPolicies(List<DeepItem> list)
    {
        bool chrome = Directory.Exists(@"C:\Program Files\Google\Chrome") || Directory.Exists(@"C:\Program Files (x86)\Google\Chrome");
        foreach (var p in Policies)
        {
            if (p.path.Contains("Chrome") && !chrome) continue;
            var root = p.hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
            using var k = root.OpenSubKey(p.path);
            if (k?.GetValue(p.name) is int cur && cur == p.value) continue;   // zaten uygulanmış
            list.Add(new DeepItem
            {
                Kind = "policy", Group = "TEPSİDEKİ VE ARKA PLANDAKİ WINDOWS ÖZELLİKLERİ", Title = p.title,
                Detail = p.detail, Hive = p.hive, Path = p.path, Name = p.name, Value = p.value, Checked = true
            });
        }
    }

    private static long TempBytes(string dir)
    {
        long total = 0;
        try
        {
            if (!Directory.Exists(dir)) return 0;
            DateTime limit = DateTime.Now.AddDays(-1);
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { var fi = new FileInfo(f); if (fi.LastWriteTime < limit) total += fi.Length; } catch { }
            }
        }
        catch { }
        return total;
    }

    private static void ScanTemp(List<DeepItem> list)
    {
        long bytes = TempBytes(System.IO.Path.GetTempPath())
                   + TempBytes(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"));
        if (bytes < 50L * 1048576) return;
        list.Add(new DeepItem
        {
            Kind = "temp", Group = "TEMİZLİK", Title = "Geçici dosyalar",
            Detail = $"{bytes / 1048576} MB temizlenebilir (1 günden eski). Geri alınamaz.", Checked = true
        });
    }

    // ---------------------------------------------------------------- uygulama
    public static List<string> Apply(IEnumerable<DeepItem> items)
    {
        var log = new List<string>();
        var backup = new List<string>();

        foreach (var it in items)
        {
            try
            {
                switch (it.Kind)
                {
                    case "startup":
                    {
                        var root = it.Hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
                        using var k = root.CreateSubKey(ApprovedRoot + it.Key);
                        object prev = k.GetValue(it.Name);
                        backup.Add($"startup|{it.Hive}|{it.Key}|{it.Name}|{(prev is byte[] b ? Convert.ToHexString(b) : "null")}");
                        k.SetValue(it.Name, new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
                        log.Add("Başlangıçtan kaldırıldı: " + it.Title);
                        break;
                    }
                    case "service":
                    {
                        string prev = StartType(it.Name) ?? "demand";
                        backup.Add($"svc|{it.Name}|{prev}");
                        Exec("sc", $"config {it.Name} start= disabled");
                        Exec("sc", "stop " + it.Name);
                        log.Add("Servis devre dışı: " + it.Name);
                        break;
                    }
                    case "task":
                    {
                        var (code, _) = Exec("schtasks", $"/change /tn \"{it.Path}\" /disable");
                        if (code == 0) { backup.Add("task|" + it.Path); log.Add("Görev kapatıldı: " + it.Title); }
                        else log.Add("⚠ Görev kapatılamadı (izin yok): " + it.Title);
                        break;
                    }
                    case "policy":
                    {
                        var root = it.Hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
                        using var k = root.CreateSubKey(it.Path);
                        object prev = k.GetValue(it.Name);
                        backup.Add($"policy|{it.Hive}|{it.Path}|{it.Name}|{(prev is int pi ? pi.ToString() : "null")}");
                        k.SetValue(it.Name, it.Value, RegistryValueKind.DWord);
                        log.Add("Windows özelliği kapatıldı: " + it.Title);
                        break;
                    }
                    case "temp":
                    {
                        long freed = CleanTemp(System.IO.Path.GetTempPath())
                                   + CleanTemp(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"));
                        log.Add($"Geçici dosyalar temizlendi: ~{freed / 1048576} MB");
                        break;
                    }
                }
            }
            catch (Exception ex) { log.Add($"Hata: {it.Title} · {ex.Message}"); }
        }

        try
        {
            Directory.CreateDirectory(Booster.DataDir);
            File.AppendAllLines(BackupFile, backup);
        }
        catch { }
        return log;
    }

    private static long CleanTemp(string dir)
    {
        long freed = 0;
        try
        {
            if (!Directory.Exists(dir)) return 0;
            DateTime limit = DateTime.Now.AddDays(-1);
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var fi = new FileInfo(f);
                    if (fi.LastWriteTime >= limit) continue;
                    long len = fi.Length;
                    fi.Delete();
                    freed += len;
                }
                catch { }
            }
        }
        catch { }
        return freed;
    }

    // ---------------------------------------------------------------- geri al
    public static List<string> Revert()
    {
        var log = new List<string>();
        if (!File.Exists(BackupFile)) { log.Add("Geri alınacak bir kayıt yok."); return log; }

        int n = 0;
        foreach (var line in File.ReadAllLines(BackupFile))
        {
            try
            {
                var p = line.Split('|', 5);
                switch (p[0])
                {
                    case "startup":
                    {
                        var root = p[1] == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
                        using var k = root.CreateSubKey(ApprovedRoot + p[2]);
                        if (p[4] == "null") k.DeleteValue(p[3], false);
                        else k.SetValue(p[3], Convert.FromHexString(p[4]), RegistryValueKind.Binary);
                        n++;
                        break;
                    }
                    case "svc":
                    {
                        Exec("sc", $"config {p[1]} start= {p[2]}");
                        if (p[2] == "auto" || p[2] == "delayed-auto") Exec("sc", "start " + p[1]);
                        n++;
                        break;
                    }
                    case "policy":
                    {
                        var root = p[1] == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
                        using var k = root.CreateSubKey(p[2]);
                        if (p[4] == "null") k.DeleteValue(p[3], false);
                        else k.SetValue(p[3], int.Parse(p[4]), RegistryValueKind.DWord);
                        n++;
                        break;
                    }
                    case "task":
                    {
                        Exec("schtasks", $"/change /tn \"{p[1]}\" /enable");
                        n++;
                        break;
                    }
                }
            }
            catch { }
        }
        try { File.Delete(BackupFile); } catch { }
        log.Add($"{n} öğe eski haline döndürüldü.");
        return log;
    }
}

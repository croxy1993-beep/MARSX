using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MarsX;

public sealed class CfgTarget
{
    public string Game = "";
    public string Process = "";                       // oyun süreç adı (açıkken dosyaya dokunulmaz)
    public string[] Roots = Array.Empty<string>();    // taranacak klasörler
    public string[] Files = Array.Empty<string>();    // doğrudan verilen dosyalar
    public string Pattern = "";                       // aranan dosya adı
    public bool Vdf;                                  // "anahtar" "değer" biçimi (Source oyunları)
    public Dictionary<string, string> Balanced = new();
    public Dictionary<string, string> Max = new();
}

public sealed class CfgChange
{
    public string File = "", Key = "", Old = "", New = "";
}

// Oyunun kendi ayar dosyasını optimize eder.
// Güvenlik: yalnızca dosyada ZATEN OLAN anahtarlar değişir, her uygulamadan önce yedek alınır, geri alınabilir.
public static class GameConfig
{
    private static readonly string BackupDir = Path.Combine(Booster.DataDir, "backups");

    // Unreal Engine standart kalite anahtarları (0 düşük ... 3 epik)
    public static Dictionary<string, string> UeBalanced() => new()
    {
        ["sg.ShadowQuality"] = "1", ["sg.PostProcessQuality"] = "1", ["sg.EffectsQuality"] = "1",
        ["sg.FoliageQuality"] = "1", ["sg.ShadingQuality"] = "1", ["bUseVSync"] = "False"
    };

    public static Dictionary<string, string> UeMax() => new()
    {
        ["sg.ShadowQuality"] = "0", ["sg.PostProcessQuality"] = "0", ["sg.EffectsQuality"] = "0",
        ["sg.FoliageQuality"] = "0", ["sg.ShadingQuality"] = "0", ["sg.AntiAliasingQuality"] = "0",
        ["sg.ViewDistanceQuality"] = "1", ["bUseVSync"] = "False"
    };

    public static List<CfgTarget> Targets(string customFile)
    {
        string local = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "";
        string user = Environment.GetEnvironmentVariable("USERPROFILE") ?? "";

        // CS2 ayarları Steam hesabı klasöründe
        var cs2Roots = new List<string>();
        try
        {
            string steam = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string;
            string ud = steam == null ? null : Path.Combine(steam, "userdata");
            if (ud != null && Directory.Exists(ud))
                foreach (var d in Directory.GetDirectories(ud)) cs2Roots.Add(Path.Combine(d, "730", "local", "cfg"));
        }
        catch { }

        var list = new List<CfgTarget>
        {
            new CfgTarget
            {
                Game = "Valorant · GameUserSettings.ini", Process = "VALORANT-Win64-Shipping",
                Roots = new[] { Path.Combine(local, "VALORANT", "Saved", "Config") }, Pattern = "GameUserSettings.ini",
                Balanced = UeBalanced(), Max = UeMax()
            },
            new CfgTarget
            {
                Game = "Valorant · RiotUserSettings.ini", Process = "VALORANT-Win64-Shipping",
                Roots = new[] { Path.Combine(local, "VALORANT", "Saved", "Config") }, Pattern = "RiotUserSettings.ini",
                Balanced = new() { ["EAresIntSettingName::MaterialQuality"] = "1", ["EAresIntSettingName::DetailQuality"] = "1" },
                Max = new() { ["EAresIntSettingName::MaterialQuality"] = "0", ["EAresIntSettingName::DetailQuality"] = "0",
                              ["EAresIntSettingName::TextureQuality"] = "0", ["EAresIntSettingName::UIQuality"] = "0" }
            },
            new CfgTarget
            {
                Game = "Fortnite", Process = "FortniteClient-Win64-Shipping",
                Roots = new[] { Path.Combine(local, "FortniteGame", "Saved", "Config", "WindowsClient") }, Pattern = "GameUserSettings.ini",
                Balanced = UeBalanced(), Max = UeMax()
            },
            new CfgTarget
            {
                Game = "CS2", Process = "cs2", Roots = cs2Roots.ToArray(), Pattern = "cs2_video.txt", Vdf = true,
                Balanced = new() { ["setting.mat_vsync"] = "0" },
                Max = new() { ["setting.mat_vsync"] = "0", ["setting.msaa_samples"] = "0" }
            },
            new CfgTarget
            {
                Game = "Apex Legends", Process = "r5apex",
                Roots = new[] { Path.Combine(user, "Saved Games", "Respawn", "Apex", "local") }, Pattern = "videoconfig.txt", Vdf = true,
                Balanced = new() { ["setting.mat_vsync"] = "0" }, Max = new() { ["setting.mat_vsync"] = "0" }
            }
        };

        if (!string.IsNullOrEmpty(customFile))
            list.Add(new CfgTarget { Game = "Özel dosya (UE .ini)", Files = new[] { customFile }, Balanced = UeBalanced(), Max = UeMax() });
        return list;
    }

    public static List<string> FindFiles(CfgTarget t)
    {
        var res = new List<string>();
        foreach (var root in t.Roots)
        {
            try
            {
                if (Directory.Exists(root))
                    res.AddRange(Directory.EnumerateFiles(root, t.Pattern, SearchOption.AllDirectories));
            }
            catch { }
        }
        foreach (var f in t.Files) if (File.Exists(f)) res.Add(f);
        return res;
    }

    // Değişecekler, zaten uygun olanlar ve dosyada bulunmayan anahtarlar
    public static (List<CfgChange> changes, List<string> same, List<string> missing) Plan(string file, CfgTarget t, bool max)
    {
        var preset = max ? t.Max : t.Balanced;
        var changes = new List<CfgChange>();
        var same = new List<string>();
        var missing = new List<string>();
        string text = ReadText(file, out _);

        foreach (var kv in preset)
        {
            var m = KeyRegex(kv.Key, t.Vdf).Match(text);
            if (!m.Success) { missing.Add(kv.Key); continue; }
            string old = m.Groups["val"].Value.Trim();
            if (string.Equals(old, kv.Value, StringComparison.OrdinalIgnoreCase)) same.Add($"{kv.Key} = {old}");
            else changes.Add(new CfgChange { File = file, Key = kv.Key, Old = old, New = kv.Value });
        }
        return (changes, same, missing);
    }

    public static List<string> Apply(CfgTarget t, bool max)
    {
        var log = new List<string>();
        if (IsRunning(t.Process)) { log.Add("⚠ Oyun açık. Önce oyunu kapat, sonra uygula."); return log; }

        var files = FindFiles(t);
        if (files.Count == 0) { log.Add("Ayar dosyası bulunamadı."); return log; }

        string dir = Path.Combine(BackupDir, Safe(t.Game), DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(dir);
        var map = new List<string>();
        int total = 0, idx = 0;

        foreach (var f in files)
        {
            try
            {
                var (changes, _, _) = Plan(f, t, max);
                if (changes.Count == 0) continue;
                if (new FileInfo(f).IsReadOnly) { log.Add($"⚠ Salt okunur, atlandı: {Path.GetFileName(f)}"); continue; }

                File.Copy(f, Path.Combine(dir, $"{idx}_{Path.GetFileName(f)}"), true);
                map.Add($"{idx}|{f}");

                string text = ReadText(f, out Encoding enc);
                foreach (var ch in changes) text = Rewrite(text, ch.Key, ch.New, t.Vdf);
                File.WriteAllBytes(f, enc.GetBytes(text));
                total += changes.Count;
                idx++;
            }
            catch (Exception ex) { log.Add("Hata: " + Path.GetFileName(f) + " · " + ex.Message); }
        }

        if (map.Count > 0) File.WriteAllLines(Path.Combine(dir, "map.txt"), map);
        else { try { Directory.Delete(dir, true); } catch { } }

        log.Add(total > 0
            ? $"{t.Game}: {total} ayar değiştirildi, yedek alındı."
            : $"{t.Game}: değiştirilecek ayar yok (zaten uygun ya da anahtarlar dosyada yok).");
        return log;
    }

    // En son yedeği geri yükler
    public static List<string> Restore(CfgTarget t)
    {
        var log = new List<string>();
        try
        {
            string root = Path.Combine(BackupDir, Safe(t.Game));
            if (!Directory.Exists(root)) { log.Add("Bu oyun için yedek yok."); return log; }
            string last = Directory.GetDirectories(root).OrderByDescending(d => d).FirstOrDefault(d => File.Exists(Path.Combine(d, "map.txt")));
            if (last == null) { log.Add("Bu oyun için yedek yok."); return log; }
            if (IsRunning(t.Process)) { log.Add("⚠ Oyun açık. Önce oyunu kapat."); return log; }

            int n = 0;
            foreach (var line in File.ReadAllLines(Path.Combine(last, "map.txt")))
            {
                var p = line.Split('|', 2);
                string bak = Path.Combine(last, $"{p[0]}_{Path.GetFileName(p[1])}");
                if (!File.Exists(bak)) continue;
                File.SetAttributes(p[1], FileAttributes.Normal);
                File.Copy(bak, p[1], true);
                n++;
            }
            log.Add($"{t.Game}: {n} dosya yedekten geri yüklendi.");
        }
        catch (Exception ex) { log.Add("Hata: " + ex.Message); }
        return log;
    }

    private static Regex KeyRegex(string key, bool vdf)
    {
        string k = Regex.Escape(key);
        string pattern = vdf
            ? "^(?<pre>[ \\t]*\"" + k + "\"[ \\t]+\")(?<val>[^\"]*)(?<post>\"[ \\t]*)(?=\\r?$)"
            : "^(?<pre>[ \\t]*" + k + "[ \\t]*=[ \\t]*)(?<val>[^\\r\\n]*?)(?<post>[ \\t]*)(?=\\r?$)";
        return new Regex(pattern, RegexOptions.Multiline | RegexOptions.IgnoreCase);
    }

    private static string Rewrite(string text, string key, string value, bool vdf) =>
        KeyRegex(key, vdf).Replace(text, m => m.Groups["pre"].Value + value + m.Groups["post"].Value);

    private static string ReadText(string path, out Encoding enc)
    {
        byte[] raw = File.ReadAllBytes(path);
        bool utf16 = raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE;
        enc = utf16 ? Encoding.Unicode : new UTF8Encoding(false);
        return enc.GetString(raw);
    }

    private static bool IsRunning(string process)
    {
        if (string.IsNullOrEmpty(process)) return false;
        try
        {
            var ps = System.Diagnostics.Process.GetProcessesByName(process);
            bool run = ps.Length > 0;
            foreach (var p in ps) p.Dispose();
            return run;
        }
        catch { return false; }
    }

    private static string Safe(string s)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s.Replace(' ', '_');
    }
}

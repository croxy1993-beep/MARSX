using System.IO;
using System.Text.Json;

namespace MarsX;

// Uygulama içi ayarlar: %AppData%\MarsX\settings.json
// Oyuna özel ayar seti
public sealed class GameProfile
{
    public bool Aggressive { get; set; } = false;
    public bool DeepTweaks { get; set; } = true;
    public bool PurgeStandby { get; set; } = true;
}

public sealed class AppSettings
{
    public bool AutoArm { get; set; } = false;          // açılışta otomatik mod
    public bool Aggressive { get; set; } = false;       // 200 MB üstü uygulamaları da kapat
    public bool RestoreApps { get; set; } = true;       // oyun bitince kapatılanları geri aç
    public bool StartWithWindows { get; set; } = false; // Windows ile başlat (küçülmüş)
    public bool DeepTweaks { get; set; } = true;        // Windows Update, hata raporlama, şeffaflık, bildirimler
    public bool PurgeStandby { get; set; } = false;     // RAM temizleyici
    public bool OverlayEnabled { get; set; } = false;   // oyun içi FPS overlay
    public int Version { get; set; } = 0;                // ayar şeması (eski dosyaları yükseltmek için)
    public bool QuietInGame { get; set; } = true;       // sessiz oyun modu: oyun sırasında MARSX en az iş yapar
    public string Mode { get; set; } = "performans";    // performans | dengeli | tasarruf
    public bool DynamicThrottle { get; set; } = true;   // dinamik arka plan kısma + düşük disk/RAM önceliği
    public bool ExtremeMode { get; set; } = false;      // sistem sınırlarını zorla
    public bool StutterAnalysis { get; set; } = false;   // "neden takıldı?" analizi
    public bool AutoCompare { get; set; } = false;      // oyun açılınca otomatik önce/sonra ölçümü
    public Dictionary<string, GameProfile> Profiles { get; set; } = new();
    public string ExtraKill { get; set; } = "";         // oyun sırasında kapatılacaklar (satır başına bir süreç adı)
    public string ExtraSafe { get; set; } = "";         // asla dokunulmayacaklar

    private static readonly string FilePath = Path.Combine(Booster.DataDir, "settings.json");

    public static AppSettings Current { get; } = Load();

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var st = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
                // v2: ani FPS düşüşü yapabilen ölçüm özellikleri varsayılan olarak kapatıldı, sessiz mod açıldı
                if (st.Version < 2)
                {
                    st.PurgeStandby = false;
                    st.StutterAnalysis = false;
                    st.QuietInGame = true;
                    st.Version = 2;
                    st.Save();
                }
                return st;
            }
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Booster.DataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    // Oyuna özel profil (büyük/küçük harf duyarsız); yoksa null
    public GameProfile GetProfile(string game)
    {
        if (string.IsNullOrEmpty(game) || Profiles == null) return null;
        foreach (var kv in Profiles)
            if (string.Equals(kv.Key, game, StringComparison.OrdinalIgnoreCase)) return kv.Value;
        return null;
    }

    // Satır başına bir süreç adı -> küçük/büyük harf duyarsız küme
    public static HashSet<string> Lines(string text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (text ?? "").Split('\n', '\r'))
        {
            string t = raw.Trim();
            if (t.Length == 0 || t.StartsWith("#")) continue;
            set.Add(t.Replace(".exe", "", StringComparison.OrdinalIgnoreCase));
        }
        return set;
    }
}

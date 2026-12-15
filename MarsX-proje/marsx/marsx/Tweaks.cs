using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MarsX;

internal static class Sys
{
    public static string Run(string exe, string args)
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
            pr.WaitForExit(5000);
            return o;
        }
        catch { return ""; }
    }

    public static string FindGuid(string text)
    {
        var m = Regex.Match(text ?? "", @"[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}");
        return m.Success ? m.Value : null;
    }
}

// Oyun sırasında geçici sistem ayarları.
// Değişen her şey state.txt'ye yazılır; uygulama çökse bile sonraki açılışta eski haline döner.
public sealed class Tweaks
{
    private static readonly string StateFile = Path.Combine(Booster.DataDir, "state.txt");

    // Oyun sırasında durdurulacak, FPS'e dokunmayan arka plan servisleri
    private static readonly string[] BaseServices = { "SysMain", "WSearch", "DiagTrack" };

    // Gelişmiş Windows temizliği: arka planda disk/ağ/CPU yiyen Windows servisleri
    // (Windows Update, Teslim Optimizasyonu, hata raporlama, Haritalar)
    private static readonly string[] DeepServices = { "wuauserv", "DoSvc", "WerSvc", "MapsBroker" };

    // (HKCU anahtarı, değer adı, oyun sırasındaki değer)
    // Extreme mod: oyun sırasında gerekmeyen ek servisler
    private static readonly string[] ExtremeServices =
        { "Spooler", "Fax", "RetailDemo", "XblAuthManager", "XblGameSave", "XboxNetApiSvc", "lfsvc", "TrkWks", "PhoneSvc" };

    private static readonly (string key, string name, int value)[] BaseReg =
    {
        (@"System\GameConfigStore", "GameDVR_Enabled", 0),
        (@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0),
        (@"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1)
    };

    // Gelişmiş: şeffaflık efekti kapalı (DWM'in GPU yükü azalır), oyun sırasında bildirim yok
    private static readonly (string key, string name, int value)[] DeepReg =
    {
        (@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0),
        (@"Software\Microsoft\Windows\CurrentVersion\PushNotifications", "ToastEnabled", 0)
    };

    [DllImport("ntdll.dll")]
    private static extern int NtSetTimerResolution(uint desired, bool set, out uint current);

    private readonly List<string> _state = new();
    public bool Active { get; private set; }

    public List<string> Apply(bool deep, bool extreme)
    {
        var log = new List<string>();
        if (Active) return log;
        Active = true;
        _state.Clear();

        // 1) Güç planı: Ultimate Performance (olmazsa Yüksek performans)
        string old = Sys.FindGuid(Sys.Run("powercfg", "/getactivescheme"));
        if (old != null) _state.Add("scheme|" + old);
        string dup = Sys.FindGuid(Sys.Run("powercfg", "-duplicatescheme e9a42b02-d5df-448d-aa00-03f14749eb61"));
        if (dup != null)
        {
            _state.Add("dup|" + dup);
            // PCIe bağlantı güç tasarrufu ve USB seçici askı kapalı (geçici plan, geri alınınca silinir)
            Sys.Run("powercfg", $"/setacvalueindex {dup} 501a4d13-42af-4429-9fd1-a8218c268e20 ee12f906-d277-404b-b6da-e5fa1a576df5 0");
            Sys.Run("powercfg", $"/setacvalueindex {dup} 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0");
            Sys.Run("powercfg", "/setactive " + dup);
            log.Add("Güç planı: Ultimate Performance (PCIe ve USB güç tasarrufu kapalı)");
            if (extreme)
            {
                // Çekirdek parkı kapalı, minimum işlemci hızı %100, agresif boost (geçici planda; geri alınınca plan silinir)
                Sys.Run("powercfg", $"/setacvalueindex {dup} SUB_PROCESSOR CPMINCORES 100");
                Sys.Run("powercfg", $"/setacvalueindex {dup} SUB_PROCESSOR PROCTHROTTLEMIN 100");
                Sys.Run("powercfg", $"/setacvalueindex {dup} SUB_PROCESSOR PERFBOOSTMODE 2");
                Sys.Run("powercfg", "/setactive " + dup);
                log.Add("Extreme: işlemci çekirdek parkı kapalı, minimum işlemci hızı %100, agresif boost.");
            }
        }
        else
        {
            Sys.Run("powercfg", "/setactive SCHEME_MIN");
            log.Add("Güç planı: Yüksek performans");
        }

        // 2) Servisler
        var svcList = new List<string>(BaseServices);
        if (deep || extreme) svcList.AddRange(DeepServices);
        if (extreme) svcList.AddRange(ExtremeServices);
        foreach (var svc in svcList.Distinct())
        {
            try
            {
                if (!Sys.Run("sc", "query " + svc).Contains("RUNNING")) continue;
                _state.Add("svc|" + svc);
                Sys.Run("sc", "stop " + svc);
                log.Add("Servis durduruldu: " + svc);
            }
            catch { }
        }

        // 3) Game Bar kaydı kapalı, Oyun Modu açık
        foreach (var t in (deep || extreme) ? BaseReg.Concat(DeepReg) : BaseReg)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(t.key))
                {
                    object v = k?.GetValue(t.name);
                    _state.Add($"reg|{t.key}|{t.name}|{(v is int i ? i.ToString() : "null")}");
                }
                using (var k2 = Registry.CurrentUser.CreateSubKey(t.key))
                    k2.SetValue(t.name, t.value, RegistryValueKind.DWord);
            }
            catch { }
        }
        log.Add(deep ? "Game Bar kaydı, şeffaflık ve bildirimler kapatıldı; Windows Oyun Modu açık." : "Game Bar kaydı kapatıldı, Windows Oyun Modu açık.");

        // 4) Zamanlayıcı çözünürlüğü 0,5 ms (etkisi Windows sürümüne göre değişir)
        try
        {
            NtSetTimerResolution(5000, true, out _);
            _state.Add("timer|1");
            log.Add("Zamanlayıcı çözünürlüğü: 0,5 ms");
        }
        catch { }

        try
        {
            Directory.CreateDirectory(Booster.DataDir);
            File.WriteAllLines(StateFile, _state);
        }
        catch { }
        return log;
    }

    public List<string> Revert()
    {
        if (!Active) return new List<string>();
        Active = false;
        var log = Undo(_state);
        _state.Clear();
        try { File.Delete(StateFile); } catch { }
        return log;
    }

    // Önceki oturum çöktüyse ayarları geri al
    public static void RecoverIfNeeded()
    {
        try
        {
            if (!File.Exists(StateFile)) return;
            Undo(File.ReadAllLines(StateFile));
            File.Delete(StateFile);
        }
        catch { }
    }

    private static List<string> Undo(IEnumerable<string> lines)
    {
        var log = new List<string>();
        foreach (var line in lines)
        {
            try
            {
                var p = line.Split('|');
                switch (p[0])
                {
                    case "scheme":
                        Sys.Run("powercfg", "/setactive " + p[1]);
                        log.Add("Güç planı eski haline döndü.");
                        break;
                    case "dup":
                        Sys.Run("powercfg", "/delete " + p[1]);
                        break;
                    case "svc":
                        Sys.Run("sc", "start " + p[1]);
                        log.Add("Servis geri başlatıldı: " + p[1]);
                        break;
                    case "reg":
                        if (p[3] == "null")
                        {
                            using var k = Registry.CurrentUser.OpenSubKey(p[1], true);
                            k?.DeleteValue(p[2], false);
                        }
                        else
                        {
                            using var k = Registry.CurrentUser.CreateSubKey(p[1]);
                            k.SetValue(p[2], int.Parse(p[3]), RegistryValueKind.DWord);
                        }
                        break;
                    case "timer":
                        NtSetTimerResolution(5000, false, out _);
                        break;
                }
            }
            catch { }
        }
        return log;
    }
}

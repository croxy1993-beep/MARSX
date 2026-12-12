using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MarsX;

public partial class MainWindow : Window
{
    private readonly Booster _boost = new();
    private readonly Tweaks _tweaks = new();
    private readonly Sensors _sensors = new();
    private readonly MemoryCleaner _cleaner = new();
    private readonly GpuMonitor _gpuMon = new();
    private readonly LiveFps _live = new();
    private OverlayWindow _overlay;
    private volatile GpuStats _gpuStats;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private HashSet<string> _games = Booster.LoadGames();

    private bool _armed, _manual, _busy, _scanning, _userReverted, _gpuBusy, _perfBusy, _cleanBusy, _loadingUi, _gpuReadBusy, _liveBusy, _activePurge = true;
    private int _n;
    private double _gpu = -1, _cpu, _ram;
    private string _gameName; // çalışan oyunun adı, yoksa null

    // Oturum raporu
    private DateTime _sessionStart;
    private double _sumCpu, _sumRam;
    private int _ticks;

    // FPS ölçümü
    private PerfResult _before, _after;

    public MainWindow()
    {
        InitializeComponent();
        _timer.Tick += Tick;
        // games.txt düzenlenip geri dönülünce liste yenilensin
        Activated += (s, e) => _games = Booster.LoadGames();
    }

    private static Brush B(string hex) => (Brush)new BrushConverter().ConvertFromString(hex);

    private void Log(string msg)
    {
        LogList.Items.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {msg}");
        while (LogList.Items.Count > 80) LogList.Items.RemoveAt(LogList.Items.Count - 1);
    }

    // Çubuklar yumuşakça dolsun
    private static void SetBar(RangeBase bar, double v) =>
        bar.BeginAnimation(RangeBase.ValueProperty, new DoubleAnimation(v, TimeSpan.FromMilliseconds(500)));

    // ---------- Pencere ----------
    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        VersionText.Text = "v" + Updater.Current.ToString(3);
        LoadSettingsUi();
        _timer.Start();
        Log("MARSX hazır.");
        if (AppSettings.Current.AutoArm) SetArmed(true);

        await RunScan();     // her açılışta tarama
        await RunHealth();   // sağlık kontrolü
        await AutoUpdate();  // yeni sürüm varsa kendini günceller
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        // Çıkışta tüm sistem ayarları eski haline dönsün
        if (_boost.Active) _boost.Revert(RestoreChk.IsChecked == true);
        if (_tweaks.Active) _tweaks.Revert();
        _live.Stop();
        _overlay?.Close();
    }

    private void TitleBar_Down(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) DragMove();
    }

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    // ---------- Sekmeler ----------
    private void TabMain_Click(object sender, RoutedEventArgs e) => ShowTab(0);
    private void TabTools_Click(object sender, RoutedEventArgs e) => ShowTab(1);
    private void TabSettings_Click(object sender, RoutedEventArgs e) => ShowTab(2);

    private void ShowTab(int i)
    {
        PageMain.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
        PageTools.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = i == 2 ? Visibility.Visible : Visibility.Collapsed;
        TabMain.Style = (Style)FindResource(i == 0 ? "RedBtn" : "GhostBtn");
        TabTools.Style = (Style)FindResource(i == 1 ? "RedBtn" : "GhostBtn");
        TabSettings.Style = (Style)FindResource(i == 2 ? "RedBtn" : "GhostBtn");
    }

    // ---------- GPU ayrıntısı ve overlay ----------
    private void ShowGpuInfo()
    {
        var g = _gpuStats;
        if (g == null || g.Temp < 0) return;
        var parts = new List<string> { $"GPU {g.Temp:0}°C" };
        if (g.Clock > 0) parts.Add(g.MaxClock > 0 ? $"{g.Clock:0}/{g.MaxClock:0} MHz" : $"{g.Clock:0} MHz");
        if (g.Power > 0) parts.Add($"{g.Power:0} W");
        if (g.Throttle.Length > 0) parts.Add("⚠ " + g.Throttle);
        GpuInfo.Text = string.Join("  ·  ", parts);
    }

    private void OverlayChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingUi) return;
        AppSettings.Current.OverlayEnabled = OverlayChk.IsChecked == true;
        AppSettings.Current.Save();
    }

    private async void HandleOverlay()
    {
        bool want = AppSettings.Current.OverlayEnabled && _gameName != null;
        if (!want)
        {
            if (_overlay != null && _overlay.IsVisible) _overlay.Hide();
            if (_live.Running) _live.Stop();
            return;
        }

        if (_overlay == null) _overlay = new OverlayWindow();
        if (!_overlay.IsVisible) _overlay.Show();

        if (!_live.Running && !_liveBusy)
        {
            _liveBusy = true;
            string gname = _gameName;
            try { if (gname != null && await Perf.EnsureToolAsync()) _live.Start(gname); }
            finally { _liveBusy = false; }
        }
        var (fps, low) = _live.Snapshot();
        _overlay.UpdateStats(fps, low, _cpu, _gpuStats);
    }

    // ---------- Oyun profilleri ----------
    private void ProfGame_LostFocus(object sender, RoutedEventArgs e)
    {
        var pr = AppSettings.Current.GetProfile(ProfGame.Text.Trim());
        if (pr == null) return;
        ProfAggr.IsChecked = pr.Aggressive;
        ProfDeep.IsChecked = pr.DeepTweaks;
        ProfPurge.IsChecked = pr.PurgeStandby;
    }

    private void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        string name = ProfGame.Text.Trim().Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
        if (name.Length == 0) { SettingsHint.Text = "Önce oyunun süreç adını yaz (örn. VALORANT-Win64-Shipping)."; return; }

        var st = AppSettings.Current;
        string old = st.Profiles.Keys.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
        if (old != null) st.Profiles.Remove(old);
        st.Profiles[name] = new GameProfile
        {
            Aggressive = ProfAggr.IsChecked == true,
            DeepTweaks = ProfDeep.IsChecked == true,
            PurgeStandby = ProfPurge.IsChecked == true
        };
        st.Save();
        SettingsHint.Text = $"{name} için profil kaydedildi.";
        Log($"Profil kaydedildi: {name}");
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        string name = ProfGame.Text.Trim().Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
        var st = AppSettings.Current;
        string old = st.Profiles.Keys.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
        if (old == null) { SettingsHint.Text = "Bu oyun için profil yok."; return; }
        st.Profiles.Remove(old);
        st.Save();
        SettingsHint.Text = $"{old} profili silindi.";
    }

    // ---------- Ayarlar ----------
    private void LoadSettingsUi()
    {
        _loadingUi = true;
        var st = AppSettings.Current;
        Aggressive.IsChecked = st.Aggressive;
        RestoreChk.IsChecked = st.RestoreApps;
        SetStartup.IsChecked = st.StartWithWindows;
        SetAutoArm.IsChecked = st.AutoArm;
        SetDeep.IsChecked = st.DeepTweaks;
        SetPurge.IsChecked = st.PurgeStandby;
        OverlayChk.IsChecked = st.OverlayEnabled;
        try { Booster.LoadGames(); GamesBox.Text = File.ReadAllText(Booster.GamesFile); } catch { }
        KillBox.Text = st.ExtraKill;
        SafeBox.Text = st.ExtraSafe;
        _loadingUi = false;
    }

    // Ana sayfadaki iki onay kutusu
    private void OptChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingUi) return;
        AppSettings.Current.Aggressive = Aggressive.IsChecked == true;
        AppSettings.Current.RestoreApps = RestoreChk.IsChecked == true;
        AppSettings.Current.Save();
    }

    // Ayarlar sayfasındaki onay kutuları (anında kaydedilir)
    private async void SettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingUi) return;
        var st = AppSettings.Current;
        bool startupChanged = st.StartWithWindows != (SetStartup.IsChecked == true);
        st.StartWithWindows = SetStartup.IsChecked == true;
        st.AutoArm = SetAutoArm.IsChecked == true;
        st.DeepTweaks = SetDeep.IsChecked == true;
        st.PurgeStandby = SetPurge.IsChecked == true;
        st.Save();
        if (startupChanged)
        {
            bool on = st.StartWithWindows;
            await Task.Run(() => Startup.Set(on));
            Log(on ? "Windows ile başlatma açıldı." : "Windows ile başlatma kapatıldı.");
        }
        SettingsHint.Text = "Kaydedildi.";
    }

    private void SaveLists_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            File.WriteAllText(Booster.GamesFile, GamesBox.Text);
            _games = Booster.LoadGames();
            AppSettings.Current.ExtraKill = KillBox.Text;
            AppSettings.Current.ExtraSafe = SafeBox.Text;
            AppSettings.Current.Save();
            SettingsHint.Text = "Listeler kaydedildi, bir sonraki oyunda geçerli.";
            Log("Ayarlar kaydedildi.");
        }
        catch (Exception ex) { SettingsHint.Text = "Kaydedilemedi: " + ex.Message; }
    }

    private async void ListRunning_Click(object sender, RoutedEventArgs e)
    {
        SettingsHint.Text = "Çalışan uygulamalar taranıyor…";
        var items = await Task.Run(() =>
        {
            int session = Process.GetCurrentProcess().SessionId;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var agg = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string n = p.ProcessName;
                    if (p.SessionId != session || Booster.IsSafeName(n)) continue;
                    string path = null;
                    try { path = p.MainModule?.FileName; } catch { }
                    if (path == null || path.StartsWith(win, StringComparison.OrdinalIgnoreCase)) continue;
                    agg[n] = agg.TryGetValue(n, out long cur) ? cur + p.WorkingSet64 : p.WorkingSet64;
                }
                catch { }
                finally { p.Dispose(); }
            }
            return agg.Where(kv => kv.Value >= 30L * 1024 * 1024)
                      .OrderByDescending(kv => kv.Value)
                      .Take(40)
                      .Select(kv => new KeyValuePair<string, long>(kv.Key, kv.Value / 1048576))
                      .ToList();
        });

        RunningList.Items.Clear();
        foreach (var kv in items)
            RunningList.Items.Add(new ListBoxItem { Content = $"{kv.Key}  ·  {kv.Value} MB", Tag = kv.Key });
        SettingsHint.Text = "Kapatmak istediğine çift tıkla, listeye eklenir. Sonra KAYDET.";
    }

    private void RunningList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RunningList.SelectedItem is ListBoxItem it && it.Tag is string name)
        {
            var cur = KillBox.Text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            if (!cur.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                cur.Add(name);
                KillBox.Text = string.Join("\r\n", cur);
                SettingsHint.Text = $"{name} eklendi. KAYDET'e bas.";
            }
        }
    }

    // BIOS'u MARSX değiştirmez; rehber verir ve istersen BIOS ekranına yeniden başlatır
    private void BiosBtn_Click(object sender, RoutedEventArgs e)
    {
        const string guide =
            "BIOS AYARLARI İÇİN REHBER (MARSX bunları senin yerine DEĞİŞTİRMEZ)\n\n" +
            "1) RAM: XMP / DOCP / EXPO profilini aç. RAM'in etiketindeki hızda çalışır.\n" +
            "2) Resizable BAR: 'Above 4G Decoding' ve 'Re-Size BAR Support' açık olsun (ekran kartına göre kazanç değişir).\n" +
            "3) CPU Boost / Turbo (Precision Boost) açık kalsın, güç tasarrufu ayarlarına (C-State) dokunma.\n" +
            "4) PCIe yuvasını 'Auto' bırak. Kart x16 hızında çalışmalı.\n" +
            "5) Emin olmadığın ayara dokunma, voltaj ve overclock ayarlarına dokunma.\n\n" +
            "BIOS ekranına şimdi yeniden başlatılsın mı? Açık işlerini önce kaydet.";

        if (MessageBox.Show(guide, "MARSX · BIOS Rehberi", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;

        var ok = MessageBox.Show(
            "BIOS'ta yapacağın değişiklikler tamamen senin sorumluluğundadır. Yanlış ayar sistemin açılmamasına yol açabilir; MARSX BIOS ayarlarını değiştirmez ve sonuçlarından sorumlu tutulamaz.\n\n" +
            "Bunu anladığını ve devam etmek istediğini onaylıyor musun?",
            "MARSX · Onay", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (ok != MessageBoxResult.Yes) return;

        try { Process.Start(new ProcessStartInfo("shutdown", "/r /fw /t 5") { CreateNoWindow = true, UseShellExecute = false }); }
        catch (Exception ex) { SettingsHint.Text = "Yeniden başlatılamadı: " + ex.Message; }
    }

    // ---------- Otomatik güncelleme ----------
    private async Task AutoUpdate()
    {
        var info = await Updater.CheckAsync();
        if (info == null || info.Latest <= Updater.Current) { Log("Sürüm güncel."); return; }

        Log($"Yeni sürüm bulundu: {info.Tag}. İndiriliyor…");
        StatusText.Text = $"Güncelleniyor · {info.Tag}";
        if (await Updater.ApplyAsync(info))
        {
            Log("Güncelleme hazır, MARSX yeniden başlıyor…");
            Application.Current.Shutdown();
        }
        else Log("Güncelleme indirilemedi, sonra tekrar denenecek.");
    }

    // ---------- Tarama ----------
    private async void ScanBtn_Click(object sender, RoutedEventArgs e) => await RunScan();

    private async Task RunScan()
    {
        if (_scanning) return;
        _scanning = true;
        ScanBtn.IsEnabled = false;
        ScanText.Text = "TARANIYOR…";
        VLead.Text = "Donanım analiz ediliyor…";
        VRest.Text = "";
        try
        {
            var r = await Task.Run(() => Scanner.Run());
            CpuText.Text = $"{r.Cpu}  ({r.Cores} çekirdek / {r.Threads} thread)";
            GpuText.Text = r.Gpu;
            RamText.Text = $"{r.RamGb} GB";
            DiskText.Text = r.Disk;
            ScoreText.Text = r.Score.ToString();

            // "Mükemmel: ..." -> kırmızı kalın başlık + normal devam
            int i = r.Verdict.IndexOf(':');
            VLead.Text = i > 0 ? r.Verdict.Substring(0, i) + "!" : r.Verdict;
            VRest.Text = i > 0 ? r.Verdict.Substring(i + 1) : "";
            AdviceText.Text = r.Advice;

            ScoreGauge.BeginAnimation(Gauge.ValueProperty, new DoubleAnimation(0, r.Score, TimeSpan.FromSeconds(1.2))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
            Log($"Tarama bitti: {r.Score}/100");
        }
        catch (Exception ex)
        {
            VLead.Text = "Tarama başarısız: " + ex.Message;
        }
        finally
        {
            ScanBtn.IsEnabled = true;
            ScanText.Text = "SİSTEMİ TARA";
            _scanning = false;
        }
    }

    // ---------- Sağlık kontrolü ----------
    private async void HealthBtn_Click(object sender, RoutedEventArgs e) => await RunHealth();

    private async Task RunHealth()
    {
        try
        {
            var list = await Task.Run(() => Health.Run());
            HealthList.Items.Clear();
            foreach (var (ok, text) in list)
            {
                HealthList.Items.Add(new TextBlock
                {
                    Text = (ok ? "✔  " : "⚠  ") + text,
                    Foreground = B(ok ? "#7FE3A5" : "#FFB84D"),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13,
                    Margin = new Thickness(0, 0, 0, 8)
                });
            }
        }
        catch (Exception ex) { Log("Sağlık kontrolü hatası: " + ex.Message); }
    }

    // ---------- FPS ölçümü ----------
    private async void PerfBefore_Click(object sender, RoutedEventArgs e) => await Measure(true);
    private async void PerfAfter_Click(object sender, RoutedEventArgs e) => await Measure(false);

    private async Task Measure(bool before)
    {
        if (_perfBusy) return;
        if (_gameName == null) { PerfHint.Text = "Önce oyunu aç, oyun çalışırken ölç."; return; }
        if (before && _boost.Active) { PerfHint.Text = "'Önce' ölçümü için oyun modu kapalı olmalı. Oyun Modu sekmesinden GERİ AL'a bas."; return; }
        if (!before && !_boost.Active) { PerfHint.Text = "'Sonra' ölçümü için önce oyun modunu aç (ŞİMDİ OPTİMİZE ET)."; return; }

        _perfBusy = true;
        PerfBeforeBtn.IsEnabled = false;
        PerfAfterBtn.IsEnabled = false;
        string name = _gameName;
        try
        {
            PerfHint.Text = "PresentMon hazırlanıyor…";
            if (!await Perf.EnsureToolAsync()) { PerfHint.Text = "PresentMon indirilemedi. İnternet bağlantısını kontrol et."; return; }

            PerfHint.Text = "Ölçülüyor… 30 saniye oyunda kal ve normal oyna.";
            var r = await Perf.CaptureAsync(name, 30);
            if (r == null) { PerfHint.Text = "Veri alınamadı. Oyun ekranda ve açık olmalı."; return; }

            if (before) _before = r; else _after = r;
            ShowPerf();
            PerfHint.Text = "Ölçüm bitti.";
            Log($"{(before ? "Önce" : "Sonra")} ölçümü: {r}");
        }
        catch (Exception ex) { PerfHint.Text = "Ölçüm hatası: " + ex.Message; }
        finally
        {
            _perfBusy = false;
            PerfBeforeBtn.IsEnabled = true;
            PerfAfterBtn.IsEnabled = true;
        }
    }

    private void ShowPerf()
    {
        PerfBefore.Text = "Önce:  " + (_before?.ToString() ?? "—");
        PerfAfter.Text = "Sonra: " + (_after?.ToString() ?? "—");
        if (_before != null && _after != null && _before.AvgFps > 0 && _before.Low1Fps > 0)
        {
            double avg = (_after.AvgFps / _before.AvgFps - 1) * 100;
            double low = (_after.Low1Fps / _before.Low1Fps - 1) * 100;
            PerfDelta.Text = $"Fark: ortalama {avg:+0.#;-0.#}% · %1 low {low:+0.#;-0.#}%";
            PerfDelta.Foreground = B(avg >= 0 ? "#3DDC84" : "#FF6B75");
        }
    }

    // ---------- Canlı izleme ----------
    private void Tick(object sender, EventArgs e)
    {
        _cpu = _sensors.Cpu();
        var (ramPct, used, total) = Sensors.RamInfo();
        _ram = ramPct;

        // GPU sayaçları arka planda okunur, arayüz takılmaz
        if (_n % 2 == 0 && !_gpuBusy)
        {
            _gpuBusy = true;
            _ = Task.Run(() => { try { _gpu = _sensors.Gpu(); } finally { _gpuBusy = false; } });
        }

        SetBar(CpuBar, _cpu);
        CpuVal.Text = $"%{_cpu:0}";
        SetBar(RamBar, _ram);
        RamVal.Text = $"%{_ram:0}  ({used:0.0}/{total:0.0} GB)";
        if (_gpu >= 0) { SetBar(GpuBar, _gpu); GpuVal.Text = $"%{_gpu:0}"; }
        else GpuVal.Text = "—";

        if (_boost.Active) { _sumCpu += _cpu; _sumRam += _ram; _ticks++; }

        // GPU ayrıntısı (nvidia-smi): pencere açıkken ya da oyun varken, arka planda
        if (_n % 3 == 0 && !_gpuReadBusy && (WindowState != WindowState.Minimized || _gameName != null))
        {
            _gpuReadBusy = true;
            _ = Task.Run(() =>
            {
                try { var g = _gpuMon.Read(); if (g != null) _gpuStats = g; }
                finally { _gpuReadBusy = false; }
            });
        }
        ShowGpuInfo();
        HandleOverlay();

        // RAM temizleyici: oyun modu açıkken, boş bellek bittiğinde bekleme listesini boşaltır
        if (_boost.Active && _activePurge && _n % 5 == 0 && !_cleanBusy)
        {
            _cleanBusy = true;
            _ = Task.Run(() =>
            {
                try
                {
                    string msg = _cleaner.TryClean();
                    if (msg != null) Dispatcher.Invoke(() => Log(msg));
                }
                finally { _cleanBusy = false; }
            });
        }

        if (++_n % 2 == 0 && !_busy) CheckGame();
        UpdateBottleneck();
    }

    private void UpdateBottleneck()
    {
        if (_gameName == null && !_boost.Active)
        {
            BottleText.Text = "Oyun bekleniyor… Darboğaz analizi oyun çalışırken yapılır.";
            return;
        }
        var gs = _gpuStats;
        if (gs != null && gs.Throttle == "Isı sınırı")
            BottleText.Text = $"⚠ Ekran kartı ısıdan yavaşlıyor ({gs.Temp:0}°C). Kasa havalandırmasını ve fan eğrisini kontrol et.";
        else if (_cpu >= 90 && (_gpu < 0 || _gpu < 75))
            BottleText.Text = $"⚠ İşlemci darboğazı: CPU %{_cpu:0} dolu, GPU boşta. FPS'i işlemci sınırlıyor.";
        else if (_gpu >= 95)
            BottleText.Text = "GPU sınırında çalışıyor. Bu normal; FPS artışı için grafik ayarlarını düşür.";
        else if (_ram >= 90)
            BottleText.Text = $"⚠ RAM darboğazı: %{_ram:0} dolu. Arka plan uygulamalarını kapat.";
        else
            BottleText.Text = "✔ Belirgin bir darboğaz yok.";
    }

    // ---------- Oyun modu ----------
    private async void CheckGame()
    {
        if (_busy) return;
        Process g = null;
        try { g = await Task.Run(() => Booster.FindGame(_games)); } catch { }

        string gn = null;
        try { gn = g?.ProcessName; } catch { }
        _gameName = gn;
        bool running = gn != null;
        if (!running) _userReverted = false;

        if (running) StatusText.Text = _boost.Active ? $"OYUN MODU AKTİF · {gn}" : $"Oyun algılandı: {gn}";
        else if (!_boost.Active) StatusText.Text = _armed ? "Oyun bekleniyor…" : "Otomatik mod kapalı";

        try
        {
            if (_armed && running && !_boost.Active && !_userReverted) await DoBoost(g, gn);
            else if (!running && _boost.Active && !_manual) await DoRevert();
        }
        finally { g?.Dispose(); }
    }

    private async Task DoBoost(Process g, string gn)
    {
        _busy = true;
        var prof = AppSettings.Current.GetProfile(gn);   // oyuna özel profil varsa o geçerli
        bool aggr = prof != null ? prof.Aggressive : (Aggressive.IsChecked == true);
        bool deep = prof != null ? prof.DeepTweaks : AppSettings.Current.DeepTweaks;
        _activePurge = prof != null ? prof.PurgeStandby : AppSettings.Current.PurgeStandby;
        if (prof != null) Log($"Profil uygulanıyor: {gn}");
        try
        {
            _sessionStart = DateTime.Now;
            _sumCpu = 0; _sumRam = 0; _ticks = 0;

            var lines = await Task.Run(() =>
            {
                var l = _tweaks.Apply(deep);                   // güç planı, servisler, Game Bar, zamanlayıcı
                l.AddRange(_boost.Apply(g, aggr, _games));      // öncelik, kapatma, RAM
                return l;
            });
            foreach (var l in lines) Log(l);
            BoostText.Text = "GERİ AL";
            StatusText.Text = gn != null ? $"OYUN MODU AKTİF · {gn}" : "OYUN MODU AKTİF";
        }
        catch (Exception ex) { Log("Hata: " + ex.Message); }
        finally { _busy = false; }
    }

    private async Task DoRevert()
    {
        _busy = true;
        bool reopen = RestoreChk.IsChecked == true;
        try
        {
            // Rapor, ayarlar geri alınmadan önce hazırlanır
            string report = null;
            if (_ticks > 0)
            {
                var d = DateTime.Now - _sessionStart;
                report = $"Oturum raporu: {(int)d.TotalMinutes} dk {d.Seconds} sn · ort. CPU %{_sumCpu / _ticks:0} · ort. RAM %{_sumRam / _ticks:0} · " +
                         $"{_boost.LastKilled} uygulama kapatıldı, {_boost.LastLowered} düşük önceliğe alındı, ~{_boost.LastFreedMb} MB RAM serbest kaldı.";
            }

            var lines = await Task.Run(() =>
            {
                var l = _boost.Revert(reopen);
                l.AddRange(_tweaks.Revert());
                return l;
            });
            foreach (var l in lines) Log(l);
            if (report != null) Log(report);

            BoostText.Text = "ŞİMDİ OPTİMİZE ET";
            StatusText.Text = _armed ? "Oyun bekleniyor…" : "Otomatik mod kapalı";
        }
        catch (Exception ex) { Log("Hata: " + ex.Message); }
        finally { _busy = false; }
    }

    private void ArmBtn_Click(object sender, RoutedEventArgs e) => SetArmed(!_armed);

    private void SetArmed(bool on)
    {
        _armed = on;
        ArmText.Text = _armed ? "OTOMATİK MOD: AÇIK" : "OTOMATİK MODU AÇ";
        if (_armed) ArmBtn.Background = B("#1F8A4C");
        else ArmBtn.ClearValue(Control.BackgroundProperty); // stilin kırmızı gradyanına dön
        if (!_boost.Active) StatusText.Text = _armed ? "Oyun bekleniyor…" : "Otomatik mod kapalı";
        Log(_armed ? "Otomatik mod açıldı: oyun açılınca devreye girecek." : "Otomatik mod kapatıldı.");
    }

    private async void BoostBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_boost.Active)
        {
            _manual = false;
            _userReverted = true; // otomatik mod aynı oyunda tekrar devreye girmesin
            await DoRevert();
        }
        else
        {
            _manual = true;
            Process g = null;
            try { g = await Task.Run(() => Booster.FindGame(_games)); } catch { }
            string gn = null;
            try { gn = g?.ProcessName; } catch { }
            try { await DoBoost(g, gn); }
            finally { g?.Dispose(); }
        }
    }

    private void GamesBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Booster.LoadGames(); // dosya yoksa oluştur
            Process.Start(new ProcessStartInfo("notepad.exe", "\"" + Booster.GamesFile + "\"") { UseShellExecute = true });
            Log("Oyun listesi açıldı. Süreç adlarını .exe olmadan ekle.");
        }
        catch (Exception ex) { Log("Liste açılamadı: " + ex.Message); }
    }
}

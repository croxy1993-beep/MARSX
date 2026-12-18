using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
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

    // Takılma analizi
    private readonly List<(DateTime t, double cpu, double ram, double gpu, double disk, string thr)> _ctx = new();
    private readonly Dictionary<string, int> _stutter = new();
    private int _stutterTotal;
    private string _prevGame;
    private double _disk;
    private bool _stutterSeen;

    // Bildirim ve genel kısayol (Ctrl+Alt+M)
    private DispatcherTimer _toastTimer;
    private bool _hotkeyOk;
    private const int HotkeyId = 0x4D58;
    private const int PanicId = 0x4D59;
    private bool _panicOk;
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    private readonly List<string> _logPlain = new();
    private List<CfgTarget> _cfgTargets = new();
    private string _customCfg;
    private bool _compareRunning, _compareDone;
    private volatile GpuStats _gpuStats;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private HashSet<string> _games = Booster.LoadGames();

    private bool _armed, _manual, _busy, _scanning, _userReverted, _gpuBusy, _perfBusy, _cleanBusy, _loadingUi, _gpuReadBusy, _liveBusy, _activePurge = true, _proBusy;
    private readonly ProBalance _pro = new();
    private int _gamePid = -1;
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

    // Kayıt: renkli satırlar (bilgi / başarılı / işlem / uyarı / hata / rapor)
    private void Log(string msg, string level = null)
    {
        level ??= LevelOf(msg);
        _logPlain.Add($"[{DateTime.Now:HH:mm:ss}] {msg}");
        if (_logPlain.Count > 400) _logPlain.RemoveAt(0);

        LogList.Items.Insert(0, MakeLogRow(msg, level));
        while (LogList.Items.Count > 150) LogList.Items.RemoveAt(LogList.Items.Count - 1);
        LogCount.Text = $"{LogList.Items.Count} kayıt";
    }

    private static string LevelOf(string m)
    {
        string l = m.ToLowerInvariant();
        if (l.StartsWith("hata") || l.Contains("başarısız") || l.Contains("indirilemedi") || l.Contains("açılamadı") || l.Contains("kaydedilemedi")) return "error";
        if (m.Contains("⚠") || l.Contains("ayarlanamadı") || l.Contains("atlandı")) return "warn";
        if (l.StartsWith("oturum raporu") || (l.StartsWith("otomatik karşılaştırma:") && l.Contains("→"))) return "report";
        if (l.StartsWith("kapatıldı") || l.StartsWith("servis") || l.StartsWith("güç planı") || l.StartsWith("oyun önceliği")
            || l.Contains("düşük önceliğe") || l.StartsWith("zamanlayıcı") || l.StartsWith("game bar") || l.StartsWith("ram temizlendi")
            || l.Contains("serbest bırakıldı") || l.StartsWith("yeniden açıldı") || l.StartsWith("profil uygulanıyor")) return "action";
        if (l.Contains("hazır") || l.Contains("bitti") || l.Contains("kaydedildi") || l.Contains("güncel") || l.Contains("açıldı")
            || l.Contains("kapandı") || l.Contains("geri yüklendi") || l.Contains("değiştirildi")) return "ok";
        return "info";
    }

    private UIElement MakeLogRow(string msg, string level)
    {
        string accent = level switch
        {
            "error" => "#FF4D5A", "warn" => "#FFB84D", "ok" => "#3DDC84",
            "action" => "#FF2D3A", "report" => "#6EA8FF", _ => "#5A4A4F"
        };
        string bg = level switch
        {
            "error" => "#22FF4D5A", "warn" => "#1FFFB84D", "report" => "#226EA8FF", _ => "#0DFFFFFF"
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var bar = new Border { Background = B(accent), CornerRadius = new CornerRadius(2) };
        var time = new TextBlock
        {
            Text = DateTime.Now.ToString("HH:mm:ss"),
            Foreground = B("#6E5A5F"),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 11.5,
            Margin = new Thickness(10, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Top
        };
        var text = new TextBlock
        {
            Text = msg,
            Foreground = B(level == "info" ? "#B8A9AD" : "#EDE6E8"),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            FontWeight = level == "report" ? FontWeights.SemiBold : FontWeights.Normal
        };
        Grid.SetColumn(time, 1);
        Grid.SetColumn(text, 2);
        grid.Children.Add(bar);
        grid.Children.Add(time);
        grid.Children.Add(text);

        return new Border
        {
            Background = B(bg),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(0, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 4),
            Child = grid
        };
    }

    private void LogClear_Click(object sender, RoutedEventArgs e)
    {
        LogList.Items.Clear();
        _logPlain.Clear();
        LogCount.Text = "0 kayıt";
    }

    private void LogCopy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(string.Join("\r\n", _logPlain));
            Log("Kayıt panoya kopyalandı.", "ok");
        }
        catch { Log("Pano kullanılamadı.", "warn"); }
    }

    // Halka göstergeler yumuşakça dolsun
    private static void SetRing(Gauge ring, double v) =>
        ring.BeginAnimation(Gauge.ValueProperty, new DoubleAnimation(Math.Max(0, Math.Min(100, v)), TimeSpan.FromMilliseconds(500)));

    // Çubuklar yumuşakça dolsun
    private static void SetBar(RangeBase bar, double v) =>
        bar.BeginAnimation(RangeBase.ValueProperty, new DoubleAnimation(v, TimeSpan.FromMilliseconds(500)));

    // ---------- Pencere ----------
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var h = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(h)?.AddHook(WndProc);
            _hotkeyOk = RegisterHotKey(h, HotkeyId, 0x0003, 0x4D); // Ctrl+Alt+M
            _panicOk = RegisterHotKey(h, PanicId, 0x0007, 0x4D);   // Ctrl+Alt+Shift+M (panik)
        }
        catch { }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0312 && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            Toast("Ctrl+Alt+M · oyun modu değiştiriliyor…", "ok");
            BoostBtn_Click(this, new RoutedEventArgs());
        }
        else if (msg == 0x0312 && wParam.ToInt32() == PanicId)
        {
            handled = true;
            Panic();
        }
        return IntPtr.Zero;
    }

    // Panik tuşu: geçici tüm ayarları geri alır, otomatik modu kapatır
    private async void Panic()
    {
        SetArmed(false);
        _manual = false;
        _userReverted = true;
        if (_boost.Active || _tweaks.Active)
        {
            if (!_busy) await DoRevert();
            else Log("Panik: işlem sürüyor, bitince tekrar bas.", "warn");
        }
        _live.Stop();
        _overlay?.Hide();
        Toast("PANİK: geçici ayarlar geri alındı, otomatik mod kapandı.", "warn");
        Log("Panik tuşu: geçici ayarlar geri alındı, otomatik mod kapatıldı.", "warn");
    }

    // Köşede kısa süre görünen bildirim kartı
    private void Toast(string msg, string level = "ok")
    {
        ToastText.Text = msg;
        ToastBox.BorderBrush = B(level == "error" ? "#FF4D5A" : level == "warn" ? "#FFB84D" : "#3DDC84");
        ToastBox.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _toastTimer.Tick += (s, a) =>
        {
            _toastTimer.Stop();
            ToastBox.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(300)));
        };
        _toastTimer.Start();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        VersionText.Text = "v" + Updater.Current.ToString(3);
        LoadSettingsUi();
        _timer.Start();
        Log("MARSX hazır.");
        if (_hotkeyOk) Log("Kısayol: Ctrl+Alt+M oyun modunu açar/kapatır.", "info");
        if (_panicOk) Log("Panik tuşu: Ctrl+Alt+Shift+M her şeyi geri alır.", "info");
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
        _pro.RestoreAll();
        _live.Stop();
        _overlay?.Close();
        try { var hh = new WindowInteropHelper(this).Handle; UnregisterHotKey(hh, HotkeyId); UnregisterHotKey(hh, PanicId); } catch { }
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
    private void TabCfg_Click(object sender, RoutedEventArgs e) { ShowTab(3); if (CfgGames.Items.Count == 0) RefreshCfgList(); }
    private void TabDeep_Click(object sender, RoutedEventArgs e) => ShowTab(4);

    private void ShowTab(int i)
    {
        PageMain.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
        PageTools.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = i == 2 ? Visibility.Visible : Visibility.Collapsed;
        PageCfg.Visibility = i == 3 ? Visibility.Visible : Visibility.Collapsed;
        PageDeep.Visibility = i == 4 ? Visibility.Visible : Visibility.Collapsed;
        TabMain.Style = (Style)FindResource(i == 0 ? "NavBtnOn" : "NavBtn");
        TabTools.Style = (Style)FindResource(i == 1 ? "NavBtnOn" : "NavBtn");
        TabSettings.Style = (Style)FindResource(i == 2 ? "NavBtnOn" : "NavBtn");
        TabCfg.Style = (Style)FindResource(i == 3 ? "NavBtnOn" : "NavBtn");
        TabDeep.Style = (Style)FindResource(i == 4 ? "NavBtnOn" : "NavBtn");

        // Sayfa geçişi: yumuşak solma + sağdan kayma
        FrameworkElement page = i == 0 ? PageMain : i == 1 ? PageTools : i == 2 ? PageSettings : i == 3 ? PageCfg : PageDeep;
        var shift = new TranslateTransform(18, 0);
        page.RenderTransform = shift;
        page.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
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
        bool overlay = AppSettings.Current.OverlayEnabled && _gameName != null;
        bool needLive = (overlay || _compareRunning || AppSettings.Current.StutterAnalysis) && _gameName != null;

        if (!overlay)
        {
            if (_overlay != null && _overlay.IsVisible) _overlay.Hide();
        }
        else
        {
            if (_overlay == null) _overlay = new OverlayWindow();
            if (!_overlay.IsVisible) _overlay.Show();
        }

        if (!needLive)
        {
            if (_live.Running) _live.Stop();
            return;
        }

        if (!_live.Running && !_liveBusy)
        {
            _liveBusy = true;
            string gname = _gameName;
            try { if (gname != null && await Perf.EnsureToolAsync()) _live.Start(gname); }
            finally { _liveBusy = false; }
        }

        if (overlay)
        {
            var (fps, low) = _live.Snapshot();
            _overlay.UpdateStats(fps, low, _cpu, _gpuStats);
        }
    }

    // ---------- Otomatik önce/sonra karşılaştırması ----------
    private static bool IsAlive(string name)
    {
        try
        {
            var ps = Process.GetProcessesByName(name);
            bool alive = ps.Length > 0;
            foreach (var p in ps) p.Dispose();
            return alive;
        }
        catch { return false; }
    }

    // Oyun kareleri üretmeye başlayana kadar bekler (en fazla 60 sn)
    private async Task<bool> WaitForFrames(string name)
    {
        for (int i = 0; i < 60; i++)
        {
            if (!IsAlive(name)) return false;
            var (fps, _) = _live.Snapshot();
            if (fps > 20) return true;
            await Task.Delay(1000);
        }
        return false;
    }

    // Oyun açık kaldığı sürece bekler; oyun kapanırsa false döner
    private async Task<bool> Hold(string name, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            if (!IsAlive(name)) return false;
            await Task.Delay(1000);
        }
        return true;
    }

    // 1) oyun modu kapalıyken ~40 sn ölç, 2) oyun modunu aç, 3) 15 sn bekle, 4) ~40 sn tekrar ölç
    private async Task RunAutoCompare(Process g, string gn)
    {
        _compareRunning = true;
        PerfResult before = null, after = null;
        try
        {
            Log("Otomatik karşılaştırma: oyun modu KAPALIyken ~40 sn ölçülüyor. Oyunda normal oyna.", "info");
            if (!await Perf.EnsureToolAsync())
            {
                Log("PresentMon indirilemedi, karşılaştırma atlandı.", "warn");
                await DoBoost(g, gn);
                return;
            }
            if (!_live.Running) _live.Start(gn);

            if (await WaitForFrames(gn))
            {
                _live.StartRecording();
                if (await Hold(gn, 40)) before = _live.StopRecording(); else _live.StopRecording();
            }
            if (!IsAlive(gn)) return; // oyun kapandı

            await DoBoost(g, gn);

            if (before != null && IsAlive(gn))
            {
                Log("Oyun modu açıldı. Ayarların oturması için 15 sn bekleniyor…", "info");
                if (await Hold(gn, 15))
                {
                    _live.StartRecording();
                    if (await Hold(gn, 40)) after = _live.StopRecording(); else _live.StopRecording();
                }
            }
        }
        catch (Exception ex) { Log("Hata: karşılaştırma · " + ex.Message, "error"); }
        finally
        {
            _compareRunning = false;
            _compareDone = true;
        }

        if (before != null && after != null)
        {
            _before = before; _after = after;
            ShowPerf();
            double avg = (after.AvgFps / before.AvgFps - 1) * 100;
            double low = (after.Low1Fps / before.Low1Fps - 1) * 100;
            Log($"Otomatik karşılaştırma: önce {before.AvgFps:0} FPS (%1 low {before.Low1Fps:0}) → sonra {after.AvgFps:0} FPS (%1 low {after.Low1Fps:0}) · fark ort. {avg:+0.#;-0.#}% · %1 low {low:+0.#;-0.#}%", "report");
            Log("Not: iki ölçüm aynı anda aynı aktivitede değilse sonuç yalnızca fikir verir. Kesin sonuç için ÖLÇÜM sekmesinde aynı yerde ölç.", "info");
        }
        else if (IsAlive(gn))
        {
            Log("Otomatik karşılaştırma tamamlanamadı (yeterli kare toplanamadı).", "warn");
        }
    }

    // ---------- "Neden takıldı?" analizi ----------
    private static string Classify(double cpu, double ram, double gpu, double disk, string thr)
    {
        if (thr == "Isı sınırı") return "ekran kartı ısı yavaşlaması";
        if (ram >= 92) return "RAM dolu";
        if (disk >= 85) return "disk meşgul/yavaş";
        if (cpu >= 95) return "CPU %100";
        if (gpu >= 98) return "GPU sınırı";
        return "belirsiz (oyun içi yükleme, shader ya da ağ olabilir)";
    }

    private void TrackStutter()
    {
        if (!_live.Running) return;
        _stutterSeen = true;
        _ctx.Add((DateTime.UtcNow, _cpu, _ram, _gpu, _disk, _gpuStats?.Throttle ?? ""));
        if (_ctx.Count > 40) _ctx.RemoveAt(0);

        foreach (var spike in _live.DrainSpikes())
        {
            string why = "belirsiz (oyun içi yükleme, shader ya da ağ olabilir)";
            double best = 3.0; // en yakın örnek en fazla 3 sn uzakta olmalı
            foreach (var c in _ctx)
            {
                double d = Math.Abs((c.t - spike).TotalSeconds);
                if (d <= best) { best = d; why = Classify(c.cpu, c.ram, c.gpu, c.disk, c.thr); }
            }
            _stutter[why] = _stutter.TryGetValue(why, out int n) ? n + 1 : 1;
            _stutterTotal++;
        }

        if (_stutterTotal == 0) StutterText.Text = "Takılma analizi: henüz takılma yok.";
        else
        {
            var top = _stutter.OrderByDescending(kv => kv.Value).First();
            StutterText.Text = $"Takılma analizi: {_stutterTotal} takılma · en sık sebep: {top.Key} ({top.Value})";
        }
    }

    private void StutterReport()
    {
        if (_stutterSeen)
        {
            if (_stutterTotal > 0)
                Log($"Takılma raporu ({_prevGame}): {_stutterTotal} takılma. " +
                    string.Join(" · ", _stutter.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}: {kv.Value}")), "report");
            else
                Log($"Takılma raporu ({_prevGame}): belirgin takılma görülmedi.", "ok");
        }
        _stutter.Clear(); _ctx.Clear();
        _stutterTotal = 0; _stutterSeen = false;
        FpsSpark.Clear();
        StutterText.Text = "Takılma analizi: oyun açılınca burada görünür.";
    }

    // ---------- Derin tarama ----------
    private async void DeepScan_Click(object sender, RoutedEventArgs e) => await RunDeepScan();

    private async Task RunDeepScan()
    {
        DeepHint.Text = "Taranıyor… (servisler ve görevler sorgulanıyor, birkaç saniye sürebilir)";
        DeepList.Items.Clear();
        List<DeepItem> items;
        try { items = await Task.Run(() => DeepScan.Scan()); }
        catch (Exception ex) { DeepHint.Text = "Tarama hatası: " + ex.Message; return; }

        string group = null;
        foreach (var it in items)
        {
            if (it.Group != group)
            {
                group = it.Group;
                DeepList.Items.Add(new TextBlock
                {
                    Text = group, Foreground = B("#FF6B75"), FontSize = 12, FontWeight = FontWeights.Bold,
                    Margin = new Thickness(0, DeepList.Items.Count == 0 ? 0 : 14, 0, 6)
                });
            }
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = it.Title, FontSize = 13, Foreground = B("#EDE6E8"), TextWrapping = TextWrapping.Wrap, MaxWidth = 520 });
            content.Children.Add(new TextBlock { Text = it.Detail, FontSize = 11, Foreground = B("#8F7C81"), TextWrapping = TextWrapping.Wrap, MaxWidth = 520 });
            DeepList.Items.Add(new CheckBox
            {
                Style = (Style)FindResource("MarsCheck"), IsChecked = it.Checked, Tag = it,
                Content = content, Margin = new Thickness(0, 0, 0, 8)
            });
        }
        int rec = items.Count(i => i.Checked);
        DeepHint.Text = items.Count == 0
            ? "Kapatılacak gereksiz bir şey bulunamadı. Sisteminiz temiz."
            : $"{items.Count} öğe bulundu, {rec} tanesi önerilen olarak işaretli. İstediğini aç/kapat, sonra SEÇİLENLERİ KAPAT'a bas.";
    }

    private async void DeepApply_Click(object sender, RoutedEventArgs e)
    {
        var chosen = DeepList.Items.OfType<CheckBox>().Where(c => c.IsChecked == true && c.Tag is DeepItem)
                                   .Select(c => (DeepItem)c.Tag).ToList();
        if (chosen.Count == 0) { DeepHint.Text = "Hiçbir şey seçili değil."; return; }

        if (MessageBox.Show($"{chosen.Count} öğe kapatılacak.\nGeçici dosya temizliği dışındakiler GERİ AL ile geri açılabilir.\n\nDevam edilsin mi?",
                "MARSX · Derin temizlik", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        DeepHint.Text = "Uygulanıyor…";
        var lines = await Task.Run(() => DeepScan.Apply(chosen));
        foreach (var l in lines) Log(l);
        Toast($"{chosen.Count} öğe işlendi.");
        await RunDeepScan();
    }

    private async void DeepRevert_Click(object sender, RoutedEventArgs e)
    {
        var lines = await Task.Run(() => DeepScan.Revert());
        foreach (var l in lines) Log(l);
        Toast(lines.Count > 0 ? lines[^1] : "Tamam.");
        await RunDeepScan();
    }

    // ---------- Oyun ayar optimizasyonu ----------
    private void RefreshCfgList()
    {
        _cfgTargets = GameConfig.Targets(_customCfg);
        CfgGames.Items.Clear();
        for (int i = 0; i < _cfgTargets.Count; i++)
        {
            int n = GameConfig.FindFiles(_cfgTargets[i]).Count;
            CfgGames.Items.Add(new ListBoxItem
            {
                Content = $"{_cfgTargets[i].Game}  ·  {(n > 0 ? n + " dosya bulundu" : "bulunamadı")}",
                Tag = i
            });
        }
        CfgHint.Text = "Bir oyun seç, önce ÖNİZLE'ye bas. Oyun kapalıyken UYGULA, yedek otomatik alınır.";
    }

    private CfgTarget SelectedCfg()
    {
        if (CfgGames.SelectedItem is ListBoxItem it && it.Tag is int i && i >= 0 && i < _cfgTargets.Count) return _cfgTargets[i];
        CfgHint.Text = "Önce listeden bir oyun seç.";
        return null;
    }

    private void CfgScan_Click(object sender, RoutedEventArgs e) => RefreshCfgList();

    private void CfgPick_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Ayar dosyası (*.ini)|*.ini|Tümü (*.*)|*.*" };
        if (dlg.ShowDialog() == true) { _customCfg = dlg.FileName; RefreshCfgList(); }
    }

    private void CfgPreview_Click(object sender, RoutedEventArgs e)
    {
        var t = SelectedCfg();
        if (t == null) return;
        bool max = CfgMax.IsChecked == true;
        var sb = new StringBuilder();
        var files = GameConfig.FindFiles(t);
        if (files.Count == 0) sb.AppendLine("Bu oyun için ayar dosyası bulunamadı.");
        foreach (var f in files)
        {
            sb.AppendLine("Dosya: " + f);
            try
            {
                var (changes, same, missing) = GameConfig.Plan(f, t, max);
                foreach (var c in changes) sb.AppendLine($"  değişecek  {c.Key}:  {c.Old}  →  {c.New}");
                foreach (var x in same) sb.AppendLine($"  zaten uygun  {x}");
                if (missing.Count > 0) sb.AppendLine("  dosyada yok (dokunulmaz): " + string.Join(", ", missing));
                if (changes.Count == 0) sb.AppendLine("  → değiştirilecek bir şey yok.");
            }
            catch (Exception ex) { sb.AppendLine("  okunamadı: " + ex.Message); }
            sb.AppendLine();
        }
        CfgPreview.Text = sb.ToString();
    }

    private async void CfgApply_Click(object sender, RoutedEventArgs e)
    {
        var t = SelectedCfg();
        if (t == null) return;
        bool max = CfgMax.IsChecked == true;
        if (MessageBox.Show($"{t.Game} ayarları {(max ? "MAKSİMUM FPS" : "DENGELİ")} profile göre değiştirilecek.\nÖnce yedek alınır, GERİ AL ile eski haline dönebilirsin.\n\nOyun kapalı olmalı. Devam edilsin mi?",
                "MARSX · Oyun ayarı", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        var lines = await Task.Run(() => GameConfig.Apply(t, max));
        foreach (var l in lines) Log(l);
        if (lines.Count > 0) Toast(lines[^1], lines[^1].Contains("⚠") ? "warn" : "ok");
        CfgPreview_Click(sender, e);
    }

    private async void CfgRestore_Click(object sender, RoutedEventArgs e)
    {
        var t = SelectedCfg();
        if (t == null) return;
        var lines = await Task.Run(() => GameConfig.Restore(t));
        foreach (var l in lines) Log(l);
        CfgPreview_Click(sender, e);
    }

    // ---------- Oyun öncesi kontrol ve tanı paketi ----------
    private async void ReadyBtn_Click(object sender, RoutedEventArgs e)
    {
        HealthList.Items.Clear();
        HealthList.Items.Add(new TextBlock { Text = "Kontrol ediliyor… (~3 sn)", Foreground = B("#8F7C81"), Margin = new Thickness(0, 0, 0, 8) });
        var gs = _gpuStats;
        List<(bool ok, string text)> list;
        try { list = await Task.Run(() => Readiness.Run(gs)); }
        catch (Exception ex) { Log("Hata: hazırlık kontrolü · " + ex.Message, "error"); return; }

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
        int bad = list.Count(x => !x.ok);
        Toast(bad == 0 ? "Hazırsın: sorun bulunmadı." : $"{bad} uyarı var, listeye bak.", bad == 0 ? "ok" : "warn");
        Log(bad == 0 ? "Oyun öncesi kontrol: sorun yok." : $"Oyun öncesi kontrol: {bad} uyarı.", bad == 0 ? "ok" : "warn");
    }

    private async void DiagBtn_Click(object sender, RoutedEventArgs e)
    {
        var lines = _logPlain.ToList();
        string summary = $"{CpuText.Text} | {GpuText.Text} | {RamText.Text} | {DiskText.Text} | puan {ScoreText.Text} | mod {AppSettings.Current.Mode}";
        try
        {
            string zip = await Task.Run(() => DiagPack.Create(lines, summary));
            Toast("Tanı paketi masaüstünde hazır.");
            Log("Tanı paketi oluşturuldu: " + zip, "ok");
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{zip}\"") { UseShellExecute = true }); } catch { }
        }
        catch (Exception ex) { Log("Hata: tanı paketi · " + ex.Message, "error"); }
    }

    // ---------- Mod kartları ----------
    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string m) SetMode(m, true);
    }

    private void SetMode(string mode, bool save)
    {
        if (mode != "dengeli" && mode != "tasarruf") mode = "performans";
        ModePerf.Style = (Style)FindResource(mode == "performans" ? "ModeBtnOn" : "ModeBtn");
        ModeBal.Style = (Style)FindResource(mode == "dengeli" ? "ModeBtnOn" : "ModeBtn");
        ModeEco.Style = (Style)FindResource(mode == "tasarruf" ? "ModeBtnOn" : "ModeBtn");
        if (!save) return;
        AppSettings.Current.Mode = mode;
        AppSettings.Current.Save();
        Toast(mode == "performans" ? "Performans modu: tüm optimizasyonlar açık."
            : mode == "dengeli" ? "Dengeli mod: bilinen gereksizler kapanır, agresif ve Extreme devre dışı."
            : "Tasarruf modu: sadece oyun önceliği yükselir, hiçbir şey kapanmaz.");
    }

    // ---------- Anlık grafik sekmeleri ----------
    private void ChartTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string t) return;
        BigCpu.Visibility = t == "cpu" ? Visibility.Visible : Visibility.Collapsed;
        BigGpu.Visibility = t == "gpu" ? Visibility.Visible : Visibility.Collapsed;
        BigRam.Visibility = t == "ram" ? Visibility.Visible : Visibility.Collapsed;
        BigFps.Visibility = t == "fps" ? Visibility.Visible : Visibility.Collapsed;
        ChartCpu.Style = (Style)FindResource(t == "cpu" ? "RedBtn" : "GhostBtn");
        ChartGpu.Style = (Style)FindResource(t == "gpu" ? "RedBtn" : "GhostBtn");
        ChartRam.Style = (Style)FindResource(t == "ram" ? "RedBtn" : "GhostBtn");
        ChartFps.Style = (Style)FindResource(t == "fps" ? "RedBtn" : "GhostBtn");
    }

    // ---------- Hızlı işlemler ----------
    private async void QuickDeep_Click(object sender, RoutedEventArgs e) { ShowTab(4); await RunDeepScan(); }

    private void QuickCfg_Click(object sender, RoutedEventArgs e) { ShowTab(3); if (CfgGames.Items.Count == 0) RefreshCfgList(); }

    private void QuickDisplay_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:display-advanced") { UseShellExecute = true }); }
        catch { Toast("Windows ekran ayarları açılamadı.", "warn"); }
    }

    private async void QuickShortcut_Click(object sender, RoutedEventArgs e)
    {
        bool ok = await Task.Run(() => Installer.EnsureShortcuts());
        Toast(ok ? "Masaüstü kısayolu hazır." : "Kısayol oluşturulamadı.", ok ? "ok" : "warn");
        Log(ok ? "Masaüstü kısayolu oluşturuldu/doğrulandı." : "Kısayol oluşturulamadı.", ok ? "ok" : "warn");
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
        Toast($"{name} için profil kaydedildi.");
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
        SetCompare.IsChecked = st.AutoCompare;
        SetStutter.IsChecked = st.StutterAnalysis;
        SetThrottle.IsChecked = st.DynamicThrottle;
        SetQuiet.IsChecked = st.QuietInGame;
        SetMode(st.Mode, false);
        ExtremeChk.IsChecked = st.ExtremeMode;
        try { Booster.LoadGames(); GamesBox.Text = File.ReadAllText(Booster.GamesFile); } catch { }
        KillBox.Text = st.ExtraKill;
        SafeBox.Text = st.ExtraSafe;
        _loadingUi = false;
    }

    // SİSTEM SINIRLARINI ZORLA: açmadan önce ne yapacağını anlatır ve onay ister
    private void ExtremeChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingUi) return;
        if (ExtremeChk.IsChecked == true)
        {
            var ok = MessageBox.Show(
                "Extreme mod, oyun sırasında Windows'u sonuna kadar sadeleştirir:\n\n" +
                "• Yazdırma, Xbox, konum gibi ek servisleri geçici durdurur\n" +
                "• 100 MB üstü tüm uygulamaları kapatır (tarayıcılar dahil)\n" +
                "• İşlemci çekirdek parkını kapatır, minimum işlemci hızını %100 yapar\n" +
                "• Tüm Windows temizliği ve RAM temizleyiciyi açar\n\n" +
                "Donanımı HIZ AŞIRTMAZ ve gerilim değiştirmez. Oyun bitince her şey otomatik geri alınır; ancak oyun sırasında yazıcı ve Xbox özellikleri çalışmaz, kapanan uygulamalardaki kaydedilmemiş işler kaybolabilir.\n\n" +
                "Etkinleştirilsin mi?",
                "MARSX · Sistem sınırlarını zorla", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (ok != MessageBoxResult.Yes) { ExtremeChk.IsChecked = false; return; }
            Log("Extreme mod açıldı: oyun modunda sistem sınırları zorlanacak.", "warn");
        }
        AppSettings.Current.ExtremeMode = ExtremeChk.IsChecked == true;
        AppSettings.Current.Save();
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
        st.AutoCompare = SetCompare.IsChecked == true;
        st.StutterAnalysis = SetStutter.IsChecked == true;
        st.DynamicThrottle = SetThrottle.IsChecked == true;
        st.QuietInGame = SetQuiet.IsChecked == true;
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
            Toast("Ayarlar kaydedildi.");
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
        Toast($"Yeni sürüm {info.Tag} indiriliyor…");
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
            CpuSub.Text = r.Cpu; GpuSub.Text = r.Gpu; DiskSub.Text = r.Disk;
            OsText.Text = r.Os;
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
    // Sessiz oyun modu: oyun sırasında MARSX'ın kendi ölçüm ve ekran işlerini en aza indirir
    private bool Quiet => AppSettings.Current.QuietInGame && _gameName != null;
    private TimeSpan _selfCpu0;
    private DateTime _selfT0;

    private void Tick(object sender, EventArgs e)
    {
        // oyun sırasında zamanlayıcı 2 sn'de bir çalışır
        double wantMs = Quiet ? 2000 : 1000;
        if (Math.Abs(_timer.Interval.TotalMilliseconds - wantMs) > 1) _timer.Interval = TimeSpan.FromMilliseconds(wantMs);

        _cpu = _sensors.Cpu();
        var (ramPct, used, total) = Sensors.RamInfo();
        _ram = ramPct;

        // GPU sayaçları arka planda okunur, arayüz takılmaz
        if (_n % 2 == 0 && !_gpuBusy && !Quiet)
        {
            _gpuBusy = true;
            _ = Task.Run(() => { try { _gpu = _sensors.Gpu(); } finally { _gpuBusy = false; } });
        }

        // pencere simge durumundayken oyun sırasında ekran güncellenmez
        bool ui = !(Quiet && WindowState == WindowState.Minimized);
        if (ui)
        {
            CpuSpark.Push(_cpu); BigCpu.Push(_cpu);
            CpuVal.Text = $"%{_cpu:0}";
            RamSpark.Push(_ram); BigRam.Push(_ram);
            RamVal.Text = $"%{_ram:0}";
            RamSub.Text = $"{used:0.0} / {total:0.0} GB";
            if (_gpu >= 0) { GpuSpark.Push(_gpu); BigGpu.Push(_gpu); GpuVal.Text = $"%{_gpu:0}"; }
            else GpuVal.Text = "—";
        }

        // canlı FPS grafiği ve takılma analizi
        if (!Quiet || AppSettings.Current.StutterAnalysis)
        {
            _disk = _sensors.Disk();
            if (ui) { DiskSpark.Push(_disk); DiskVal.Text = $"%{_disk:0}"; }
        }
        if (_live.Running)
        {
            var (liveFps, _) = _live.Snapshot();
            if (liveFps > 0) { FpsSpark.Push(liveFps); BigFps.Push(liveFps); }
        }
        TrackStutter();

        // Dinamik arka plan kısma: oyun sırasında sonradan CPU çalmaya başlayanları kıs
        if (_boost.Active && AppSettings.Current.DynamicThrottle && _n % 3 == 0 && !_proBusy)
        {
            _proBusy = true;
            int gpid = _gamePid;
            _ = Task.Run(() =>
            {
                try
                {
                    Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;   // tarama oyunun önüne geçmesin
                    var extraSafe = AppSettings.Lines(AppSettings.Current.ExtraSafe);
                    var logs = _pro.Tick(gpid, name => Booster.IsSafeName(name) || extraSafe.Contains(name));
                    if (logs.Count > 0) Dispatcher.Invoke(() => { foreach (var msg in logs) Log(msg); });
                }
                catch { }
                finally { try { Thread.CurrentThread.Priority = ThreadPriority.Normal; } catch { } _proBusy = false; }
            });
        }

        if (_boost.Active) { _sumCpu += _cpu; _sumRam += _ram; _ticks++; }

        // GPU ayrıntısı (nvidia-smi): pencere açıkken ya da oyun varken, arka planda
        bool wantGpuInfo = Quiet
            ? (AppSettings.Current.OverlayEnabled && _n % 5 == 0)              // oyun sırasında nadiren, sadece overlay açıksa
            : (_n % 3 == 0 && WindowState != WindowState.Minimized);
        if (wantGpuInfo && !_gpuReadBusy)
        {
            _gpuReadBusy = true;
            _ = Task.Run(() =>
            {
                try { var g = _gpuMon.Read(); if (g != null) _gpuStats = g; }
                finally { _gpuReadBusy = false; }
            });
        }
        if (ui) ShowGpuInfo();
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
        if (ui) UpdateBottleneck();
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
            BottleText.Text = $"⚠ İşlemci darboğazı (CPU %{_cpu:0}). Oyunda görüş mesafesi, parçacık ve gölge ayarlarını düşür.";
        else if (_gpu >= 95)
            BottleText.Text = "GPU sınırında (normal). FPS için oyunda çözünürlük ölçeği, anti-aliasing ve doku kalitesini düşür.";
        else if (_ram >= 90)
            BottleText.Text = $"⚠ RAM darboğazı: %{_ram:0} dolu. Arka plan uygulamalarını kapat.";
        else
            BottleText.Text = "✔ Belirgin bir darboğaz yok.";
    }

    // ---------- Oyun modu ----------
    private async void CheckGame()
    {
        if (_busy || _compareRunning) return;
        Process g = null;
        try { g = await Task.Run(() => Booster.FindGame(_games)); } catch { }

        string gn = null;
        try { gn = g?.ProcessName; } catch { }
        _gameName = gn;
        if (gn == null && _prevGame != null) StutterReport();
        _prevGame = gn;
        bool running = gn != null;
        if (!running) { _userReverted = false; _compareDone = false; }

        if (running) StatusText.Text = _boost.Active ? $"OYUN MODU AKTİF · {gn}" : $"Oyun algılandı: {gn}";
        else if (!_boost.Active) StatusText.Text = _armed ? "Oyun bekleniyor…" : "Otomatik mod kapalı";

        try
        {
            if (_armed && running && !_boost.Active && !_userReverted)
            {
                if (AppSettings.Current.AutoCompare && !_compareDone) await RunAutoCompare(g, gn);
                else await DoBoost(g, gn);
            }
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
        bool extreme = AppSettings.Current.ExtremeMode;
        if (extreme) { aggr = true; deep = true; }
        string mode = AppSettings.Current.Mode;
        if (mode == "dengeli") { aggr = false; deep = false; extreme = false; _activePurge = false; }
        bool light = mode == "tasarruf";
        bool lowIo = AppSettings.Current.DynamicThrottle;
        bool trim = Sensors.RamInfo().pct >= 80;   // RAM yeterince boşsa sıkıştırma yapma (geri sayfalama takılma yapar)
        if (prof != null) Log($"Profil uygulanıyor: {gn}");
        try
        {
            _gamePid = g?.Id ?? -1;
            _sessionStart = DateTime.Now;
            using (var me = Process.GetCurrentProcess()) { _selfCpu0 = me.TotalProcessorTime; }
            _selfT0 = DateTime.UtcNow;
            _sumCpu = 0; _sumRam = 0; _ticks = 0;

            var lines = await Task.Run(() =>
            {
                if (light) return _boost.Light(g);                       // tasarruf: sadece oyun önceliği
                var l = _tweaks.Apply(deep, extreme);                   // güç planı, servisler, Game Bar, zamanlayıcı
                l.AddRange(_boost.Apply(g, aggr, _games, extreme ? 100 : 200, lowIo, trim));      // öncelik, kapatma, RAM
                return l;
            });
            foreach (var l in lines) Log(l);
            if (AppSettings.Current.QuietInGame)
            {
                try { using var me2 = Process.GetCurrentProcess(); me2.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            }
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
                try
                {
                    using var me4 = Process.GetCurrentProcess();
                    double wall = Math.Max(1, (DateTime.UtcNow - _selfT0).TotalSeconds);
                    double self = (me4.TotalProcessorTime - _selfCpu0).TotalSeconds / (wall * Math.Max(1, Environment.ProcessorCount)) * 100;
                    report += $" MARSX'ın kendi yükü: %{self:0.0} CPU.";
                }
                catch { }
            }

            var lines = await Task.Run(() =>
            {
                var l = _boost.Revert(reopen);
                l.AddRange(_tweaks.Revert());
                _pro.RestoreAll();
                return l;
            });
            foreach (var l in lines) Log(l);
            if (report != null) Log(report);

            try { using var me3 = Process.GetCurrentProcess(); me3.PriorityClass = ProcessPriorityClass.Normal; } catch { }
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

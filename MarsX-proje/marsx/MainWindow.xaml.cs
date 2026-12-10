using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MarsX;

public partial class MainWindow : Window
{
    private readonly Booster _boost = new();
    private readonly Sensors _sensors = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private HashSet<string> _games = Booster.LoadGames();

    private bool _armed, _manual, _busy, _scanning, _userReverted, _gpuBusy;
    private int _n;
    private double _gpu = -1, _cpu, _ram;
    private string _gameName; // çalışan oyunun adı, yoksa null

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

    // ---------- Pencere ----------
    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _timer.Start();
        Log("MARSX hazır.");

        // İlk açılışta otomatik tarama
        string marker = Path.Combine(Booster.DataDir, "first.run");
        if (!File.Exists(marker))
        {
            try { Directory.CreateDirectory(Booster.DataDir); File.WriteAllText(marker, DateTime.Now.ToString("o")); } catch { }
            await RunScan();
        }
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        // Çıkışta güç planı eski haline dönsün
        if (_boost.Active) _boost.Revert(RestoreChk.IsChecked == true);
    }

    private void TitleBar_Down(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) DragMove();
    }

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    // ---------- Tarama ----------
    private async void ScanBtn_Click(object sender, RoutedEventArgs e) => await RunScan();

    private async Task RunScan()
    {
        if (_scanning) return;
        _scanning = true;
        ScanBtn.IsEnabled = false;
        ScanBtn.Content = "TARANIYOR…";
        VerdictText.Text = "Donanım analiz ediliyor…";
        try
        {
            var r = await Task.Run(() => Scanner.Run());
            CpuText.Text = $"{r.Cpu}  ({r.Cores} çekirdek / {r.Threads} thread)";
            GpuText.Text = r.Gpu;
            RamText.Text = $"{r.RamGb} GB";
            DiskText.Text = r.Disk;
            ScoreText.Text = r.Score.ToString();
            ScoreText.Foreground = B(r.Score >= 70 ? "#3DDC84" : r.Score >= 45 ? "#FFB020" : "#FF4D4D");
            VerdictText.Text = r.Verdict;
            AdviceText.Text = r.Advice;
            Log($"Tarama bitti: {r.Score}/100");
        }
        catch (Exception ex)
        {
            VerdictText.Text = "Tarama başarısız: " + ex.Message;
        }
        finally
        {
            ScanBtn.IsEnabled = true;
            ScanBtn.Content = "SİSTEMİ TARA";
            _scanning = false;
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

        CpuBar.Value = _cpu;
        CpuVal.Text = $"%{_cpu:0}";
        RamBar.Value = _ram;
        RamVal.Text = $"%{_ram:0}  ({used:0.0}/{total:0.0} GB)";
        if (_gpu >= 0) { GpuBar.Value = _gpu; GpuVal.Text = $"%{_gpu:0}"; }
        else GpuVal.Text = "—";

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
        if (_cpu >= 90 && (_gpu < 0 || _gpu < 75))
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
        bool aggr = Aggressive.IsChecked == true;
        try
        {
            var lines = await Task.Run(() => _boost.Apply(g, aggr, _games));
            foreach (var l in lines) Log(l);
            BoostBtn.Content = "GERİ AL";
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
            var lines = await Task.Run(() => _boost.Revert(reopen));
            foreach (var l in lines) Log(l);
            BoostBtn.Content = "ŞİMDİ OPTİMİZE ET";
            StatusText.Text = _armed ? "Oyun bekleniyor…" : "Otomatik mod kapalı";
        }
        catch (Exception ex) { Log("Hata: " + ex.Message); }
        finally { _busy = false; }
    }

    private void ArmBtn_Click(object sender, RoutedEventArgs e)
    {
        _armed = !_armed;
        ArmBtn.Content = _armed ? "OTOMATİK MOD: AÇIK" : "OTOMATİK MODU AÇ";
        ArmBtn.Background = B(_armed ? "#1F8A4C" : "#C8102E");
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

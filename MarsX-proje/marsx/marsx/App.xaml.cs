using System.IO;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MarsX;

public partial class App : Application
{
    private static Mutex _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        // İndirilen exe ise kendini kurar, kurulu kopyayı açar ve kapanır
        if (Installer.EnsureInstalled()) { Shutdown(); return; }

        // Tek kopya çalışsın
        _mutex = new Mutex(true, "MarsX_SingleInstance", out bool created);
        if (!created) { Shutdown(); return; }

        // Önceki oturum çöktüyse sistem ayarlarını geri al
        Tweaks.RecoverIfNeeded();

        // Animasyonlar 60 FPS'e kilitli
        try
        {
            Timeline.DesiredFrameRateProperty.OverrideMetadata(
                typeof(Timeline), new FrameworkPropertyMetadata(60));
        }
        catch { }

        // Windows ile başlayınca (--minimized) animasyon yok, küçülmüş açılır
        if (e.Args.Contains("--minimized"))
        {
            var m = new MainWindow { WindowState = WindowState.Minimized };
            MainWindow = m;
            m.Show();
            return;
        }

        new IntroWindow().Show();
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MarsX");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"), $"[{DateTime.Now}] {e.Exception}\n\n");
        }
        catch { }
        e.Handled = true;
    }
}

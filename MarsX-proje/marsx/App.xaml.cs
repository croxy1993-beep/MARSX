using System.IO;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MarsX;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Animasyonlar 60 FPS'e kilitli
        try
        {
            Timeline.DesiredFrameRateProperty.OverrideMetadata(
                typeof(Timeline), new FrameworkPropertyMetadata(60));
        }
        catch { }

        // Beklenmeyen hata olursa uygulama çökmesin, kayda yazılsın
        DispatcherUnhandledException += OnUnhandled;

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

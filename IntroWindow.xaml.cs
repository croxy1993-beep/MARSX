using System.IO;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MarsX;

public partial class IntroWindow : Window
{
    private bool _opened, _done;
    private DispatcherTimer _guard;

    public IntroWindow() { InitializeComponent(); }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            // Video exe içinde gömülü; MediaElement dosya istediği için geçici klasöre açılır
            string path = Path.Combine(Path.GetTempPath(), "MarsX_intro.mp4");
            var res = Application.GetResourceStream(new Uri("pack://application:,,,/intro.mp4", UriKind.Absolute));
            if (res == null) { Finish(); return; }
            using (var s = res.Stream)
            {
                if (!File.Exists(path) || new FileInfo(path).Length != s.Length)
                {
                    using var f = File.Create(path);
                    s.CopyTo(f);
                }
            }

            Player.Source = new Uri(path);
            Player.Play();

            // Güvenlik: video 4 sn içinde açılmazsa animasyonu atla
            _guard = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _guard.Tick += (s, a) => { _guard.Stop(); if (!_opened) Finish(); };
            _guard.Start();
        }
        catch { Finish(); }
    }

    private void Player_Opened(object sender, RoutedEventArgs e)
    {
        _opened = true;
        // Bitiş olayı gelmezse süre + 3 sn sonra yine de devam et
        double sec = Player.NaturalDuration.HasTimeSpan ? Player.NaturalDuration.TimeSpan.TotalSeconds : 7;
        var end = new DispatcherTimer { Interval = TimeSpan.FromSeconds(sec + 3) };
        end.Tick += (s, a) => { end.Stop(); Finish(); };
        end.Start();
    }

    private void Player_Ended(object sender, RoutedEventArgs e) => Finish();
    private void Player_Failed(object sender, ExceptionRoutedEventArgs e) => Finish();

    private void Finish()
    {
        if (_done) return;
        _done = true;

        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(350));
        Timeline.SetDesiredFrameRate(fade, 60);
        fade.Completed += (s, a) =>
        {
            var main = new MainWindow();
            Application.Current.MainWindow = main;
            main.Show();
            try { Player.Stop(); Player.Close(); } catch { }
            Close();
        };
        Root.BeginAnimation(OpacityProperty, fade);
    }
}

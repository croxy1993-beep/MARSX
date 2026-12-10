using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MarsX;

public partial class IntroWindow : Window
{
    public IntroWindow() { InitializeComponent(); }

    // Tüm animasyonlar 60 FPS, GPU üzerinde (Opacity / Transform) çalışır
    private static DoubleAnimation Make(double from, double to, double sec, double delay = 0,
                                        IEasingFunction ease = null, bool pulse = false)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(sec))
        {
            BeginTime = TimeSpan.FromSeconds(delay),
            EasingFunction = ease
        };
        if (pulse) { a.AutoReverse = true; a.RepeatBehavior = RepeatBehavior.Forever; }
        Timeline.SetDesiredFrameRate(a, 60);
        return a;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var outE = new CubicEase { EasingMode = EasingMode.EaseOut };
        var back = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };
        var inOut = new QuadraticEase { EasingMode = EasingMode.EaseInOut };

        // Glow nabzı
        Glow.BeginAnimation(OpacityProperty, Make(0.25, 0.95, 1.2, 0, inOut, true));

        // Logo: yaklaşarak belirir
        Logo.BeginAnimation(OpacityProperty, Make(0, 1, 0.9, 0.15, outE));
        LogoScale.BeginAnimation(ScaleTransform.ScaleXProperty, Make(0.6, 1, 1.2, 0.15, back));
        LogoScale.BeginAnimation(ScaleTransform.ScaleYProperty, Make(0.6, 1, 1.2, 0.15, back));

        // Başlık ve alt başlık
        TitleText.BeginAnimation(OpacityProperty, Make(0, 1, 0.8, 0.9, outE));
        TitleShift.BeginAnimation(TranslateTransform.YProperty, Make(14, 0, 0.8, 0.9, outE));
        SubText.BeginAnimation(OpacityProperty, Make(0, 1, 0.8, 1.3, outE));

        // İlerleme çubuğu bitince sahne kararır, ana pencere açılır
        var bar = Make(0, 1, 3.0, 0.2, inOut);
        bar.Completed += (s, a) => Finish();
        BarScale.BeginAnimation(ScaleTransform.ScaleXProperty, bar);

        await Task.Delay(900);
        StatusText.Text = "Donanım taranıyor…";
        await Task.Delay(1000);
        StatusText.Text = "Oyun profilleri yükleniyor…";
        await Task.Delay(1000);
        StatusText.Text = "Hazır";
    }

    private void Finish()
    {
        var fade = Make(1, 0, 0.4);
        fade.Completed += (s, a) =>
        {
            var main = new MainWindow();
            Application.Current.MainWindow = main;
            main.Show();
            Close();
        };
        Root.BeginAnimation(OpacityProperty, fade);
    }
}

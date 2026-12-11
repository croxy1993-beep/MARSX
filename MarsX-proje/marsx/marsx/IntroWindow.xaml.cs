using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MarsX;

public partial class IntroWindow : Window
{
    public IntroWindow() { InitializeComponent(); }

    private static DoubleAnimation Make(double from, double to, double sec, double delay = 0, IEasingFunction ease = null)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(sec))
        {
            BeginTime = TimeSpan.FromSeconds(delay),
            EasingFunction = ease
        };
        Timeline.SetDesiredFrameRate(a, 60);
        return a;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseInOut };
        var frames = new Image[] { F1, F2, F3, F4, F5, F6, F7, F8 };

        // GIF'in 4,5 FPS'lik karelerini 60 FPS'lik yumuşak geçişe çevirir:
        // her kare bir öncekinin üstünde yavaşça belirir
        for (int i = 0; i < frames.Length; i++)
            frames[i].BeginAnimation(OpacityProperty, Make(0, 1, 0.5, 0.08 + i * 0.4, ease));

        // Tüm sahnede çok hafif yaklaşma (kamera hissi)
        Zoom.BeginAnimation(ScaleTransform.ScaleXProperty, Make(1.0, 1.06, 4.7));
        Zoom.BeginAnimation(ScaleTransform.ScaleYProperty, Make(1.0, 1.06, 4.7));

        // MARSX yazısı otururken ~1 sn bekle, sonra karar ve ana pencere
        var fade = Make(1, 0, 0.45, 4.2);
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

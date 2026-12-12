using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MarsX;

// Oyunun üstünde duran, tıklamaları geçiren küçük bilgi penceresi.
// Oyuna enjekte olmaz: sadece ayrı, şeffaf bir Windows penceresidir.
public partial class OverlayWindow : Window
{
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int index, int value);

    public OverlayWindow() { InitializeComponent(); }

    private void Window_SourceInitialized(object sender, EventArgs e)
    {
        // Tıklama geçir (TRANSPARENT), görev çubuğunda yok (TOOLWINDOW), odak almaz (NOACTIVATE)
        var h = new WindowInteropHelper(this).Handle;
        int ex = GetWindowLong(h, -20);
        SetWindowLong(h, -20, ex | 0x20 | 0x80 | 0x08000000);
    }

    public void UpdateStats(double fps, double low, double cpu, GpuStats g)
    {
        FpsText.Text = fps > 0 ? fps.ToString("0") : "--";
        LowText.Text = low > 0 ? $"%1 low  {low:0}" : "%1 low  --";
        CpuLine.Text = $"CPU  %{cpu:0}";
        if (g != null && g.Temp >= 0)
            GpuLine.Text = $"GPU  {g.Temp:0}°C  %{Math.Max(0, g.Util):0}" + (g.Throttle.Length > 0 ? "  ⚠" : "");
        else
            GpuLine.Text = "GPU  --";
    }
}

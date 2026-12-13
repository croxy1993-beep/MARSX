using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace MarsX;

// Canlı CPU / RAM / GPU ölçümü (hafif, P/Invoke + performans sayaçları)
public sealed class Sensors
{
    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

    private ulong _pi, _pk, _pu;
    private bool _hasPrev;
    private List<PerformanceCounter> _gpu;
    private DateTime _gpuStamp = DateTime.MinValue;
    private double _lastGpu = -1;

    private static ulong ToU(FILETIME f) => ((ulong)(uint)f.dwHighDateTime << 32) | (uint)f.dwLowDateTime;

    // Toplam CPU kullanımı (%)
    public double Cpu()
    {
        if (!GetSystemTimes(out var i, out var k, out var u)) return 0;
        ulong ci = ToU(i), ck = ToU(k), cu = ToU(u);
        double res = 0;
        if (_hasPrev)
        {
            ulong di = ci - _pi, dk = ck - _pk, du = cu - _pu;
            ulong total = dk + du; // kernel süresi idle'ı da içerir
            if (total > 0) res = Math.Max(0, Math.Min(100, (1.0 - (double)di / total) * 100.0));
        }
        _pi = ci; _pk = ck; _pu = cu; _hasPrev = true;
        return res;
    }

    private PerformanceCounter _disk;
    private bool _diskTried;

    // Disk meşguliyeti (%)
    public double Disk()
    {
        try
        {
            if (!_diskTried)
            {
                _diskTried = true;
                _disk = new PerformanceCounter("PhysicalDisk", "% Disk Time", "_Total");
                _disk.NextValue();
                return 0;
            }
            return _disk == null ? 0 : Math.Min(100, _disk.NextValue());
        }
        catch { return 0; }
    }

    // RAM: yüzde, kullanılan GB, toplam GB
    public static (double pct, double usedGb, double totalGb) RamInfo()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) return (0, 0, 0);
        double total = m.ullTotalPhys / 1073741824.0;
        double used = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
        return (m.dwMemoryLoad, used, total);
    }

    // GPU 3D kullanımı (%); okunamazsa -1
    public double Gpu()
    {
        try
        {
            if (_gpu == null || (DateTime.UtcNow - _gpuStamp).TotalSeconds > 60)
            {
                if (_gpu != null) foreach (var old in _gpu) old.Dispose();
                var cat = new PerformanceCounterCategory("GPU Engine");
                _gpu = cat.GetInstanceNames()
                          .Where(n => n.Contains("engtype_3D"))
                          .Take(64)
                          .Select(n => new PerformanceCounter("GPU Engine", "Utilization Percentage", n, true))
                          .ToList();
                foreach (var c in _gpu) { try { c.NextValue(); } catch { } } // ilk okuma ısınma
                _gpuStamp = DateTime.UtcNow;
                return _lastGpu;
            }
            double sum = 0;
            foreach (var c in _gpu) { try { sum += c.NextValue(); } catch { } }
            _lastGpu = Math.Min(100, sum);
            return _lastGpu;
        }
        catch { return -1; }
    }
}

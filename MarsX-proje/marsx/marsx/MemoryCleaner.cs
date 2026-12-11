using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MarsX;

// RAM temizleyici: boş bellek bitip bekleme listesi (standby) şiştiğinde listeyi boşaltır.
// Oyundaki ani takılmaların (stutter) sık sebeplerinden birini azaltır.
public sealed class MemoryCleaner
{
    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(int infoClass, ref int info, int length);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string system, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges state,
                                                     int length, IntPtr previous, IntPtr returnLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct TokenPrivileges
    {
        public int Count;
        public long Luid;
        public int Attributes;
    }

    private PerformanceCounter _free, _s1, _s2, _s3;
    private bool _init, _ok;
    private DateTime _last = DateTime.MinValue;

    private static bool EnablePrivilege(string name)
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), 0x28, out token)) return false; // ADJUST | QUERY
            if (!LookupPrivilegeValue(null, name, out long luid)) return false;
            var tp = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 2 };   // SE_PRIVILEGE_ENABLED
            return AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch { return false; }
        finally { if (token != IntPtr.Zero) CloseHandle(token); }
    }

    // Temizlik yapıldıysa kayıt mesajı döner, yapılmadıysa null
    public string TryClean()
    {
        try
        {
            if (!_init)
            {
                _init = true;
                _free = new PerformanceCounter("Memory", "Free & Zero Page List Bytes");
                _s1 = new PerformanceCounter("Memory", "Standby Cache Normal Priority Bytes");
                _s2 = new PerformanceCounter("Memory", "Standby Cache Reserve Bytes");
                _s3 = new PerformanceCounter("Memory", "Standby Cache Core Bytes");
                _ok = EnablePrivilege("SeProfileSingleProcessPrivilege");
                _free.NextValue(); _s1.NextValue(); _s2.NextValue(); _s3.NextValue();
                return null;
            }
            if (!_ok || (DateTime.UtcNow - _last).TotalSeconds < 10) return null;

            double free = _free.NextValue() / 1048576.0;
            double standby = (_s1.NextValue() + _s2.NextValue() + _s3.NextValue()) / 1048576.0;
            if (free < 1024 && standby > 1024)
            {
                _last = DateTime.UtcNow;
                int cmd = 4; // MemoryPurgeStandbyList
                if (NtSetSystemInformation(80, ref cmd, sizeof(int)) == 0)
                    return $"RAM temizlendi: ~{standby:0} MB bekleme listesi boşaltıldı (boş bellek {free:0} MB'a düşmüştü).";
            }
        }
        catch { }
        return null;
    }
}

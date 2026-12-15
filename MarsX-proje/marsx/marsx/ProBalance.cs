using System.Diagnostics;

namespace MarsX;

// Dinamik arka plan kısma: oyun sırasında sonradan CPU çalmaya başlayan süreçleri yakalar,
// önceliğini düşürür, sakinleşince eski haline getirir.
public sealed class ProBalance
{
    private sealed class Entry
    {
        public TimeSpan Cpu;
        public DateTime At;
        public int Hits, Calm;
    }

    private readonly Dictionary<int, Entry> _seen = new();
    private readonly Dictionary<int, (string name, ProcessPriorityClass original)> _throttled = new();
    private readonly int _cores = Math.Max(1, Environment.ProcessorCount);

    public int ThrottledCount => _throttled.Count;

    public List<string> Tick(int gamePid, Func<string, bool> isProtected)
    {
        var log = new List<string>();
        var now = DateTime.UtcNow;
        var alive = new HashSet<int>();
        int me = Environment.ProcessId;
        int session = Process.GetCurrentProcess().SessionId;

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                int id = p.Id;
                if (id <= 4 || id == me || id == gamePid || p.SessionId != session) continue;
                alive.Add(id);
                string name = p.ProcessName;
                TimeSpan cpu = p.TotalProcessorTime;

                if (!_seen.TryGetValue(id, out var e))
                {
                    _seen[id] = new Entry { Cpu = cpu, At = now };
                    continue;
                }

                double wall = (now - e.At).TotalSeconds;
                if (wall < 1) continue;
                double pct = (cpu - e.Cpu).TotalSeconds / (wall * _cores) * 100.0; // toplam CPU içindeki payı
                e.Cpu = cpu; e.At = now;

                if (_throttled.TryGetValue(id, out var t))
                {
                    // sakinleştiyse eski önceliğini geri ver
                    e.Calm = pct < 2 ? e.Calm + 1 : 0;
                    if (e.Calm >= 3)
                    {
                        try { p.PriorityClass = t.original; } catch { }
                        _throttled.Remove(id);
                        e.Hits = 0; e.Calm = 0;
                    }
                    continue;
                }

                if (isProtected(name)) continue;
                e.Hits = pct >= 8 ? e.Hits + 1 : 0;   // ~1,3 thread'lik yük, art arda 2 ölçüm
                if (e.Hits >= 2)
                {
                    var orig = p.PriorityClass;
                    if (orig == ProcessPriorityClass.Normal || orig == ProcessPriorityClass.AboveNormal || orig == ProcessPriorityClass.High)
                    {
                        p.PriorityClass = ProcessPriorityClass.BelowNormal;
                        _throttled[id] = (name, orig);
                        log.Add($"Arka plan kısıldı: {name} (%{pct:0} CPU çalıyordu)");
                    }
                    e.Hits = 0;
                }
            }
            catch { }
            finally { p.Dispose(); }
        }

        foreach (var id in _seen.Keys.Where(k => !alive.Contains(k)).ToList())
        {
            _seen.Remove(id);
            _throttled.Remove(id);
        }
        return log;
    }

    public void RestoreAll()
    {
        foreach (var kv in _throttled.ToList())
        {
            try
            {
                using var p = Process.GetProcessById(kv.Key);
                if (p.ProcessName == kv.Value.name) p.PriorityClass = kv.Value.original;
            }
            catch { }
        }
        _throttled.Clear();
        _seen.Clear();
    }
}

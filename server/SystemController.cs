using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace PcPilot.Server;

internal sealed class SystemMetrics
{
    public bool Available { get; set; } = true;
    public int CpuPercent { get; set; }
    public int RamPercent { get; set; }
    public long RamUsedMb { get; set; }
    public long RamTotalMb { get; set; }
    public int DiskPercent { get; set; }
    public long DiskFreeGb { get; set; }
    public long DiskTotalGb { get; set; }
    public long NetDownKBps { get; set; }
    public long NetUpKBps { get; set; }
    public int GpuPercent { get; set; }
}

internal sealed class SystemProcessInfo
{
    public int Pid { get; set; }
    public string Name { get; set; } = "";
    public long MemMb { get; set; }
    public int CpuPercent { get; set; }
    public bool Protected { get; set; }
    public string Icon { get; set; } = "";
}

internal sealed class SystemSnapshot
{
    public SystemMetrics Metrics { get; set; } = new();
    public List<SystemProcessInfo> Processes { get; set; } = new();
}

internal sealed class SystemController
{
    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "systemd", "init", "kthreadd", "sshd", "Xorg", "Xwayland", "dbus-daemon", "pipewire", "wireplumber",
        "systemd-journald", "systemd-logind", "systemd-udevd", "NetworkManager", "rtkit-daemon", "polkitd"
    };

    private readonly object _lock = new();
    private readonly NvidiaController _gpu;

    private long _prevCpuTotal;
    private long _prevCpuIdle;
    private long _prevNetAt;
    private long _prevRx;
    private long _prevTx;
    private readonly Dictionary<int, (long Ticks, long AtMs)> _prevProcCpu = new();

    private long _clkTck = -1;

    public SystemController(NvidiaController gpu)
    {
        _gpu = gpu;
    }

    private long ClkTck
    {
        get
        {
            if (_clkTck > 0) return _clkTck;
            long hz = 100;
            try
            {
                var r = Shell.Run("getconf", 1500, "CLK_TCK");
                if (r.Code == 0 && long.TryParse(r.StdOut.Trim(), out long v) && v > 0) hz = v;
            }
            catch
            {
            }
            _clkTck = hz;
            return hz;
        }
    }

    private int ReadCpuPercent()
    {
        try
        {
            string[] lines = File.ReadAllLines("/proc/stat");
            string? cpuLine = lines.FirstOrDefault(l => l.StartsWith("cpu ", StringComparison.Ordinal));
            if (cpuLine == null) return 0;
            string[] p = cpuLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            long total = 0;
            for (int i = 1; i < p.Length; i++)
            {
                if (long.TryParse(p[i], out long v)) total += v;
            }
            long idle = 0;
            if (p.Length > 4 && long.TryParse(p[4], out long iIdle)) idle += iIdle;
            if (p.Length > 5 && long.TryParse(p[5], out long iow)) idle += iow;

            if (_prevCpuTotal == 0)
            {
                Thread.Sleep(150);
                return ReadCpuPercentSecondPass(total, idle);
            }
            long dt = total - _prevCpuTotal;
            long di = idle - _prevCpuIdle;
            _prevCpuTotal = total;
            _prevCpuIdle = idle;
            if (dt <= 0) return 0;
            int pct = (int)Math.Round(100.0 * (dt - di) / dt);
            return Math.Clamp(pct, 0, 100);
        }
        catch
        {
            return 0;
        }
    }

    private int ReadCpuPercentSecondPass(long total1, long idle1)
    {
        try
        {
            string[] lines = File.ReadAllLines("/proc/stat");
            string? cpuLine = lines.FirstOrDefault(l => l.StartsWith("cpu ", StringComparison.Ordinal));
            if (cpuLine == null) return 0;
            string[] p = cpuLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            long total = 0;
            for (int i = 1; i < p.Length; i++)
            {
                if (long.TryParse(p[i], out long v)) total += v;
            }
            long idle = 0;
            if (p.Length > 4 && long.TryParse(p[4], out long iIdle)) idle += iIdle;
            if (p.Length > 5 && long.TryParse(p[5], out long iow)) idle += iow;
            _prevCpuTotal = total;
            _prevCpuIdle = idle;
            long dt = total - total1;
            long di = idle - idle1;
            if (dt <= 0) return 0;
            return Math.Clamp((int)Math.Round(100.0 * (dt - di) / dt), 0, 100);
        }
        catch
        {
            return 0;
        }
    }

    private static void ReadMemory(SystemMetrics m)
    {
        try
        {
            long totalKb = 0, availKb = 0, freeKb = 0, buffersKb = 0, cachedKb = 0;
            foreach (string line in File.ReadLines("/proc/meminfo"))
            {
                if (line.StartsWith("MemTotal:", StringComparison.Ordinal)) totalKb = ParseKb(line);
                else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal)) availKb = ParseKb(line);
                else if (line.StartsWith("MemFree:", StringComparison.Ordinal)) freeKb = ParseKb(line);
                else if (line.StartsWith("Buffers:", StringComparison.Ordinal)) buffersKb = ParseKb(line);
                else if (line.StartsWith("Cached:", StringComparison.Ordinal)) cachedKb = ParseKb(line);
            }
            if (availKb <= 0) availKb = freeKb + buffersKb + cachedKb;
            if (totalKb <= 0) return;
            long usedKb = Math.Max(0, totalKb - availKb);
            m.RamTotalMb = totalKb / 1024;
            m.RamUsedMb = usedKb / 1024;
            m.RamPercent = (int)Math.Round(100.0 * usedKb / totalKb);
        }
        catch
        {
        }
    }

    private static long ParseKb(string line)
    {
        int colon = line.IndexOf(':');
        if (colon < 0) return 0;
        string rest = line.Substring(colon + 1).Trim();
        int space = rest.IndexOf(' ');
        string num = space > 0 ? rest.Substring(0, space) : rest;
        return long.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : 0;
    }

    private static void ReadDisk(SystemMetrics m)
    {
        try
        {
            var root = DriveInfo.GetDrives().FirstOrDefault(d => d.RootDirectory.FullName == "/");
            if (root == null) return;
            long total = root.TotalSize;
            long free = root.AvailableFreeSpace;
            if (total <= 0) return;
            m.DiskTotalGb = total / (1024L * 1024 * 1024);
            m.DiskFreeGb = free / (1024L * 1024 * 1024);
            m.DiskPercent = (int)Math.Round(100.0 * (total - free) / total);
        }
        catch
        {
        }
    }

    private void ReadNetwork(SystemMetrics m)
    {
        try
        {
            long rx = 0, tx = 0;
            foreach (string line in File.ReadLines("/proc/net/dev"))
            {
                int colon = line.IndexOf(':');
                if (colon < 0) continue;
                string name = line.Substring(0, colon).Trim();
                if (name == "lo" || name.StartsWith("lo.", StringComparison.Ordinal)) continue;
                string[] p = line.Substring(colon + 1).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < 9) continue;
                if (long.TryParse(p[0], out long r)) rx += r;
                if (long.TryParse(p[8], out long t)) tx += t;
            }
            long now = Environment.TickCount64;
            if (_prevNetAt > 0 && now > _prevNetAt)
            {
                double dt = (now - _prevNetAt) / 1000.0;
                m.NetDownKBps = (long)Math.Round(Math.Max(0, (rx - _prevRx) / 1024.0 / dt));
                m.NetUpKBps = (long)Math.Round(Math.Max(0, (tx - _prevTx) / 1024.0 / dt));
            }
            _prevRx = rx;
            _prevTx = tx;
            _prevNetAt = now;
        }
        catch
        {
        }
    }

    private static string ReadComm(int pid)
    {
        try
        {
            string comm = File.ReadAllText($"/proc/{pid}/comm").Trim();
            if (comm.Length > 0) return comm;
        }
        catch
        {
        }
        try
        {
            string stat = File.ReadAllText($"/proc/{pid}/stat");
            int open = stat.IndexOf('(');
            int close = stat.LastIndexOf(')');
            if (open >= 0 && close > open) return stat.Substring(open + 1, close - open - 1);
        }
        catch
        {
        }
        return "";
    }

    private List<SystemProcessInfo> ReadProcesses()
    {
        var list = new List<SystemProcessInfo>();
        long atMs = Environment.TickCount64;
        long pageSize = Environment.SystemPageSize;
        long hz = ClkTck;
        var seen = new HashSet<int>();
        try
        {
            foreach (string dir in Directory.EnumerateDirectories("/proc"))
            {
                string name = Path.GetFileName(dir);
                if (!int.TryParse(name, out int pid)) continue;
                try
                {
                    string stat = File.ReadAllText(Path.Combine(dir, "stat"));
                    int open = stat.IndexOf('(');
                    int close = stat.LastIndexOf(')');
                    if (open < 0 || close <= open) continue;
                    string comm = stat.Substring(open + 1, close - open - 1);
                    string rest = stat.Substring(close + 2);
                    string[] f = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (f.Length < 13) continue;
                    long utime = 0, stime = 0;
                    long.TryParse(f[11], out utime);
                    long.TryParse(f[12], out stime);
                    long ticks = utime + stime;

                    long rssPages = 0;
                    try
                    {
                        string statm = File.ReadAllText(Path.Combine(dir, "statm"));
                        string[] sp = statm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (sp.Length > 1) long.TryParse(sp[1], out rssPages);
                    }
                    catch
                    {
                    }
                    long memBytes = rssPages * pageSize;
                    long memMb = memBytes / (1024 * 1024);

                    int cpuPct = 0;
                    if (_prevProcCpu.TryGetValue(pid, out var prev))
                    {
                        long dtMs = atMs - prev.AtMs;
                        if (dtMs > 50)
                        {
                            long dTicks = ticks - prev.Ticks;
                            double sec = dtMs / 1000.0;
                            double pct = dTicks / (double)hz / sec * 100.0;
                            cpuPct = Math.Clamp((int)Math.Round(pct), 0, 100);
                        }
                    }
                    seen.Add(pid);
                    if (_prevProcCpu.TryGetValue(pid, out var old)) _prevProcCpu[pid] = (ticks, atMs);
                    else _prevProcCpu[pid] = (ticks, atMs);

                    string pname = ReadComm(pid);
                    if (pname.Length == 0) pname = comm;
                    bool prot = pid <= 2 || pid == Environment.ProcessId
                                || ProtectedNames.Contains(pname) || ProtectedNames.Contains(comm);
                    list.Add(new SystemProcessInfo
                    {
                        Pid = pid,
                        Name = pname.Length > 0 ? pname : comm,
                        MemMb = memMb,
                        CpuPercent = cpuPct,
                        Protected = prot,
                        Icon = ""
                    });
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
        foreach (int pid in _prevProcCpu.Keys.Where(p => !seen.Contains(p)).ToList())
            _prevProcCpu.Remove(pid);
        return list.OrderByDescending(p => p.MemMb).ThenByDescending(p => p.CpuPercent).Take(70).ToList();
    }

    public byte[]? GetIcon(string key)
    {
        return null;
    }

    public SystemSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            var snapshot = new SystemSnapshot();
            snapshot.Metrics.CpuPercent = ReadCpuPercent();
            ReadMemory(snapshot.Metrics);
            ReadDisk(snapshot.Metrics);
            ReadNetwork(snapshot.Metrics);
            try
            {
                var gpu = _gpu.GetState();
                if (gpu.Load.HasValue) snapshot.Metrics.GpuPercent = Math.Clamp(gpu.Load.Value, 0, 100);
            }
            catch
            {
            }
            snapshot.Processes = ReadProcesses();
            return snapshot;
        }
    }

    public (bool Ok, string? Error) KillProcess(int pid)
    {
        if (pid <= 2) return (false, "Системный процесс защищён");
        try
        {
            string name = ReadComm(pid);
            if (pid == Environment.ProcessId || ProtectedNames.Contains(name))
                return (false, "Системный процесс защищён");
            using var p = Process.GetProcessById(pid);
            p.Kill();
            return (true, null);
        }
        catch (ArgumentException)
        {
            return (false, "Процесс уже завершён");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, "Недостаточно прав (нужен запуск от root)");
        }
        catch (Exception e)
        {
            return (false, "Ошибка: " + e.Message);
        }
    }
}

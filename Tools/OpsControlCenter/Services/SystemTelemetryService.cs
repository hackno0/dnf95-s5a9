using System.Diagnostics;
using System.Net.NetworkInformation;

namespace OpsControlCenter.Services;

public sealed record TelemetrySample(
    long TimestampMs,
    double CpuPercent,
    double MemPercent,
    long MemAvailableBytes,
    long MemTotalBytes,
    long DiskAvailableBytes,
    long DiskTotalBytes,
    double NetRxBytesPerSec,
    double NetTxBytesPerSec);

// 每 5 秒采样一次宿主机真实资源（CPU、物理内存、实例磁盘、网络吞吐），保留最近 60 个点驱动运维总览实时监控图。
public sealed class SystemTelemetryService : BackgroundService
{
    private readonly OpsControlOptions options;
    private readonly object gate = new();
    private readonly Queue<TelemetrySample> samples = new();
    private const int MaxSamples = 60;

    // Linux /proc/stat 上一次采样快照
    private long prevIdle, prevTotal;
    private bool hasPrevCpu;

    // 网络收发字节上一次采样快照
    private long prevRxBytes, prevTxBytes;
    private long prevNetTickMs;
    private bool hasPrevNet;

    // Windows 进程/全局 CPU 回退状态
    private TimeSpan prevProcCpu;
    private DateTimeOffset prevProcWall;

    public SystemTelemetryService(OpsControlOptions options)
    {
        this.options = options;
        SampleOnce();
    }

    public TelemetrySample[] GetSamples()
    {
        lock (gate) return samples.ToArray();
    }

    public TelemetrySample Latest
    {
        get
        {
            lock (gate)
            {
                return samples.Count > 0
                    ? samples.Last()
                    : new TelemetrySample(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 0, 0, 0, 0, 0, 0, 0, 0);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
            catch (OperationCanceledException) { break; }
            try { SampleOnce(); } catch { }
        }
    }

    private void SampleOnce()
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        double cpu = ReadCpuPercent();
        var (memAvail, memTotal, memPct) = ReadMemory();
        var (diskAvail, diskTotal) = ReadDisk();
        var (rxRate, txRate) = ReadNetworkRates(nowMs);

        var s = new TelemetrySample(
            nowMs,
            Math.Round(Math.Clamp(cpu, 0, 100), 1),
            Math.Round(Math.Clamp(memPct, 0, 100), 1),
            memAvail,
            memTotal,
            diskAvail,
            diskTotal,
            Math.Round(Math.Max(0, rxRate), 1),
            Math.Round(Math.Max(0, txRate), 1));

        lock (gate)
        {
            samples.Enqueue(s);
            while (samples.Count > MaxSamples) samples.Dequeue();
        }
    }

    private double ReadCpuPercent()
    {
        if (OperatingSystem.IsLinux() && File.Exists("/proc/stat"))
        {
            try
            {
                string? first = File.ReadLines("/proc/stat").FirstOrDefault();
                if (!string.IsNullOrEmpty(first) && first.StartsWith("cpu "))
                {
                    var parts = first.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 5)
                    {
                        long user = ParseLong(parts, 1);
                        long nice = ParseLong(parts, 2);
                        long sys = ParseLong(parts, 3);
                        long idle = ParseLong(parts, 4);
                        long iowait = ParseLong(parts, 5);
                        long irq = ParseLong(parts, 6);
                        long softirq = ParseLong(parts, 7);
                        long steal = ParseLong(parts, 8);
                        long idleAll = idle + iowait;
                        long total = user + nice + sys + idleAll + irq + softirq + steal;
                        double pct = 0;
                        if (hasPrevCpu && total > prevTotal)
                            pct = (1.0 - (double)(idleAll - prevIdle) / (total - prevTotal)) * 100.0;
                        prevIdle = idleAll;
                        prevTotal = total;
                        hasPrevCpu = true;
                        return pct;
                    }
                }
            }
            catch { }
        }

        // Windows/跨平台回退：统计当前进程 CPU 占比
        try
        {
            using var proc = Process.GetCurrentProcess();
            var curCpu = proc.TotalProcessorTime;
            var curWall = DateTimeOffset.UtcNow;
            double pct = 0;
            if (prevProcWall != default)
            {
                double dtMs = (curWall - prevProcWall).TotalMilliseconds;
                if (dtMs > 50)
                    pct = (curCpu - prevProcCpu).TotalMilliseconds / (dtMs * Environment.ProcessorCount) * 100.0;
            }
            prevProcCpu = curCpu;
            prevProcWall = curWall;
            return pct;
        }
        catch { return 0; }
    }

    private static (long Avail, long Total, double Pct) ReadMemory()
    {
        if (OperatingSystem.IsLinux() && File.Exists("/proc/meminfo"))
        {
            try
            {
                long totalKb = 0, availKb = 0, freeKb = 0, buffersKb = 0, cachedKb = 0;
                foreach (string line in File.ReadLines("/proc/meminfo"))
                {
                    if (line.StartsWith("MemTotal:")) totalKb = ExtractKb(line);
                    else if (line.StartsWith("MemAvailable:")) availKb = ExtractKb(line);
                    else if (line.StartsWith("MemFree:")) freeKb = ExtractKb(line);
                    else if (line.StartsWith("Buffers:")) buffersKb = ExtractKb(line);
                    else if (line.StartsWith("Cached:")) cachedKb = ExtractKb(line);
                }
                if (availKb == 0) availKb = freeKb + buffersKb + cachedKb;
                long total = totalKb * 1024L;
                long avail = Math.Min(total, availKb * 1024L);
                double pct = total > 0 ? (double)(total - avail) / total * 100.0 : 0;
                return (avail, total, pct);
            }
            catch { }
        }

        try
        {
            var info = GC.GetGCMemoryInfo();
            long total = info.TotalAvailableMemoryBytes;
            long used = Environment.WorkingSet;
            long avail = Math.Max(0, total - used);
            double pct = total > 0 ? (double)used / total * 100.0 : 0;
            return (avail, total, pct);
        }
        catch { return (0, 0, 0); }
    }

    private (long Avail, long Total) ReadDisk()
    {
        try
        {
            string probe = !string.IsNullOrWhiteSpace(options.GameDataDir) && Directory.Exists(options.GameDataDir)
                ? options.GameDataDir
                : options.OpsDataDir;
            string root = Path.GetPathRoot(Path.GetFullPath(probe)) ?? "/";
            var di = new DriveInfo(root);
            return (di.AvailableFreeSpace, di.TotalSize);
        }
        catch { return (0, 0); }
    }

    private (double RxPerSec, double TxPerSec) ReadNetworkRates(long nowMs)
    {
        long rx = 0, tx = 0;
        if (OperatingSystem.IsLinux() && File.Exists("/proc/net/dev"))
        {
            try
            {
                foreach (string line in File.ReadLines("/proc/net/dev").Skip(2))
                {
                    int colon = line.IndexOf(':');
                    if (colon <= 0) continue;
                    string iface = line[..colon].Trim();
                    if (iface == "lo") continue;
                    var parts = line[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 9)
                    {
                        rx += ParseLong(parts, 0);
                        tx += ParseLong(parts, 8);
                    }
                }
            }
            catch { }
        }
        else
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var st = ni.GetIPv4Statistics();
                    rx += st.BytesReceived;
                    tx += st.BytesSent;
                }
            }
            catch { }
        }

        double rxRate = 0, txRate = 0;
        if (hasPrevNet && nowMs > prevNetTickMs)
        {
            double sec = (nowMs - prevNetTickMs) / 1000.0;
            if (sec > 0.1)
            {
                rxRate = Math.Max(0, rx - prevRxBytes) / sec;
                txRate = Math.Max(0, tx - prevTxBytes) / sec;
            }
        }
        prevRxBytes = rx;
        prevTxBytes = tx;
        prevNetTickMs = nowMs;
        hasPrevNet = true;
        return (rxRate, txRate);
    }

    private static long ParseLong(string[] parts, int idx) =>
        idx < parts.Length && long.TryParse(parts[idx], out long v) ? v : 0;

    private static long ExtractKb(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && long.TryParse(parts[1], out long v) ? v : 0;
    }
}

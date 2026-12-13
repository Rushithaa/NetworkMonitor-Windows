using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;

namespace NetworkMonitor.Core;

public readonly record struct Bytes(long Download, long Upload)
{
    public long Total => Download + Upload;
    public static Bytes operator +(Bytes left, Bytes right) =>
        new(left.Download + right.Download, left.Upload + right.Upload);
}

public record InterfaceCounter(string Id, string Name, Bytes Total);
public record InterfaceTraffic(string Name, Bytes Delta, double DownloadPerSecond, double UploadPerSecond);
public record TrafficSample(string Network, IReadOnlyList<InterfaceTraffic> Interfaces, Bytes Delta,
    double DownloadPerSecond, double UploadPerSecond);

public sealed class TrafficSampler
{
    private Dictionary<string, InterfaceCounter> previous = new(StringComparer.Ordinal);
    private TimeSpan? previousTime;

    public TrafficSample Read() => Sample(Stopwatch.GetElapsedTime(0), ReadCounters());

    public TrafficSample Sample(TimeSpan time, IEnumerable<InterfaceCounter> counters)
    {
        var current = counters.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var elapsed = previousTime is { } last ? (time - last).TotalSeconds : 0;
        var rows = new List<InterfaceTraffic>();
        foreach (var item in current.Values.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var delta = elapsed > 0 && previous.TryGetValue(item.Id, out var old)
                ? new Bytes(Difference(item.Total.Download, old.Total.Download), Difference(item.Total.Upload, old.Total.Upload))
                : default;
            rows.Add(new(item.Name, delta, elapsed > 0 ? delta.Download / elapsed : 0, elapsed > 0 ? delta.Upload / elapsed : 0));
        }
        previous = current;
        previousTime = time;
        var network = rows.Count == 0 ? "Offline" : string.Join(" + ", rows.Select(r => r.Name));
        return new(network, rows, rows.Aggregate(default(Bytes), (total, row) => total + row.Delta),
            rows.Sum(r => r.DownloadPerSecond), rows.Sum(r => r.UploadPerSecond));
    }

    private static long Difference(long current, long old) => current >= old ? current - old : 0;

    public static IReadOnlyList<InterfaceCounter> ReadCounters()
    {
        var counters = new List<InterfaceCounter>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            try
            {
                var stats = adapter.GetIPStatistics();
                counters.Add(new(adapter.Id, adapter.Name, new(stats.BytesReceived, stats.BytesSent)));
            }
            catch (NetworkInformationException) { }
        }
        return counters;
    }
}

public record AppIdentity(string Name, string? Executable)
{
    public static AppIdentity Resolve(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            string? executable;
            try { executable = process.MainModule?.FileName; }
            catch (System.ComponentModel.Win32Exception) { executable = null; }
            return new(process.ProcessName, executable);
        }
        catch (ArgumentException) { return new($"PID {pid}", null); }
        catch (InvalidOperationException) { return new($"PID {pid}", null); }
        catch (System.ComponentModel.Win32Exception) { return new($"PID {pid}", null); }
    }

    public string Key => Executable is null ? Name : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Executable.ToUpperInvariant())));
}

public record AppTraffic(AppIdentity App, Bytes Bytes);

public sealed class ProcessTraffic
{
    private readonly object gate = new();
    private Dictionary<(int Pid, AppIdentity App), Bytes> pending = new();
    private readonly Dictionary<int, AppIdentity> identities = new();
    private readonly Func<int, AppIdentity> resolve;

    public ProcessTraffic(Func<int, AppIdentity>? resolve = null) => this.resolve = resolve ?? AppIdentity.Resolve;

    public void Add(int pid, int length, bool download)
    {
        if (pid < 0 || length <= 0) return;
        lock (gate)
        {
            if (!identities.TryGetValue(pid, out var app))
                identities[pid] = app = resolve(pid);
            var key = (pid, app);
            pending[key] = pending.GetValueOrDefault(key) + (download ? new Bytes(length, 0) : new Bytes(0, length));
        }
    }

    public void Forget(int pid)
    {
        lock (gate) identities.Remove(pid);
    }

    public IReadOnlyList<AppTraffic> Drain()
    {
        Dictionary<(int Pid, AppIdentity App), Bytes> collected;
        lock (gate)
        {
            collected = pending;
            pending = new();
        }
        return collected.GroupBy(x => x.Key.App).Select(g => new AppTraffic(g.Key,
            g.Aggregate(default(Bytes), (total, x) => total + x.Value))).OrderByDescending(x => x.Bytes.Total).ToArray();
    }
}

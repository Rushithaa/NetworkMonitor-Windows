using NetworkMonitor.Core;

namespace NetworkMonitor.Tests;

public class TrafficTests
{
    [Fact]
    public void SamplerCombinesInterfacesAndUsesActualElapsedTime()
    {
        var sampler = new TrafficSampler();
        Assert.Equal(default, sampler.Sample(TimeSpan.Zero,
            [new("a", "Ethernet", new(20, 10)), new("b", "Wi-Fi", new(10, 0))]).Delta);
        var sample = sampler.Sample(TimeSpan.FromSeconds(2),
            [new("a", "Ethernet", new(60, 24)), new("b", "Wi-Fi", new(30, 6))]);
        Assert.Equal("Ethernet + Wi-Fi", sample.Network);
        Assert.Equal(new Bytes(60, 20), sample.Delta);
        Assert.Equal(30, sample.DownloadPerSecond);
        Assert.Equal(10, sample.UploadPerSecond);
        Assert.Equal(10, sample.Interfaces[1].DownloadPerSecond);
    }

    [Fact]
    public void NewAndResetCountersDoNotInventTraffic()
    {
        var sampler = new TrafficSampler();
        sampler.Sample(TimeSpan.Zero, [new("a", "Ethernet", new(20, 10))]);
        var sample = sampler.Sample(TimeSpan.FromSeconds(1),
            [new("a", "Ethernet", new(3, 12)), new("b", "Wi-Fi", new(89, 6))]);
        Assert.Equal(new Bytes(0, 2), sample.Delta);
        Assert.Equal("Offline", sampler.Sample(TimeSpan.FromSeconds(2), []).Network);
    }

    [Fact]
    public void ProcessCountersCombineWorkersAndRespectPidReuse()
    {
        var app = new AppIdentity("Browser", @"C:\Browser.exe");
        var current = app;
        var traffic = new ProcessTraffic(_ => current);
        traffic.Add(1, 6, true);
        traffic.Add(2, 4, true);
        traffic.Add(2, 3, false);
        traffic.Add(-1, 100, true);
        traffic.Add(2, -4, false);
        current = new("Other", @"C:\Other.exe");
        traffic.Forget(2);
        traffic.Add(2, 2, false);
        Assert.Equal([new(app, new(10, 3)), new(current, new(0, 2))], traffic.Drain());
        Assert.Empty(traffic.Drain());
    }

    [Fact]
    public void AdapterSnapshotIsReadableOnWindows()
    {
        var counters = TrafficSampler.ReadCounters();
        Assert.Equal(counters.Count, counters.Select(c => c.Id).Distinct().Count());
        Assert.All(counters, c => Assert.True(c.Total.Download >= 0 && c.Total.Upload >= 0));
    }
}

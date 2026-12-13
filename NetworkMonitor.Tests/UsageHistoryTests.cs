using NetworkMonitor.Core;

namespace NetworkMonitor.Tests;

public class UsageHistoryTests
{
    [Fact]
    public void HistoryPersistsHourBucketsAndSeparatesDeviceAndAppTotals()
    {
        var file = Path.Combine(Path.GetTempPath(), $"nm-{Guid.NewGuid():N}.json");
        try
        {
            var now = new DateTimeOffset(2026, 1, 10, 13, 30, 0, TimeSpan.Zero);
            var app = new AppIdentity("Browser", @"C:\Browser.exe");
            var history = new UsageHistory(file);
            history.Record(now, "Ethernet", new(100, 40), [new(app, new(60, 10))]);
            history.Record(now.AddMinutes(5), "Ethernet", new(100, 30), [new(app, new(20, 20))]);
            history.Record(now, "Wi-Fi", new(50, 10), []);
            history.Record(now.AddDays(-400), "Retired", new(20, 1), []);
            history.Save(now);
            var reloaded = new UsageHistory(file);
            Assert.Equal(["Ethernet", "Wi-Fi"], reloaded.Networks());
            var start = now.AddDays(-1);
            var end = now.AddDays(1);
            Assert.Equal(new Bytes(200, 70), Assert.Single(reloaded.Query(start, end, "Ethernet")).Bytes);
            var byApp = Assert.Single(reloaded.Query(start, end, "Ethernet", byApp: true));
            Assert.Equal(new Bytes(80, 30), byApp.Bytes);
            Assert.Equal(13, byApp.Hour.Hour);
            Assert.DoesNotContain(@"C:\Browser.exe", File.ReadAllText(file));
            var chart = UsageHistory.Chart(reloaded.Query(start, end), new(2026, 1, 9), 2, TimeZoneInfo.Utc);
            Assert.Equal(default, chart[0].Bytes);
            Assert.Equal(new Bytes(250, 80), chart[1].Bytes);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void LocalHourBucketsDoNotDropTheFirstHalfHourOfTheDay()
    {
        var offset = TimeSpan.FromMinutes(330);
        var midnight = new DateTimeOffset(2026, 1, 10, 0, 0, 0, offset);
        var history = new UsageHistory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        history.Record(midnight.AddMinutes(1), "Wi-Fi", new(5, 2), []);
        var row = Assert.Single(history.Query(midnight, midnight.AddDays(1)));
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test +5:30", offset, "Test +5:30", "Test +5:30");
        Assert.Equal(new Bytes(5, 2), Assert.Single(UsageHistory.Chart([row], new(2026, 1, 10), 1, zone)).Bytes);
    }

    [Fact]
    public void CsvQuotesAndNeutralizesSpreadsheetFormulas()
    {
        var output = UsageHistory.Csv([new(DateTimeOffset.UnixEpoch, "Wi-Fi, free", "=\"name\"", "=\"name\"", new(2, 3))]).ToArray();
        Assert.Equal("hour_utc,network,app,download_bytes,upload_bytes", output[0]);
        Assert.EndsWith(",\"Wi-Fi, free\",\"'=\"\"name\"\"\",2,3", output[1]);
    }
}

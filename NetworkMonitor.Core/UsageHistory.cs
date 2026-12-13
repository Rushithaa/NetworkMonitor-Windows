using System.Globalization;
using System.Text.Json;

namespace NetworkMonitor.Core;

public record UsageEntry(DateTimeOffset Hour, string Network, string? AppKey, string? App, Bytes Bytes);
public record UsagePoint(DateOnly Date, Bytes Bytes);

public sealed class UsageHistory
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(366);
    private readonly string file;
    private readonly Dictionary<(DateTimeOffset Hour, string Network, string? AppKey), UsageEntry> rows;

    public UsageHistory(string file)
    {
        this.file = Path.GetFullPath(file);
        rows = (File.Exists(this.file)
            ? JsonSerializer.Deserialize<UsageEntry[]>(File.ReadAllText(this.file)) ?? []
            : []).ToDictionary(x => (x.Hour, x.Network, x.AppKey));
    }

    public void Record(DateTimeOffset time, string network, Bytes total, IEnumerable<AppTraffic> apps)
    {
        var hour = new DateTimeOffset(time.Year, time.Month, time.Day, time.Hour, 0, 0, time.Offset).ToUniversalTime();
        Add(hour, network, null, null, total);
        foreach (var app in apps)
            Add(hour, network, app.App.Key, app.App.Name, app.Bytes);
    }

    private void Add(DateTimeOffset hour, string network, string? key, string? app, Bytes bytes)
    {
        if (bytes.Total <= 0) return;
        var id = (hour, network, key);
        rows[id] = new(hour, network, key, app, (rows.TryGetValue(id, out var old) ? old.Bytes : default) + bytes);
    }

    public IReadOnlyList<UsageEntry> Query(DateTimeOffset from, DateTimeOffset to, string? network = null, bool byApp = false) =>
        rows.Values.Where(x => x.Hour >= from && x.Hour < to &&
            (network is null || x.Network == network) && (x.AppKey is not null) == byApp)
            .OrderBy(x => x.Hour).ToArray();

    public IReadOnlyList<string> Networks() => rows.Values.Select(x => x.Network).Distinct().Order().ToArray();

    public static IReadOnlyList<UsagePoint> Chart(IEnumerable<UsageEntry> entries, DateOnly start, int days, TimeZoneInfo zone)
    {
        var totals = entries.GroupBy(x => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(x.Hour, zone).DateTime))
            .ToDictionary(g => g.Key, g => g.Aggregate(default(Bytes), (sum, x) => sum + x.Bytes));
        return Enumerable.Range(0, days).Select(i => start.AddDays(i))
            .Select(date => new UsagePoint(date, totals.GetValueOrDefault(date))).ToArray();
    }

    public static IEnumerable<string> Csv(IEnumerable<UsageEntry> entries)
    {
        yield return "hour_utc,network,app,download_bytes,upload_bytes";
        foreach (var e in entries)
            yield return string.Create(CultureInfo.InvariantCulture,
                $"{e.Hour:O},{Escape(e.Network)},{Escape(e.App ?? "")},{e.Bytes.Download},{e.Bytes.Upload}");
    }

    private static string Escape(string text)
    {
        if (text.Length > 0 && "=+-@\t\r\n".Contains(text[0])) text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    public void Save(DateTimeOffset now)
    {
        foreach (var key in rows.Keys.Where(k => k.Hour < now - Retention).ToArray())
            rows.Remove(key);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + ".new";
        using (var stream = File.Create(temporary))
            JsonSerializer.Serialize(stream, rows.Values);
        File.Move(temporary, file, overwrite: true);
    }
}

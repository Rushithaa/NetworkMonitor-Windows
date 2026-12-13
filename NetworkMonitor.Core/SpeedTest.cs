using System.Diagnostics;
using System.Net.Http.Headers;

namespace NetworkMonitor.Core;

public record SpeedResult(TimeSpan Latency, double DownloadMbps, double UploadMbps);

public sealed class SpeedTest(HttpClient client)
{
    public const int DownloadBytes = 10_000_000;
    public const int UploadBytes = 2_000_000;
    private const string Service = "https://speed.cloudflare.com/";

    public async Task<SpeedResult> RunAsync(CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        token = deadline.Token;
        using (var warmup = await GetAsync(0, token).ConfigureAwait(false)) { }
        var latencies = new List<TimeSpan>();
        for (var i = 0; i < 3; i++)
        {
            var timer = Stopwatch.StartNew();
            using var ping = await GetAsync(0, token).ConfigureAwait(false);
            latencies.Add(timer.Elapsed);
        }

        var downloadTimer = Stopwatch.StartNew();
        using (var response = await GetAsync(DownloadBytes, token).ConfigureAwait(false))
        await using (var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
        {
            var buffer = new byte[64 * 1024];
            var remaining = DownloadBytes;
            while (remaining > 0)
            {
                var read = await body.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining)), token).ConfigureAwait(false);
                if (read == 0) throw new IOException("The speed-test download ended early.");
                remaining -= read;
            }
        }
        var download = Rate(DownloadBytes, downloadTimer.Elapsed);

        using var content = new ByteArrayContent(new byte[UploadBytes]);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var uploadTimer = Stopwatch.StartNew();
        using var upload = new HttpRequestMessage(HttpMethod.Post, Service + "__up") { Content = content };
        using var ack = await client.SendAsync(upload, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        ack.EnsureSuccessStatusCode();
        return new(latencies.Order().ElementAt(1), download, Rate(UploadBytes, uploadTimer.Elapsed));
    }

    private async Task<HttpResponseMessage> GetAsync(int bytes, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Service}__down?bytes={bytes}");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.IsSuccessStatusCode) return response;
        using (response) response.EnsureSuccessStatusCode();
        throw new InvalidOperationException();
    }

    private static double Rate(int bytes, TimeSpan elapsed) => 8d * bytes / 1_000_000 / Math.Max(elapsed.TotalSeconds, 0.000001);
}

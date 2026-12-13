using System.Net;
using NetworkMonitor.Core;

namespace NetworkMonitor.Tests;

public class SpeedTestTests
{
    [Fact]
    public async Task MeasuresDownloadAndUploadAndBoundsTraffic()
    {
        using var endpoint = new Endpoint();
        using var client = new HttpClient(endpoint);
        var result = await new SpeedTest(client).RunAsync(CancellationToken.None);
        Assert.Equal(4, endpoint.Probes);
        Assert.Equal(SpeedTest.DownloadBytes, endpoint.Download);
        Assert.Equal(SpeedTest.UploadBytes, endpoint.Upload);
        Assert.True(result.Latency > TimeSpan.Zero);
        Assert.True(result.DownloadMbps > 0 && result.UploadMbps > 0);
    }

    [Fact]
    public async Task RejectsPrematureDownloadAndDoesNotUpload()
    {
        using var endpoint = new Endpoint { Truncate = true };
        using var client = new HttpClient(endpoint);
        await Assert.ThrowsAsync<IOException>(() => new SpeedTest(client).RunAsync(CancellationToken.None));
        Assert.Equal(0, endpoint.Upload);
    }

    [Fact]
    public async Task HonorsCancellation()
    {
        using var client = new HttpClient(new Endpoint());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SpeedTest(client).RunAsync(new(true)));
    }

    private sealed class Endpoint : HttpMessageHandler
    {
        public int Probes, Download, Upload;
        public bool Truncate;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            await Task.Delay(5, token);
            Assert.Equal("speed.cloudflare.com", request.RequestUri!.Host);
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal("/__up", request.RequestUri.AbsolutePath);
                Upload = (await request.Content!.ReadAsByteArrayAsync(token)).Length;
            }
            else if (request.RequestUri.Query == "?bytes=0") Probes++;
            else Download = int.Parse(request.RequestUri.Query["?bytes=".Length..]);
            var count = request.Method == HttpMethod.Get && request.RequestUri.Query != "?bytes=0"
                ? Download - (Truncate ? 1 : 0) : 0;
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[count]) };
        }
    }
}

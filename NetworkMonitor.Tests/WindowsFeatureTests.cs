using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using NetworkMonitor.Core;

namespace NetworkMonitor.Tests;

public class WindowsFeatureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FindsLoopbackTcpAndUdpSocketsWithOwner(bool ipv6)
    {
        var address = ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        using var listener = new TcpListener(address, 0);
        listener.Start();
        using var client = new TcpClient(address.AddressFamily);
        await client.ConnectAsync(address, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var accepted = await listener.AcceptTcpClientAsync();
        using var udp = new UdpClient(new IPEndPoint(address, 0));
        var rows = Connections.Read();
        var row = Assert.Single(rows, r => r.Protocol == "TCP" && r.Local.Equals(client.Client.LocalEndPoint) &&
            r.Remote?.Equals(client.Client.RemoteEndPoint) == true && r.Pid == Environment.ProcessId);
        Assert.Equal("Established", row.State);
        Assert.NotEmpty(row.App.Name);
        Assert.Contains(rows, r => r.Protocol == "UDP" && r.Local.Equals(udp.Client.LocalEndPoint) &&
            r.Remote is null && r.Pid == Environment.ProcessId);
    }

    [Fact]
    public void FirewallOwnsOnlyItsNamedRuleAndIsIdempotent()
    {
        var rules = new MemoryFirewall();
        var firewall = new AppFirewall(rules);
        const string executable = @"C:\Test Browser.exe";
        firewall.Block(executable);
        firewall.Block(executable.ToUpperInvariant());
        Assert.Equal(executable, Assert.Single(firewall.BlockedExecutables()));
        Assert.Equal(AppFirewall.RuleName(executable), Assert.Single(rules.Items).Key);
        firewall.Unblock(executable.ToUpperInvariant());
        Assert.Empty(rules.Items);
        Assert.Throws<ArgumentException>(() => firewall.Block("browser.exe"));
    }

    [WindowsAdminFact]
    public void RealFirewallAddsAndRemovesAnIsolatedExecutableRuleWhenElevated()
    {
        var path = Path.Combine(Path.GetTempPath(), $"nm-test-{Guid.NewGuid():N}.exe");
        var firewall = new AppFirewall(new WindowsFirewallRules());
        try
        {
            File.Copy(Environment.ProcessPath!, path);
            firewall.Block(path);
            Assert.Contains(path, firewall.BlockedExecutables(), StringComparer.OrdinalIgnoreCase);
            firewall.Unblock(path);
            Assert.DoesNotContain(path, firewall.BlockedExecutables(), StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            firewall.Unblock(path);
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(ConnectionCost.Unrestricted, false)]
    [InlineData(ConnectionCost.Unknown, false)]
    [InlineData(ConnectionCost.Variable, true)]
    [InlineData(ConnectionCost.Unrestricted | ConnectionCost.Roaming, true)]
    [InlineData(ConnectionCost.Fixed | ConnectionCost.OverDataLimit, true)]
    public void HotspotProtectionFollowsWindowsCostUnlessOverridden(ConnectionCost cost, bool metered)
    {
        Assert.Equal(metered, NetworkCost.Protect(HotspotMode.FollowWindows, cost));
        Assert.True(NetworkCost.Protect(HotspotMode.AlwaysOn, cost));
        Assert.False(NetworkCost.Protect(HotspotMode.Off, cost));
    }

    [Fact]
    public void ReadsWindowsDefaultNetworkCost()
    {
        const uint known = 0xF0007;
        Assert.Equal(0u, (uint)NetworkCost.Read() & ~known);
    }

    [WindowsAdminFact]
    public async Task EtwAttributesLocalTrafficToTheSendingApplication()
    {
        var name = AppIdentity.Resolve(Environment.ProcessId).Name;
        var traffic = new ProcessTraffic(pid => new(pid == Environment.ProcessId ? name : $"PID {pid}", null));
        using var trace = new EtwTraffic(traffic);
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var sender = new UdpClient();
        var payload = new byte[1024];
        var sent = 0L;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (sent == 0 && !timeout.IsCancellationRequested)
        {
            await sender.SendAsync(payload, (IPEndPoint)receiver.Client.LocalEndPoint!);
            await receiver.ReceiveAsync(timeout.Token);
            await Task.Delay(500);
            sent += traffic.Drain().Where(x => x.App.Name == name).Sum(x => x.Bytes.Upload);
        }
        Assert.True(sent > 0, "ETW did not report a UDP upload for this process.");
    }

    private sealed class MemoryFirewall : IFirewallRules
    {
        public Dictionary<string, string> Items { get; } = new();
        public IReadOnlyList<string> BlockedExecutables() => Items.Values.ToArray();
        public void AddOutboundBlock(string name, string executable) => Items.Add(name, executable);
        public void Remove(string name) => Items.Remove(name);
    }
}

public sealed class WindowsAdminFactAttribute : FactAttribute
{
    public WindowsAdminFactAttribute()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            Skip = "Requires Windows administrator elevation.";
    }
}

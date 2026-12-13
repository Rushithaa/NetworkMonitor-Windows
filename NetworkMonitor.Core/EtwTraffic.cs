using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace NetworkMonitor.Core;

public sealed class EtwTraffic : IDisposable
{
    private readonly TraceEventSession session;
    private readonly Task reader;
    public Task Completion => reader;

    public EtwTraffic(ProcessTraffic target)
    {
        session = new TraceEventSession($"NetworkMonitor-{Environment.ProcessId}-{Guid.NewGuid():N}");
        try
        {
            session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP | KernelTraceEventParser.Keywords.Process);
            var kernel = session.Source.Kernel;
            kernel.TcpIpSend += e => target.Add(e.ProcessID, e.size, false);
            kernel.TcpIpRecv += e => target.Add(e.ProcessID, e.size, true);
            kernel.TcpIpSendIPV6 += e => target.Add(e.ProcessID, e.size, false);
            kernel.TcpIpRecvIPV6 += e => target.Add(e.ProcessID, e.size, true);
            kernel.UdpIpSend += e => target.Add(e.ProcessID, e.size, false);
            kernel.UdpIpRecv += e => target.Add(e.ProcessID, e.size, true);
            kernel.UdpIpSendIPV6 += e => target.Add(e.ProcessID, e.size, false);
            kernel.UdpIpRecvIPV6 += e => target.Add(e.ProcessID, e.size, true);
            kernel.ProcessStart += e => target.Forget(e.ProcessID);
            kernel.ProcessStop += e => target.Forget(e.ProcessID);
            reader = Task.Run(() => session.Source.Process());
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        session.Stop();
        try { reader.GetAwaiter().GetResult(); }
        finally { session.Dispose(); }
    }
}

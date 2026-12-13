using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace NetworkMonitor.Core;

public record Connection(string Protocol, IPEndPoint Local, IPEndPoint? Remote, string State, int Pid, AppIdentity App);

public static class Connections
{
    public static IReadOnlyList<Connection> Read()
    {
        var identities = new Dictionary<int, AppIdentity>();
        var rows = new List<Connection>();
        foreach (var ipv6 in new[] { false, true })
            foreach (var tcp in new[] { true, false })
                rows.AddRange(Parse(ReadTable(tcp, ipv6), tcp, ipv6, pid =>
                {
                    if (!identities.TryGetValue(pid, out var identity))
                        identities[pid] = identity = AppIdentity.Resolve(pid);
                    return identity;
                }));
        return rows.OrderBy(x => x.App.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Pid)
            .ThenBy(x => x.Protocol).ThenBy(x => x.Local.Port).ToArray();
    }

    private static byte[] ReadTable(bool tcp, bool ipv6)
    {
        const uint bufferTooSmall = 122;
        var length = 0;
        var family = ipv6 ? 23 : 2;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var data = new byte[length];
            var result = tcp ? GetExtendedTcpTable(data, ref length, false, family, 5, 0)
                : GetExtendedUdpTable(data, ref length, false, family, 1, 0);
            if (result == 0) return data;
            if (result == 50) return new byte[4];
            if (result != bufferTooSmall) throw new NetworkInformationException((int)result);
        }
        throw new NetworkInformationException((int)bufferTooSmall);
    }

    public static IReadOnlyList<Connection> Parse(ReadOnlySpan<byte> table, bool tcp, bool ipv6, Func<int, AppIdentity> resolve)
    {
        var stride = (tcp, ipv6) switch { (true, true) => 56, (true, false) => 24, (false, true) => 28, _ => 12 };
        if (table.Length < 4) throw new InvalidDataException("Missing connection table header.");
        var count = BinaryPrimitives.ReadUInt32LittleEndian(table);
        if (count > (table.Length - 4) / stride) throw new InvalidDataException("Truncated connection table.");
        var rows = new List<Connection>((int)count);
        for (var i = 0; i < count; i++)
        {
            var row = table.Slice(4 + i * stride, stride);
            var localOffset = tcp && !ipv6 ? 4 : 0;
            var state = tcp ? (TcpState)ReadInt(row, ipv6 ? 48 : 0) : TcpState.Unknown;
            var pid = ReadInt(row, stride - 4);
            rows.Add(new(tcp ? "TCP" : "UDP", Endpoint(row[localOffset..], ipv6),
                tcp && state != TcpState.Listen ? Endpoint(row[(ipv6 ? 24 : 12)..], ipv6) : null,
                tcp ? state.ToString() : "Bound", pid, resolve(pid)));
        }
        return rows;
    }

    private static int ReadInt(ReadOnlySpan<byte> row, int offset) => BinaryPrimitives.ReadInt32LittleEndian(row[offset..]);

    private static IPEndPoint Endpoint(ReadOnlySpan<byte> data, bool ipv6) =>
        new(ipv6 ? new IPAddress(data[..16], BinaryPrimitives.ReadUInt32LittleEndian(data[16..])) : new IPAddress(data[..4]),
            BinaryPrimitives.ReadUInt16BigEndian(data[(ipv6 ? 20 : 4)..]));

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable([Out] byte[] table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order,
        int family, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedUdpTable([Out] byte[] table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order,
        int family, int tableClass, uint reserved);
}

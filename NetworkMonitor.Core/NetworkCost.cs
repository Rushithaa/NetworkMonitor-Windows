using Windows.Networking.Connectivity;

namespace NetworkMonitor.Core;

[Flags]
public enum ConnectionCost : uint
{
    Unknown = 0, Unrestricted = 1, Fixed = 2, Variable = 4,
    OverDataLimit = 0x10000, BackgroundRestricted = 0x20000, Roaming = 0x40000, ApproachingDataLimit = 0x80000
}

public enum HotspotMode { FollowWindows, AlwaysOn, Off }

public static class NetworkCost
{
    public static bool IsMetered(ConnectionCost cost) =>
        (cost & (ConnectionCost.Fixed | ConnectionCost.Variable | ConnectionCost.OverDataLimit |
            ConnectionCost.BackgroundRestricted | ConnectionCost.Roaming | ConnectionCost.ApproachingDataLimit)) != 0;

    public static bool Protect(HotspotMode mode, ConnectionCost cost) =>
        mode == HotspotMode.AlwaysOn || (mode == HotspotMode.FollowWindows && IsMetered(cost));

    public static ConnectionCost Read()
    {
        var cost = NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost();
        if (cost is null) return ConnectionCost.Unknown;
        var result = cost.NetworkCostType switch
        {
            NetworkCostType.Unrestricted => ConnectionCost.Unrestricted,
            NetworkCostType.Fixed => ConnectionCost.Fixed,
            NetworkCostType.Variable => ConnectionCost.Variable,
            _ => ConnectionCost.Unknown
        };
        if (cost.OverDataLimit) result |= ConnectionCost.OverDataLimit;
        if (cost.Roaming) result |= ConnectionCost.Roaming;
        if (cost.ApproachingDataLimit) result |= ConnectionCost.ApproachingDataLimit;
        if (cost.BackgroundDataUsageRestricted) result |= ConnectionCost.BackgroundRestricted;
        return result;
    }
}

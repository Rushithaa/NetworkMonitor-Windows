using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace NetworkMonitor.Core;

public interface IFirewallRules
{
    IReadOnlyList<string> BlockedExecutables();
    void AddOutboundBlock(string name, string executable);
    void Remove(string name);
}

public sealed class AppFirewall(IFirewallRules rules)
{
    public const string Group = "NetworkMonitor for Windows";
    public IReadOnlyList<string> BlockedExecutables() => rules.BlockedExecutables();

    public void Block(string executable)
    {
        var path = Normalize(executable);
        if (!rules.BlockedExecutables().Contains(path, StringComparer.OrdinalIgnoreCase))
            rules.AddOutboundBlock(RuleName(path), path);
    }

    public void Unblock(string executable)
    {
        var path = Normalize(executable);
        if (rules.BlockedExecutables().Contains(path, StringComparer.OrdinalIgnoreCase))
            rules.Remove(RuleName(path));
    }

    private static string Normalize(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a fully qualified .exe path.");
        return Path.GetFullPath(path);
    }

    public static string RuleName(string path) => "NetworkMonitor-" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
}

public sealed class WindowsFirewallRules : IFirewallRules
{
    private static dynamic Create(string name) => Activator.CreateInstance(Type.GetTypeFromProgID(name, throwOnError: true)!)!;

    private static TResult WithRules<TResult>(Func<dynamic, TResult> action)
    {
        dynamic policy = Create("HNetCfg.FwPolicy2");
        try
        {
            dynamic collection = policy.Rules;
            try { return action(collection); }
            finally { Marshal.ReleaseComObject(collection); }
        }
        finally { Marshal.ReleaseComObject(policy); }
    }

    public IReadOnlyList<string> BlockedExecutables() => WithRules<IReadOnlyList<string>>(collection =>
    {
        var paths = new List<string>();
        foreach (dynamic rule in collection)
        {
            try
            {
                if ((string?)rule.Grouping == AppFirewall.Group && (string?)rule.ApplicationName is { } path &&
                    (string?)rule.Name == AppFirewall.RuleName(path) && (int)rule.Action == 0 &&
                    (int)rule.Direction == 2 && (bool)rule.Enabled)
                    paths.Add(path);
            }
            finally { Marshal.ReleaseComObject(rule); }
        }
        return paths.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    });

    public void AddOutboundBlock(string name, string executable) => WithRules(collection =>
    {
        dynamic rule = Create("HNetCfg.FWRule");
        try
        {
            rule.Name = name;
            rule.Description = $"Outbound traffic block for {Path.GetFileName(executable)}.";
            rule.ApplicationName = executable;
            rule.Grouping = AppFirewall.Group;
            rule.Protocol = 256;
            rule.Profiles = int.MaxValue;
            rule.Direction = 2;
            rule.Action = 0;
            rule.Enabled = true;
            collection.Add(rule);
            return true;
        }
        finally { Marshal.ReleaseComObject(rule); }
    });

    public void Remove(string name) => WithRules(collection =>
    {
        collection.Remove(name);
        return true;
    });
}

using System.Net;
using System.Net.NetworkInformation;

namespace MedicalTrading.Api.Backup;

/// <summary>
/// Whether a request comes from the Main Computer itself (the machine running the API): its address is a
/// loopback address or one of this computer's own network addresses (plan 01 Q1).
/// </summary>
internal static class RequestOrigin
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(1);
    private static (DateTime At, HashSet<IPAddress> Addresses) s_own = (DateTime.MinValue, []);

    public static bool IsLocal(HttpContext context)
    {
        var remote = context.Connection.RemoteIpAddress;
        if (remote is null) return false; // in-process test servers have no address: treat as remote
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        return IPAddress.IsLoopback(remote) || OwnAddresses().Contains(remote);
    }

    private static HashSet<IPAddress> OwnAddresses()
    {
        var cached = s_own;
        if (DateTime.UtcNow - cached.At < CacheFor)
            return cached.Addresses;

        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address.IsIPv4MappedToIPv6 ? a.Address.MapToIPv4() : a.Address)
            .ToHashSet();
        s_own = (DateTime.UtcNow, addresses);
        return addresses;
    }
}

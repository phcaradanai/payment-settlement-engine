using System.Net;
using System.Net.Sockets;

namespace Pse.Shared;

/// <summary>
/// Opens connections to addresses on the public internet and to nothing else. The name is resolved here and the connection goes to the
/// address that was checked, so a name that answers differently the second time (DNS rebinding) gains nothing.
/// </summary>
public static class PublicInternet
{
    private static readonly IPNetwork[] Special = [.. new[]
    {
        // Private, shared, local, documentation, benchmark, multicast and reserved ranges, from the IANA special-purpose registries.
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.0.0.0/24", "192.0.2.0/24", "192.88.99.0/24", "192.168.0.0/16",
        "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/4", "240.0.0.0/4",
        // Inside the public IPv6 range: protocol assignments with Teredo, documentation, and 6to4, which wraps any IPv4 address.
        "2001::/23", "2001:db8::/32", "2002::/16", "3fff::/20",
    }.Select(n => IPNetwork.Parse(n))];
    private static readonly IPNetwork GlobalV6 = IPNetwork.Parse("2000::/3");

    public static bool Contains(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetworkV6 && !GlobalV6.Contains(address)) return false;
        return !Special.Any(n => n.BaseAddress.AddressFamily == address.AddressFamily && n.Contains(address));
    }

    /// <summary>A URL that may belong to anyone: https on the usual port, a name and not an address, nothing hidden in front of it.</summary>
    public static bool MayBeAt(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.Port == 443 && uri.HostNameType == UriHostNameType.Dns && uri.UserInfo.Length == 0
        && uri.IdnHost.TrimEnd('.').Contains('.') && !Reserved.Any(end => uri.IdnHost.TrimEnd('.').EndsWith(end, StringComparison.OrdinalIgnoreCase));
    private static readonly string[] Reserved = [".local", ".localhost", ".internal", ".test", ".example", ".invalid", ".onion", ".arpa"];

    public static async ValueTask<Stream> ConnectAsync(string host, int port, Func<string, CancellationToken, Task<IPAddress[]>> resolve, Func<IPAddress, bool> isPublic, CancellationToken ct)
    {
        var addresses = await resolve(host, ct);
        // One private address among them is enough to refuse: nobody publishes that by accident.
        if (addresses.Length == 0 || !addresses.All(isPublic)) throw new HttpRequestException(HttpRequestError.ConnectionError, "not_public");
        return await ToAsync(new Socket(SocketType.Stream, ProtocolType.Tcp), s => s.ConnectAsync(addresses, port, ct));
    }

    public static ValueTask<Stream> ConnectAsync(DnsEndPoint to, CancellationToken ct) => ToAsync(new Socket(SocketType.Stream, ProtocolType.Tcp), s => s.ConnectAsync(to, ct));

    private static async ValueTask<Stream> ToAsync(Socket socket, Func<Socket, ValueTask> connect)
    {
        socket.NoDelay = true;
        try { await connect(socket); return new NetworkStream(socket, ownsSocket: true); }
        catch { socket.Dispose(); throw; }
    }
}

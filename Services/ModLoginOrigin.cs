using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using StackExchange.Redis;

namespace Coflnet.Sky.Commands.Shared;

/// <summary>Short-lived network origin for a mod login, shared by the socket and the web API.</summary>
public static class ModLoginOrigin
{
    // Configure the immediate ingress peers and a header those peers overwrite on every request.
    // An unknown proxy or missing header must never make two clients look like the same network.
    public static string Resolve(IConfiguration config, IPAddress peer, Func<string, string> header)
    {
        if (peer == null)
            return null;
        if (peer.IsIPv4MappedToIPv6)
            peer = peer.MapToIPv4();
        var proxies = config["MOD_LOGIN_TRUSTED_PROXIES"]?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (proxies?.Any(entry => IPAddress.TryParse(entry, out var address) ? address.Equals(peer)
            : IPNetwork.TryParse(entry, out var network) && network.PrefixLength > 0 && network.Contains(peer)) != true)
            return null;
        return NormalizeForwardedIp(header(config["MOD_LOGIN_IP_HEADER"] ?? "CF-Connecting-IP"));
    }

    public static async Task<string> ResolveAsync(IConfiguration config, IPAddress peer, Func<string, string> header)
    {
        var configuredIp = Resolve(config, peer, header);
        var gatewayDns = config["MOD_LOGIN_CLOUDFLARE_GATEWAY_DNS"];
        if (configuredIp != null || peer == null || string.IsNullOrWhiteSpace(gatewayDns))
            return configuredIp;
        var clientIp = NormalizeForwardedIp(header("CF-Connecting-IP"));
        if (clientIp == null)
            return null;
        // The configured headless Service selects only the cloudflared-only gateway pods.
        // Its A/AAAA records track pod rotation. The Service's virtual IP is not a peer.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            var peers = await Dns.GetHostAddressesAsync(gatewayDns, timeout.Token);
            return peers.Any(ip => ip.MapToIPv6().Equals(peer.MapToIPv6())) ? clientIp : null;
        }
        catch (SocketException) { return null; }
        catch (OperationCanceledException) { return null; }
    }

    private static string NormalizeForwardedIp(string value)
    {
        if (value == null || value.Contains('%') || !IPAddress.TryParse(value, out var ip))
            return null;
        return (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
    }

    private static RedisKey Key(string connectionId, Guid loginId) => $"mod-login-origin:{connectionId}:{loginId:N}";

    public static Task Record(IDatabase db, string connectionId, Guid loginId, string address) =>
        db == null || address == null ? Task.CompletedTask
            : db.StringSetAsync(Key(connectionId, loginId), address, TimeSpan.FromHours(1));

    public static async Task<bool> Matches(IDatabase db, string connectionId, Guid? loginId, string address)
    {
        if (address == null || loginId == null || db == null)
            return false;
        var origin = await db.StringGetAsync(Key(connectionId, loginId.Value));
        return origin.HasValue && (string)origin == address;
    }
}

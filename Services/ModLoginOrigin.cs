using System;
using System.Linq;
using System.Net;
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
        var value = header(config["MOD_LOGIN_IP_HEADER"] ?? "CF-Connecting-IP");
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

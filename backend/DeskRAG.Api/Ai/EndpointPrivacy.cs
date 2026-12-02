using System.Net;
using System.Net.Sockets;
using DeskRAG.Api.Options;
using Microsoft.Extensions.Options;

namespace DeskRAG.Api.Ai;

/// <summary>Decides whether an endpoint keeps data on the local machine / private network.</summary>
public static class EndpointPrivacy
{
    public static bool IsLocal(AiEndpointOptions endpoint) =>
        endpoint.TreatAsLocal ?? IsLocalUrl(endpoint.BaseUrl);

    public static bool IsLocalUrl(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)) return false;
        if (uri.IsLoopback) return true;

        var host = uri.IdnHost;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase)) return true;

        if (IPAddress.TryParse(host, out var ip)) return IsPrivateAddress(ip);

        // Single-label hosts ("llm", "llm-gateway") only resolve inside a private network / container network.
        return !host.Contains('.');
    }

    private static bool IsPrivateAddress(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 100 && b[1] is >= 64 and <= 127); // CGNAT / Tailscale
        }

        return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal;
    }

    public static string HostOf(string baseUrl) =>
        string.IsNullOrWhiteSpace(baseUrl) ? "(not configured)"
        : Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ? uri.Authority : "(invalid URL)";
}

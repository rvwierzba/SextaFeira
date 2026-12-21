using System.Net;
using System.Net.Sockets;

namespace SextaFeira.Infrastructure.Tools;

/// <summary>
/// Conexões que só alcançam a internet pública. O modelo escolhe as URLs que lê (às vezes sugeridas por uma página),
/// então ele não pode ser usado para acessar o roteador, este servidor ou outros aparelhos da rede (SSRF).
/// A checagem é no IP já resolvido, o que também cobre redirecionamentos e DNS malicioso.
/// </summary>
public static class PublicOnlyHandler
{
    public static SocketsHttpHandler Create() => new()
    {
        AutomaticDecompression = DecompressionMethods.All,
        UseProxy = false,
        ConnectCallback = async (context, ct) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
            var allowed = addresses.Where(IsPublic).ToArray();
            if (allowed.Length == 0) throw new HttpRequestException("Endereço da rede local ou inexistente: acesso bloqueado.");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        },
    };

    public static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return !(ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6Multicast || ip.Equals(IPAddress.IPv6Any));
        var b = ip.GetAddressBytes();
        return b[0] switch
        {
            0 or 10 or 127 or >= 224 => false,
            100 => b[1] is < 64 or > 127,
            169 => b[1] != 254,
            172 => b[1] is < 16 or > 31,
            192 => b[1] != 168,
            _ => true,
        };
    }
}

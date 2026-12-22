using System.Net;

namespace SextaFeira.WebApi.Hosting;

/// <summary>
/// Protege o servidor local de sites abertos no navegador e de outros aparelhos da rede:
/// 1. Só atende endereços conhecidos (impede DNS rebinding).
/// 2. Recusa pedidos vindos de outra origem, inclusive WebSocket, que o CORS não cobre.
/// 3. Configurações (chaves, servidores MCP = executar programas) só podem ser alteradas neste computador.
/// </summary>
public sealed class LocalAccessMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        if (!IsKnownHost(ctx.Request.Host.Host, LanCertificate.PublicHosts))
        {
            await RejectAsync(ctx, "Endereço não reconhecido. Se for o nome deste servidor na sua rede, defina PublicHosts.");
            return;
        }
        if (ctx.Request.Headers.Origin is { Count: > 0 } origin && !IsSameOrigin(origin.ToString(), ctx.Request.Host.Value))
        {
            await RejectAsync(ctx, "Origem não permitida.");
            return;
        }
        if (IsAdminRequest(ctx.Request) && !IsAdmin(ctx))
        {
            await RejectAsync(ctx, "Por segurança, configurações só podem ser alteradas no computador principal (http://localhost:5000).");
            return;
        }
        await next(ctx);
    }

    public static bool IsKnownHost(string host, IReadOnlyList<string> publicHosts) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || IPAddress.TryParse(host.Trim('[', ']'), out _)
        || host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)
        || host.Equals(Environment.MachineName + ".local", StringComparison.OrdinalIgnoreCase)
        || publicHosts.Contains(host, StringComparer.OrdinalIgnoreCase);

    public static bool IsSameOrigin(string origin, string? host) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri) && string.Equals(uri.Authority, host, StringComparison.OrdinalIgnoreCase);

    /// <summary>Este computador, ou qualquer aparelho se AllowRemoteAdmin=true (necessário em container).</summary>
    public static bool IsAdmin(HttpContext ctx) =>
        ctx.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip)
        || ctx.RequestServices.GetRequiredService<IConfiguration>().GetValue("AllowRemoteAdmin", false);

    private static bool IsAdminRequest(HttpRequest r) =>
        r.Path.StartsWithSegments("/api/connections") || r.Path.StartsWithSegments("/api/backup") || r.Path.StartsWithSegments("/api/mcp") // o arquivo de configuração pode conter tokens: nem leitura
        || (!HttpMethods.IsGet(r.Method) && (r.Path.StartsWithSegments("/api/settings") || r.Path.StartsWithSegments("/api/brain") || r.Path.StartsWithSegments("/api/engines")));

    private static Task RejectAsync(HttpContext ctx, string message)
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return ctx.Response.WriteAsJsonAsync(new { error = message });
    }
}

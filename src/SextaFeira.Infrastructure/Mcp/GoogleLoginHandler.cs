using System.Net.Http.Headers;
using System.Text;

namespace SextaFeira.Infrastructure.Mcp;

/// <summary>
/// Os servidores MCP do Google têm dois desvios do padrão que fazem a biblioteca recusar o login (conferido em 21/12/2026):
/// 1. o 401 aponta para o documento de outro recurso; sem a dica, ela usa o endereço padrão (RFC 9728), que está certo;
/// 2. o documento chama o emissor de "https://accounts.google.com/", e o próprio emissor se identifica sem a barra.
/// </summary>
internal sealed class GoogleLoginHandler(HttpMessageHandler? inner = null) : DelegatingHandler(inner ?? new SocketsHttpHandler())
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var response = await base.SendAsync(request, ct);
        if (response.Headers.WwwAuthenticate.Any(h => h.Parameter?.Contains("resource_metadata") == true))
        {
            response.Headers.WwwAuthenticate.Clear();
            response.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Bearer"));
        }
        if (response.IsSuccessStatusCode && request.RequestUri!.AbsolutePath.StartsWith("/.well-known/oauth-protected-resource"))
        {
            var json = await response.Content.ReadAsStringAsync(ct);
            response.Content = new StringContent(json.Replace("\"https://accounts.google.com/\"", "\"https://accounts.google.com\""), Encoding.UTF8, "application/json");
        }
        return response;
    }
}

using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Infrastructure.Mcp;

/// <summary>Login de um serviço que não tem servidor MCP (Spotify, LinkedIn): o OAuth 2 comum, direto na API dele.</summary>
/// <param name="Host">Como o serviço exige o endereço de volta: o Spotify recusa "localhost".</param>
/// <param name="Pkce">Dispensa o segredo do aplicativo: a prova é um código novo a cada login.</param>
public sealed record DirectLogin(string AuthorizeUrl, string TokenUrl, string Host, bool Pkce);

public sealed class DirectLogins(ConnectionStore store, LoginCallbacks callbacks, IHttpClientFactory http, Microsoft.Extensions.Configuration.IConfiguration config, SecretFiles? files = null)
{
    private readonly SecretFiles _files = files ?? new();
    private static readonly TimeSpan LoginTime = TimeSpan.FromMinutes(10);

    private sealed class Tokens
    {
        [JsonPropertyName("access_token")] public string Access { get; set; } = "";
        [JsonPropertyName("refresh_token")] public string? Refresh { get; set; }
        [JsonPropertyName("expires_in")] public int Seconds { get; set; }
        public DateTime ExpiresUtc { get; set; }
    }

    private sealed record Status(string State, string Detail, string? LoginUrl, CancellationTokenSource? Cts);
    private readonly ConcurrentDictionary<string, Status> _status = new();
    private readonly SemaphoreSlim _refreshing = new(1, 1);

    public string CallbackUrl(DirectLogin login) => $"http://{login.Host}:{config["HttpPort"] ?? "5000"}/oauth/callback";
    private static string FileOf(ServiceRecipe s) => Path.Combine(DataPaths.McpTokens, s.Id + ".json");

    public (string State, string Detail, string? LoginUrl) Describe(ServiceRecipe s) =>
        _status.TryGetValue(s.Id, out var now) ? (now.State, now.Detail, now.LoginUrl) : File.Exists(FileOf(s)) ? ("conectado", "", null) : ("precisa de login", "Entre na sua conta de novo.", null);

    public void Start(ServiceRecipe s)
    {
        if (_status.TryRemove(s.Id, out var old)) old.Cts?.Cancel();
        var cts = new CancellationTokenSource(LoginTime);
        var (keys, login) = (store.Secrets(s), s.Direct!);
        var (state, verifier) = (Random(), Random());
        var query = new Dictionary<string, string?>
        {
            ["response_type"] = "code", ["client_id"] = keys["clientId"], ["redirect_uri"] = CallbackUrl(login), ["state"] = state, ["scope"] = string.Join(' ', s.Scopes ?? []),
            ["code_challenge_method"] = login.Pkce ? "S256" : null, ["code_challenge"] = login.Pkce ? Url64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))) : null,
        };
        var url = $"{login.AuthorizeUrl}?{string.Join('&', query.Where(p => p.Value != null).Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value!)}"))}";
        _status[s.Id] = new("aguardando login", "Entre na sua conta pelo link.", url, cts);
        var back = callbacks.WaitAsync(new Uri(url), cts.Token);
        _ = Task.Run(async () =>
        {
            try
            {
                var code = (await back).Code ?? throw new InvalidOperationException("O serviço não devolveu o código do login.");
                var form = new Dictionary<string, string> { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = CallbackUrl(login) };
                if (login.Pkce) form["code_verifier"] = verifier;
                var (tokens, _) = await AskAsync(s, form, cts.Token);
                Save(s, tokens ?? throw new InvalidOperationException("O serviço não aceitou o login. Confira o cadastro e tente de novo."));
                if (!cts.IsCancellationRequested) _status.TryRemove(s.Id, out var _);
            }
            catch (Exception ex)
            {
                // Um login mais novo já tomou o lugar deste.
                if (_status.TryGetValue(s.Id, out var now) && now.Cts == cts)
                    _status[s.Id] = new("erro", ex is OperationCanceledException ? "Demorou demais. Tente entrar de novo." : ex is HttpRequestException ? "O serviço não respondeu. Confira a internet e tente de novo." : ex.Message, null, null);
            }
        }, CancellationToken.None);
    }

    public void Stop(ServiceRecipe s)
    {
        if (_status.TryRemove(s.Id, out var old)) old.Cts?.Cancel();
        File.Delete(FileOf(s));
    }

    /// <summary>Um token válido, renovado se preciso. Nulo se a pessoa ainda não entrou ou o acesso venceu.</summary>
    public async Task<string?> TokenAsync(ServiceRecipe s, CancellationToken ct)
    {
        await _refreshing.WaitAsync(ct);
        try
        {
            if (_files.Read(FileOf(s)) is not { } text || JsonSerializer.Deserialize<Tokens>(text) is not { } saved) return null;
            if (saved.ExpiresUtc > DateTime.UtcNow.AddMinutes(1)) return saved.Access;
            var (fresh, denied) = saved.Refresh is { } r ? await AskAsync(s, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = r }, ct) : (null, true);
            if (fresh != null) { fresh.Refresh ??= saved.Refresh; Save(s, fresh); return fresh.Access; }
            // Só apaga quando o serviço diz que não vale mais. Uma falha de rede não custa um login novo.
            if (denied) File.Delete(FileOf(s));
            return null;
        }
        catch (JsonException) { return null; }
        finally { _refreshing.Release(); }
    }

    private async Task<(Tokens? Tokens, bool Denied)> AskAsync(ServiceRecipe s, Dictionary<string, string> form, CancellationToken ct)
    {
        var keys = store.Secrets(s);
        if (!keys.TryGetValue("clientId", out var id) || !s.Direct!.Pkce && !keys.ContainsKey("clientSecret")) return (null, false); // login salvo, mas sem as chaves
        form["client_id"] = id;
        if (!s.Direct!.Pkce) form["client_secret"] = keys["clientSecret"];
        using var response = await http.CreateClient("open-data").PostAsync(s.Direct.TokenUrl, new FormUrlEncodedContent(form), ct);
        if (!response.IsSuccessStatusCode) return (null, response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized);
        var tokens = JsonSerializer.Deserialize<Tokens>(await response.Content.ReadAsStringAsync(ct));
        if (tokens is not { Access.Length: > 0 }) return (null, false);
        tokens.ExpiresUtc = DateTime.UtcNow.AddSeconds(tokens.Seconds);
        return (tokens, false);
    }

    private void Save(ServiceRecipe s, Tokens tokens) => _files.Write(FileOf(s), JsonSerializer.Serialize(tokens));

    private static string Random() => Url64(RandomNumberGenerator.GetBytes(48));
    private static string Url64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

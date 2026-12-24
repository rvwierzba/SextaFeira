using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Authentication;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Infrastructure.Mcp;

/// <summary>
/// O que o QR code leva do computador para o celular: a chave do Gemma, os cadastros dos serviços e o acesso ao Google.
/// Nomes de uma letra porque cada byte deixa o código mais difícil de ler.
/// </summary>
public sealed class PhonePass
{
    public const int MaxBytes = 1200; // cabe num código que a câmera do celular ainda lê

    [JsonPropertyName("k")] public string? Key { get; set; }
    /// <summary>Cadastros, por serviço.</summary>
    [JsonPropertyName("s")] public Dictionary<string, Dictionary<string, string>>? Secrets { get; set; }
    /// <summary>O acesso ao Google. Vale nos dois aparelhos; o do Spotify muda a cada uso e não pode ser dividido.</summary>
    [JsonPropertyName("g")] public string? Google { get; set; }

    private static readonly JsonSerializerOptions Short = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static async Task<string?> CreateAsync(ISettingsStore settings, ConnectionStore store, SecretFiles files, CancellationToken ct)
    {
        var secrets = ServiceCatalog.All.GroupBy(s => s.SecretsId).Select(g => (g.Key, Values: store.Secrets(g.First()))).Where(s => s.Values.Count > 0).ToDictionary(s => s.Key, s => new Dictionary<string, string>(s.Values));
        var google = store.Connected().Any(s => s.Group == ServiceCatalog.Google) ? (await new FileTokenCache(McpManager.GoogleTokens, files).GetTokensAsync(ct))?.RefreshToken : null;
        var pass = new PhonePass { Key = settings.Current.Gemini.ApiKey is { Length: > 0 } key ? key : null, Secrets = secrets.Count > 0 ? secrets : null, Google = google };
        return pass is { Key: null, Secrets: null } ? null : JsonSerializer.Serialize(pass, Short);
    }

    /// <summary>Nulo se não é um código dela. Valores estranhos ficam de fora.</summary>
    public static PhonePass? Read(string text)
    {
        if (text.Length > MaxBytes * 2) return null;
        try
        {
            if (JsonSerializer.Deserialize<PhonePass>(text) is not { } pass) return null;
            static bool Clean(string? v) => v is { Length: > 0 and <= 600 } && v.All(c => c is > ' ' and <= '~');
            if (!Clean(pass.Key)) pass.Key = null;
            if (!Clean(pass.Google)) pass.Google = null;
            pass.Secrets = pass.Secrets?.Where(s => ServiceCatalog.All.FirstOrDefault(r => r.SecretsId == s.Key) is { } r && s.Value != null && r.Fields.All(f => Clean(s.Value.GetValueOrDefault(f.Id)))).ToDictionary();
            return pass is { Key: null, Secrets: null or { Count: 0 } } ? null : pass;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Guarda os cadastros e o acesso ao Google. Devolve o que já conectou e o que ainda pede um toque em Entrar.</summary>
    public async Task<(List<string> On, List<string> Missing)> SaveAsync(ConnectionStore store, SecretFiles files, CancellationToken ct)
    {
        var (on, missing) = (new List<string>(), new List<string>());
        foreach (var (id, values) in Secrets ?? [])
        {
            var services = ServiceCatalog.All.Where(s => s.SecretsId == id).ToList();
            var typed = values.ToDictionary(v => v.Key, v => (string?)v.Value);
            var name = id == ServiceCatalog.Google ? "Google" : services[0].Name;
            if (id == ServiceCatalog.Google && Google != null)
            {
                // Já vencido: o primeiro uso troca por um novo, só deste aparelho.
                await new FileTokenCache(McpManager.GoogleTokens, files).StoreTokensAsync(new TokenContainer { AccessToken = "vencido", RefreshToken = Google, TokenType = "Bearer", ExpiresIn = 1, ObtainedAt = DateTimeOffset.UtcNow.AddDays(-1) }, ct);
                foreach (var s in services) store.Save(s, typed);
                on.Add(name);
            }
            else if (services[0].Fields.Any(f => f.Id == "token")) { store.Save(services[0], typed); on.Add(name); }
            else { store.Keep(services[0], typed); missing.Add(name); }
        }
        return (on, missing);
    }
}

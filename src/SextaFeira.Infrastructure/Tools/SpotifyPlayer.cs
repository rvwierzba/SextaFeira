using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Mcp;

namespace SextaFeira.Infrastructure.Tools;

/// <summary>
/// O miniplayer: mostra e controla o Spotify da pessoa, no aparelho dela que estiver tocando. Só pelos botões: a política do
/// Spotify proíbe assistente que use a API dele por voz, então nenhuma ferramenta recebe esta classe.
/// </summary>
public sealed class SpotifyPlayer(IHttpClientFactory http, DirectLogins logins, Microsoft.Extensions.Configuration.IConfiguration config)
{
    private static ServiceRecipe Recipe => ServiceCatalog.All.First(s => s.Id == "spotify");
    private const HttpStatusCode None = 0;

    /// <param name="Volume">Nulo = este aparelho não deixa mudar o volume por aqui.</param>
    public sealed record Now(bool Playing, string Title, string Artist, string? Cover, long ProgressMs, long DurationMs, int? Volume, string Device, string? Link = null);

    public bool Connected => logins.Describe(Recipe).State == "conectado";

    private readonly SemaphoreSlim _asking = new(1, 1);
    private (Now? Value, long At) _now = (null, long.MinValue);

    /// <summary>O que está tocando. Nulo se nada. Várias telas perguntam ao mesmo tempo, e o Spotify limita os pedidos: vale por 2 s.</summary>
    public async Task<Now?> NowAsync(CancellationToken ct, bool fresh = false)
    {
        await _asking.WaitAsync(ct);
        try
        {
            if (!fresh && Environment.TickCount64 - _now.At is >= 0 and < 2000) return _now.Value;
            if (!Connected || await logins.TokenAsync(Recipe, ct) is not { } token) return null;
            var (status, s) = await SendAsync(HttpMethod.Get, "me/player?additional_types=track,episode", null, token, ct);
            if (status is not (HttpStatusCode.OK or HttpStatusCode.NoContent)) return _now.Value; // limite ou rede: fica o último que se sabe
            _now = (status == HttpStatusCode.OK ? ReadNow(s) : null, Environment.TickCount64);
            return _now.Value;
        }
        finally { _asking.Release(); }
    }

    internal static Now? ReadNow(JsonElement s)
    {
        if (s.ValueKind != JsonValueKind.Object || !s.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object) return null;
        var device = s.TryGetProperty("device", out var d) && d.ValueKind == JsonValueKind.Object ? d : default;
        var can = device.ValueKind == JsonValueKind.Object && (!device.TryGetProperty("supports_volume", out var v) || v.ValueKind != JsonValueKind.False);
        var from = item.TryGetProperty("album", out var album) ? album : item; // podcast não tem álbum
        var cover = Items(from, "images").Select(i => Text(i, "url")).Where(u => u.StartsWith("https://i.scdn.co/", StringComparison.Ordinal)).LastOrDefault();
        var by = string.Join(", ", Items(item, "artists").Select(a => Text(a, "name")).Take(3));
        return new(s.TryGetProperty("is_playing", out var p) && p.ValueKind == JsonValueKind.True, Text(item, "name"), by.Length > 0 ? by : item.TryGetProperty("show", out var show) ? Text(show, "name") : "",
            cover, Number(s, "progress_ms"), Number(item, "duration_ms"), can && Number(device, "volume_percent", -1) is >= 0 and var level ? (int)level : null, Text(device, "name"),
            item.TryGetProperty("external_urls", out var urls) && Text(urls, "spotify") is { } link && link.StartsWith("https://open.spotify.com/", StringComparison.Ordinal) ? link : null);
    }

    /// <summary>Pausa, troca de faixa e volume. Falso = não há música do Spotify para controlar, ou o aparelho não deixa.</summary>
    /// <param name="amount">Volume de 0 a 100, em "volume"; quanto mudar, em "volume_up" e "volume_down".</param>
    public async Task<bool> DoAsync(string action, int amount, CancellationToken ct)
    {
        if (await NowAsync(ct, fresh: true) is not { } now || await logins.TokenAsync(Recipe, ct) is not { } token) return false;
        var level = action switch { "volume" => amount, "volume_up" => now.Volume + amount, "volume_down" => now.Volume - amount, "mute" => 0, _ => (int?)0 };
        if (level == null || action is "volume" or "mute" && now.Volume == null) return false;
        var (method, path) = action switch
        {
            "play" => (HttpMethod.Put, "play"),
            "pause" => (HttpMethod.Put, "pause"),
            "play_pause" => (HttpMethod.Put, now.Playing ? "pause" : "play"),
            "seek" => (HttpMethod.Put, $"seek?position_ms={Math.Clamp(amount, 0, now.DurationMs)}"),
            "next" => (HttpMethod.Post, "next"),
            "previous" => (HttpMethod.Post, "previous"),
            "volume" or "volume_up" or "volume_down" or "mute" => (HttpMethod.Put, $"volume?volume_percent={Math.Clamp(level.Value, 0, 100)}"),
            _ => (HttpMethod.Get, ""),
        };
        if (path.Length == 0) return false;
        var (status, _) = await SendAsync(method, $"me/player/{path}", null, token, ct);
        _now = (_now.Value, long.MinValue); // a próxima pergunta já mostra a mudança
        return (int)status is >= 200 and < 300;
    }

    private static IEnumerable<JsonElement> Items(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object) : [];
    private static string Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static long Number(JsonElement e, string name, long otherwise = 0) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : otherwise;

    private async Task<(HttpStatusCode, JsonElement)> SendAsync(HttpMethod method, string path, object? body, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, $"{config["ServiceUrls:spotify"] ?? "https://api.spotify.com/v1"}/{path}") { Content = body != null ? JsonContent.Create(body) : method == HttpMethod.Get ? null : new ByteArrayContent([]) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await http.CreateClient("open-data").SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            try { return (response.StatusCode, text.Length > 0 ? JsonSerializer.Deserialize<JsonElement>(text) : default); }
            catch (JsonException) { return (response.StatusCode, default); }
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException && !ct.IsCancellationRequested) { return (None, default); }
    }
}

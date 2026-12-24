using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Mcp;

namespace SextaFeira.Infrastructure.Tools;

/// <summary>Toca e controla o Spotify da pessoa, no aparelho dela que estiver aberto. A mesma classe na web e no aplicativo.</summary>
public sealed class SpotifyPlayer(IHttpClientFactory http, DirectLogins logins, Microsoft.Extensions.Configuration.IConfiguration config)
{
    private static ServiceRecipe Recipe => ServiceCatalog.All.First(s => s.Id == "spotify");
    private const HttpStatusCode None = 0;

    /// <param name="Handled">Falso = o Spotify não resolveu; vale abrir o programa no computador.</param>
    public sealed record Played(bool Handled, string Text);

    /// <param name="Volume">Nulo = este aparelho não deixa mudar o volume por aqui.</param>
    public sealed record Now(bool Playing, string Title, string Artist, string? Cover, long ProgressMs, long DurationMs, int? Volume, string Device);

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
            cover, Number(s, "progress_ms"), Number(item, "duration_ms"), can && Number(device, "volume_percent", -1) is >= 0 and var level ? (int)level : null, Text(device, "name"));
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

    public async Task<Played> PlayAsync(string query, CancellationToken ct)
    {
        if (await logins.TokenAsync(Recipe, ct) is not { } token) return new(false, "");
        var (status, found) = await SendAsync(HttpMethod.Get, $"search?q={Uri.EscapeDataString(query)}&type=track,artist,playlist&limit=5&market=from_token", null, token, ct);
        if (status != HttpStatusCode.OK || Choose(query, found) is not { } pick) return new(false, "");

        object body = pick.Uri.Contains(":track:") ? new { uris = new[] { pick.Uri } } : new { context_uri = pick.Uri };
        (status, _) = await SendAsync(HttpMethod.Put, "me/player/play", body, token, ct);
        if (status == HttpStatusCode.NotFound)
        {
            // Aberto, mas parado há um tempo: precisa dizer em qual aparelho.
            var (_, devices) = await SendAsync(HttpMethod.Get, "me/player/devices", null, token, ct);
            var device = Items(devices, "devices").Where(d => Text(d, "id").Length > 0).Select(d => Text(d, "id")).FirstOrDefault();
            if (device == null) return new(false, "");
            (status, _) = await SendAsync(HttpMethod.Put, $"me/player/play?device_id={Uri.EscapeDataString(device)}", body, token, ct);
        }
        _now = (_now.Value, long.MinValue);
        return (int)status is >= 200 and < 300 ? new(true, $"Tocando {pick.Name}.") : new(false, "");
    }

    /// <summary>"Legião Urbana" é o artista; "playlist de treino", a playlist; o resto, a primeira música.</summary>
    internal static (string Uri, string Name)? Choose(string query, JsonElement found)
    {
        var wanted = WakeWord.Normalize(query);
        List<JsonElement> List(string kind) => found.ValueKind == JsonValueKind.Object && found.TryGetProperty(kind, out var box) ? Items(box, "items").Where(i => Text(i, "uri").StartsWith("spotify:")).ToList() : [];
        var (tracks, artists, lists) = (List("tracks"), List("artists"), List("playlists"));
        if (artists.FirstOrDefault(a => WakeWord.Normalize(Text(a, "name")) == wanted) is { ValueKind: JsonValueKind.Object } artist) return (Text(artist, "uri"), Text(artist, "name"));
        if (wanted.Contains("playlist") && lists.Count > 0) return (Text(lists[0], "uri"), $"a playlist {Text(lists[0], "name")}");
        if (tracks.Count == 0) return null;
        var by = Items(tracks[0], "artists").Select(a => Text(a, "name")).FirstOrDefault();
        return (Text(tracks[0], "uri"), by == null ? Text(tracks[0], "name") : $"{Text(tracks[0], "name")}, de {by}");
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

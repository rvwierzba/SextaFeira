using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using SextaFeira.Application.Agent;
using SextaFeira.Infrastructure.Mcp;

namespace SextaFeira.Infrastructure.Tools;

/// <summary>Toca pelo Spotify da pessoa, no aparelho dela que estiver aberto.</summary>
public sealed class SpotifyPlayer(IHttpClientFactory http, DirectLogins logins, Microsoft.Extensions.Configuration.IConfiguration config)
{
    private static ServiceRecipe Recipe => ServiceCatalog.All.First(s => s.Id == "spotify");

    /// <param name="Handled">Falso = o Spotify não resolveu; vale abrir o programa no computador.</param>
    public sealed record Played(bool Handled, string Text);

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
    private static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private async Task<(HttpStatusCode, JsonElement)> SendAsync(HttpMethod method, string path, object? body, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, $"{config["ServiceUrls:spotify"] ?? "https://api.spotify.com/v1"}/{path}") { Content = body == null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.CreateClient("open-data").SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        try { return (response.StatusCode, text.Length > 0 ? JsonSerializer.Deserialize<JsonElement>(text) : default); }
        catch (JsonException) { return (response.StatusCode, default); }
    }
}

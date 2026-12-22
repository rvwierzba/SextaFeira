using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Infrastructure.Tools;

public enum PlaceSource { Device, Told, Provider }

/// <param name="Accuracy">Em metros; só quando veio do aparelho.</param>
public sealed record Place(string Name, double Latitude, double Longitude, PlaceSource Source, double Accuracy = 0);

/// <summary>
/// Onde a pessoa está, do mais certo para o menos: o aparelho (com permissão), a cidade que ela informou e, por último, o provedor
/// de internet, que costuma apontar para a cidade errada. A posição exata fica só na memória; para fora vai arredondada (uns 1 km).
/// </summary>
public sealed class PlaceFinder(IHttpClientFactory http, ILocator? locator = null, string? path = null)
{
    private const double Usable = 10_000; // raio maior que isso é palpite pela rede, não localização
    private readonly string _path = path ?? DataPaths.Place;
    private readonly ConcurrentDictionary<string, string> _names = new();

    public async Task<Place?> FindAsync(string? deviceId, bool ask, CancellationToken ct)
    {
        var told = JsonFile.Read<Place>(_path);
        if (locator != null && await locator.WhereAsync(deviceId, ask || told == null, ct) is { Accuracy: <= Usable } at)
        {
            var (lat, lon) = (Math.Round(at.Latitude, 2), Math.Round(at.Longitude, 2));
            return new(await NameAsync(lat, lon, ct) ?? "", lat, lon, PlaceSource.Device, at.Accuracy);
        }
        if (told != null) return told;
        var ip = await http.CreateClient("web").GetFromJsonAsync<JsonElement>("https://ipwho.is/?fields=city,region,latitude,longitude,success", ct);
        return ip.TryGetProperty("success", out var ok) && ok.GetBoolean()
            ? new($"{ip.GetProperty("city").GetString()}, {ip.GetProperty("region").GetString()}", ip.GetProperty("latitude").GetDouble(), ip.GetProperty("longitude").GetDouble(), PlaceSource.Provider) : null;
    }

    /// <summary>A cidade pelo nome. A fala não traz a grafia: "Itajay" é Itajaí.</summary>
    public async Task<Place?> CityAsync(string name, CancellationToken ct)
    {
        foreach (var spelled in new[] { name, Regex.Replace(name, "y", "i", RegexOptions.IgnoreCase) }.Distinct())
        {
            var found = await http.CreateClient("web").GetFromJsonAsync<JsonElement>(
                $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(spelled)}&count=1&language=pt&format=json", ct);
            if (!found.TryGetProperty("results", out var results) || results.GetArrayLength() == 0) continue;
            var r = results[0];
            var state = r.TryGetProperty("admin1", out var a) ? a.GetString() : null;
            return new(state is { Length: > 0 } ? $"{r.GetProperty("name").GetString()}, {state}" : r.GetProperty("name").GetString()!,
                r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble(), PlaceSource.Told);
        }
        return null;
    }

    public IEnumerable<ITool> GetTools()
    {
        yield return new FunctionTool("builtin", "where_am_i", "Diz onde a pessoa está.", FunctionTool.NoParams, async (_, c, ct) => await FindAsync(c.DeviceId, ask: true, ct) switch
        {
            { Source: PlaceSource.Device } p => $"Você está {(p.Name.Length > 0 ? $"em {p.Name}" : "num lugar que eu achei no mapa, mas não consegui o nome da cidade")}. O aparelho me deu isso com margem de {Margin(p.Accuracy)}.",
            { Source: PlaceSource.Told } p => $"Pelo que você me contou, em {p.Name}. Para eu saber na hora, libere a localização neste aparelho.",
            { } p => $"Não sei ao certo. Pelo provedor de internet parece {p.Name}, mas isso erra bastante. Libere a localização na tela ou me diga a sua cidade.",
            null => "Não consegui descobrir. Libere a localização na tela ou me diga a sua cidade.",
        }) { Hidden = true, AnswersDirectly = true };

        yield return new FunctionTool("builtin", "set_place", "Guarda a cidade da pessoa.", """{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""", async (a, _, ct) =>
        {
            if (await CityAsync(a.Required("city"), ct) is not { } place) return $"Não achei {a.Required("city")} no mapa. Me diz a cidade de novo?";
            JsonFile.Write(_path, place);
            return $"Anotado: {place.Name}. Uso essa cidade quando o aparelho não me disser onde você está.";
        }) { Hidden = true, AnswersDirectly = true };
    }

    private static string Margin(double meters) => meters < 1000 ? $"uns {Math.Max(10, Math.Round(meters / 10) * 10):0} metros" : $"uns {Math.Ceiling(meters / 1000):0} quilômetros";

    // Nominatim (OpenStreetMap): poucas consultas, identificadas e guardadas. Regras: https://operations.osmfoundation.org/policies/nominatim/
    private async Task<string?> NameAsync(double lat, double lon, CancellationToken ct)
    {
        var inv = CultureInfo.InvariantCulture;
        var key = $"lat={lat.ToString(inv)}&lon={lon.ToString(inv)}";
        if (_names.TryGetValue(key, out var known)) return known;
        try
        {
            var found = await http.CreateClient("open-data").GetFromJsonAsync<JsonElement>($"https://nominatim.openstreetmap.org/reverse?{key}&format=jsonv2&zoom=10&accept-language=pt-BR", ct);
            if (!found.TryGetProperty("address", out var address)) return null;
            string? Part(params string[] names) => names.Select(n => address.TryGetProperty(n, out var v) ? v.GetString() : null).FirstOrDefault(v => v != null);
            if (Part("city", "town", "municipality", "village") is not { } city) return null;
            return _names[key] = Part("state") is { } state ? $"{city}, {state}" : city;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is TaskCanceledException && !ct.IsCancellationRequested) { return null; } // sem o nome, a previsão sai do mesmo jeito
    }
}

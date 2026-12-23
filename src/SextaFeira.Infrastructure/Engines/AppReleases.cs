using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace SextaFeira.Infrastructure.Engines;

public sealed record AppRelease(Version Version, ModelFile Package, string Notes);

/// <summary>
/// Versões do aplicativo publicadas no GitHub. O endereço é fixo e o arquivo é conferido pelo SHA-256 que o GitHub calcula;
/// além disso, o Android só aceita uma atualização assinada com a mesma chave da versão instalada.
/// </summary>
public sealed class AppReleases(IHttpClientFactory http)
{
    private const string Repository = "rvwierzba/SextaFeira";
    public const string TagPrefix = "android-v";
    private const string Asset = "SextaFeira.apk", Card = "versao.json";
    private const long MaxSize = 300_000_000;

    /// <summary>A versão mais nova que a atual, ou nulo se não há.</summary>
    public async Task<AppRelease?> NewerThanAsync(Version current, CancellationToken ct = default)
    {
        var client = http.CreateClient("open-data");
        // Primeiro a ficha publicada junto com o APK: a API do GitHub só aceita 60 consultas por hora de cada rede, e a rede
        // do celular é dividida com muita gente.
        try
        {
            var card = await client.GetFromJsonAsync<JsonElement>($"https://github.com/{Repository}/releases/latest/download/{Card}", ct);
            if (FromCard(card) is { } found) return found.Version > current ? found : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or KeyNotFoundException || (ex is OperationCanceledException && !ct.IsCancellationRequested)) { }
        var list = await client.GetFromJsonAsync<JsonElement>($"https://api.github.com/repos/{Repository}/releases?per_page=20", ct);
        return Newest(list, current);
    }

    /// <summary>{"version":"0.4.1","size":1,"sha256":"...","notes":"..."}. O endereço do APK não vem dela: é sempre o nosso.</summary>
    internal static AppRelease? FromCard(JsonElement card)
    {
        if (!Version.TryParse(card.GetProperty("version").GetString(), out var version)) return null;
        var (size, sha) = (card.GetProperty("size").GetInt64(), card.GetProperty("sha256").GetString() ?? "");
        if (size is <= 0 or > MaxSize || sha.Length != 64 || !sha.All(char.IsAsciiHexDigitLower)) return null;
        var tag = TagPrefix + version;
        return new(version, new ModelFile(tag, $"SextaFeira-{version}.apk", $"https://github.com/{Repository}/releases/download/{tag}/{Asset}", size, sha), card.GetProperty("notes").GetString() ?? "");
    }

    /// <summary>O motivo, em palavras que ajudam a pessoa a resolver.</summary>
    public static string Why(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests } => "O GitHub limitou as consultas desta rede. Troque entre Wi-Fi e dados móveis, ou tente daqui a uma hora.",
        HttpRequestException { StatusCode: { } code } => $"O GitHub respondeu com erro {(int)code}. Tente daqui a pouco.",
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => "A conexão segura com o GitHub falhou. Confira a data e a hora do celular, ou troque de rede.",
        HttpRequestException => "Não alcancei o GitHub. Confira a internet ou troque entre Wi-Fi e dados móveis.",
        OperationCanceledException => "O GitHub demorou demais para responder. Tente de novo ou troque de rede.",
        _ => "Não entendi a resposta do GitHub. Toque em \"Copiar medidas\" e me mande o texto.",
    };

    internal static AppRelease? Newest(JsonElement releases, Version current) => releases.EnumerateArray()
        .Where(r => !r.GetProperty("draft").GetBoolean() && !r.GetProperty("prerelease").GetBoolean())
        .Select(Read).OfType<AppRelease>().Where(r => r.Version > current).MaxBy(r => r.Version);

    private static AppRelease? Read(JsonElement release)
    {
        var tag = release.GetProperty("tag_name").GetString() ?? "";
        if (!tag.StartsWith(TagPrefix, StringComparison.Ordinal) || !Version.TryParse(tag[TagPrefix.Length..], out var version)) return null;
        foreach (var a in release.GetProperty("assets").EnumerateArray())
        {
            if (a.GetProperty("name").GetString() != Asset) continue;
            var url = a.GetProperty("browser_download_url").GetString() ?? "";
            var digest = a.TryGetProperty("digest", out var d) ? d.GetString() : null;
            var size = a.GetProperty("size").GetInt64();
            if (url != $"https://github.com/{Repository}/releases/download/{tag}/{Asset}" || size is <= 0 or > MaxSize) return null;
            if (digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.Ordinal)) return null;
            var notes = release.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            return new(version, new ModelFile(tag, $"SextaFeira-{version}.apk", url, size, digest[7..].ToLowerInvariant()), notes);
        }
        return null;
    }
}

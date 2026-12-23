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
    private const string Asset = "SextaFeira.apk";
    private const long MaxSize = 300_000_000;

    /// <summary>A versão mais nova que a atual, ou nulo se não há.</summary>
    public async Task<AppRelease?> NewerThanAsync(Version current, CancellationToken ct = default)
    {
        var client = http.CreateClient("open-data");
        var list = await client.GetFromJsonAsync<JsonElement>($"https://api.github.com/repos/{Repository}/releases?per_page=20", ct);
        return Newest(list, current);
    }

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

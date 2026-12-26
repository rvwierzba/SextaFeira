using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using SextaFeira.Application.Agent;

namespace SextaFeira.Infrastructure.Tools;

/// <summary>
/// "Abre o site do MSN Brasil": de um nome a um endereço. Nunca desiste: sem certeza do endereço, abre a busca, e a pessoa escolhe.
/// O endereço que o modelo sugere só vale se combina com o nome pedido, porque modelo inventa endereço parecido.
/// </summary>
public sealed partial class SiteFinder(IHttpClientFactory? http = null)
{
    /// <param name="Sure">Falso quando é a página de busca, e não o site.</param>
    public sealed record Site(string Url, bool Sure);

    private static readonly Dictionary<string, string> Known = new()
    {
        ["google"] = "www.google.com", ["youtube"] = "www.youtube.com", ["gmail"] = "mail.google.com", ["whatsapp"] = "web.whatsapp.com", ["zap"] = "web.whatsapp.com",
        ["instagram"] = "www.instagram.com", ["facebook"] = "www.facebook.com", ["linkedin"] = "www.linkedin.com", ["linked in"] = "www.linkedin.com", ["github"] = "github.com", ["git hub"] = "github.com", ["spotify"] = "open.spotify.com",
        ["wikipedia"] = "pt.wikipedia.org", ["twitter"] = "x.com", ["x"] = "x.com", ["tiktok"] = "www.tiktok.com", ["tik tok"] = "www.tiktok.com", ["reddit"] = "www.reddit.com", ["pinterest"] = "br.pinterest.com", ["telegram"] = "web.telegram.org",
        ["google maps"] = "maps.google.com", ["maps"] = "maps.google.com", ["google drive"] = "drive.google.com", ["google agenda"] = "calendar.google.com", ["google fotos"] = "photos.google.com", ["google tradutor"] = "translate.google.com", ["tradutor"] = "translate.google.com",
        ["gemini"] = "gemini.google.com", ["chatgpt"] = "chatgpt.com", ["chat gpt"] = "chatgpt.com", ["claude"] = "claude.ai", ["notion"] = "www.notion.so", ["outlook"] = "outlook.live.com", ["hotmail"] = "outlook.live.com",
        ["msn"] = "www.msn.com/pt-br", ["uol"] = "www.uol.com.br", ["globo"] = "www.globo.com", ["g1"] = "g1.globo.com", ["ge"] = "ge.globo.com", ["globo esporte"] = "ge.globo.com", ["globoplay"] = "globoplay.globo.com", ["terra"] = "www.terra.com.br", ["r7"] = "www.r7.com",
        ["folha"] = "www.folha.uol.com.br", ["folha de sao paulo"] = "www.folha.uol.com.br", ["estadao"] = "www.estadao.com.br", ["cnn"] = "www.cnnbrasil.com.br", ["ig"] = "www.ig.com.br",
        ["mercado livre"] = "www.mercadolivre.com.br", ["mercadolivre"] = "www.mercadolivre.com.br", ["amazon"] = "www.amazon.com.br", ["shopee"] = "shopee.com.br", ["magalu"] = "www.magazineluiza.com.br", ["magazine luiza"] = "www.magazineluiza.com.br", ["olx"] = "www.olx.com.br", ["ifood"] = "www.ifood.com.br",
        ["netflix"] = "www.netflix.com", ["prime video"] = "www.primevideo.com", ["disney plus"] = "www.disneyplus.com", ["twitch"] = "www.twitch.tv",
        ["gov"] = "www.gov.br", ["govbr"] = "www.gov.br", ["gov br"] = "www.gov.br", ["receita federal"] = "www.gov.br/receitafederal", ["correios"] = "www.correios.com.br", ["detran"] = "www.gov.br/pt-br/servicos-estaduais",
        ["banco do brasil"] = "www.bb.com.br", ["bb"] = "www.bb.com.br", ["caixa"] = "www.caixa.gov.br", ["itau"] = "www.itau.com.br", ["bradesco"] = "banco.bradesco", ["santander"] = "www.santander.com.br", ["nubank"] = "nubank.com.br", ["inter"] = "www.bancointer.com.br",
    };
    private static readonly HashSet<string> KnownHosts = Known.Values.Select(v => v.Split('/')[0]).Append("www.google.com.br").ToHashSet();

    public static string Search(string what) => "https://www.google.com/search?q=" + Uri.EscapeDataString(what);

    public static string Clean(string what) => Regex.Replace(what.Trim(), @"^(?:(?:o|a) )?(?:site|p[aá]gina)(?: (?:da )?(?:web|internet))?(?: (?:oficial ))?(?: d[aeo])? ", "", RegexOptions.IgnoreCase);

    /// <param name="suggested">O endereço que o modelo acha que é.</param>
    public async Task<Site> FindAsync(string what, string? suggested, CancellationToken ct)
    {
        var clean = Clean(what);
        var name = WakeWord.Normalize(clean);
        if (suggested is { Length: > 0 and < 2000 } && Address(suggested) is { } url && Fits(new Uri(url), name)) return new(url, true);
        if (Address(clean) is { } typed) return new(typed, true);
        var local = Country().Replace(name, "");
        if ((Known.GetValueOrDefault(name) ?? Known.GetValueOrDefault(local)) is { } known) return new("https://" + known, true);
        if (await OfficialAsync(clean, ct) is { } official) return new(official, true);
        if (local != name && await OfficialAsync(local, ct) is { } global) return new(global, true);
        return new(Search(clean), false);
    }

    /// <summary>"globo ponto com", "exemplo.com.br/x". Só https e nome de verdade: nada de número de rede, senha no endereço ou outro protocolo.</summary>
    public static string? Address(string text)
    {
        text = Regex.Replace(text.Trim().TrimEnd('.', '!', '?'), @"\s+ponto\s+", ".", RegexOptions.IgnoreCase);
        text = text.Split(' ')[^1];
        return text.Contains('.') && Uri.TryCreate(text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? text : "https://" + text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            && uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.') && uri.UserInfo.Length == 0 && uri.IsDefaultPort ? uri.AbsoluteUri : null;
    }

    private static bool Fits(Uri uri, string name)
    {
        if (KnownHosts.Contains(uri.Host) || KnownHosts.Contains("www." + uri.Host)) return true;
        var host = uri.Host.Replace(".", "").Replace("-", "");
        return name.Split(' ').Any(w => w.Length >= 3 && w is not ("site" or "com" or "brasil" or "banco" or "loja" or "portal" or "jornal") && host.Contains(w, StringComparison.Ordinal));
    }

    /// <summary>O site oficial anotado no Wikidata. Vai para lá só o nome do site.</summary>
    private async Task<string?> OfficialAsync(string name, CancellationToken ct)
    {
        if (http == null || name.Length is < 2 or > 60) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            const string api = "https://www.wikidata.org/w/api.php?format=json&";
            var client = http.CreateClient("web");
            var found = await client.GetFromJsonAsync<JsonElement>($"{api}action=wbsearchentities&language=pt&uselang=pt&limit=3&search={Uri.EscapeDataString(name)}", limit.Token);
            // Só quando o nome é esse mesmo: "Casa" traria a primeira casa famosa.
            var ids = found.GetProperty("search").EnumerateArray().Where(e => e.TryGetProperty("match", out var m) && WakeWord.Normalize(m.GetProperty("text").GetString() ?? "") == WakeWord.Normalize(name)).Select(e => e.GetProperty("id").GetString()!).ToList();
            if (ids.Count == 0) return null;
            var all = (await client.GetFromJsonAsync<JsonElement>($"{api}action=wbgetentities&props=claims&ids={string.Join("%7C", ids)}", limit.Token)).GetProperty("entities");
            foreach (var id in ids)
            {
                if (!all.GetProperty(id).TryGetProperty("claims", out var claims) || claims.ValueKind != JsonValueKind.Object || !claims.TryGetProperty("P856", out var sites)) continue;
                var url = sites.EnumerateArray().Where(s => s.GetProperty("rank").GetString() != "deprecated").OrderBy(s => s.GetProperty("rank").GetString() != "preferred")
                    .Select(s => s.GetProperty("mainsnak").TryGetProperty("datavalue", out var v) ? v.GetProperty("value").GetString() : null).FirstOrDefault(v => v != null);
                if (url != null && Address(Regex.Replace(url, "^http://", "https://")) is { } safe) return safe;
            }
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException || ex is OperationCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    [GeneratedRegex(@" (?:do brasil|brasil|brasileir[oa])$", RegexOptions.CultureInvariant)] private static partial Regex Country();
}

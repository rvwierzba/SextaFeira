using System.Text.Json;
using System.Text.RegularExpressions;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Application.Agent.Pages;

/// <summary>Cumpre as ordens em qualquer navegador (<see cref="IPageShell"/>). O celular e o ajudante usam este mesmo código.</summary>
public sealed class PageDriver(IPageShell shell)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<PageReply> DoAsync(PageOrder order, CancellationToken ct) => DoAsync(order, ct, 0);

    private async Task<PageReply> DoAsync(PageOrder order, CancellationToken ct, int tries)
    {
        switch (order.Action)
        {
            case PageActions.Open:
                if (PageRules.Address(order.Text) is not { } url) return new(false, "Só abro páginas seguras, com https.");
                await shell.OpenAsync(url.AbsoluteUri, ct);
                return new(true, Url: url.AbsoluteUri);
            case PageActions.Close: shell.Close(); return new(true);
        }
        if (!shell.View.Open) return new(false, "Não há nenhuma página aberta.");
        if (order.Action is PageActions.Wide or PageActions.Narrow) { shell.Resize(order.Action == PageActions.Wide); return new(true); }
        if (order.Action == PageActions.Back) return await shell.BackAsync(ct) ? new(true) : new(false, "Esta é a primeira página.");
        if (PageRules.Player(shell.View.Url)) return new(false, "No Spotify quem toca nos botões é você. Por voz, eu abro a busca, pauso e mudo o volume.");
        if (order.Text.Length > 2000 || order.Value.Length > 200) return new(false, "Isso é grande demais para a página.");
        try
        {
            if (await shell.EvalAsync(PageScript.Build(order), ct) is not { } said || JsonSerializer.Deserialize<PageReply>(said, Json) is not { } reply) return new(false, "A página não respondeu. Tenta de novo quando ela terminar de abrir.");
            var at = shell.View.Url is { Length: > 0 } url ? url : reply.Url; // o endereço de verdade, não o que a página diz
            if (reply.Text == "lupa" && order.Value.Length == 0)
            {
                await Task.Delay(900, ct);
                return await DoAsync(order with { Value = "aberta" }, ct);
            }
            if (reply.Text is "nao" or "qual" && shell.View.Loading && tries < 2)
            {
                await Task.Delay(1200, ct); // o que a pessoa pediu ainda pode estar chegando
                return await DoAsync(order, ct, tries + 1);
            }
            if (reply.Ask != null) return new(false, Ask: "sim", Url: at);
            if (!reply.Ok) return new(false, PageScript.Failures.GetValueOrDefault(reply.Text) ?? "A página não respondeu direito.", at);
            return order.Action == PageActions.Read ? new(true, reply.Text.Length > 1000 ? reply.Text[..1000] : reply.Text, at, Next: reply.Next) : new(true, Url: at);
        }
        catch (JsonException) { return new(false, "A página não respondeu direito."); }
    }
}

/// <summary>A janela quando o navegador está no mesmo aparelho que ela.</summary>
public sealed class LocalPage(IPageShell shell) : IPageWindow
{
    private readonly PageDriver _driver = new(shell);
    public bool IsOpen => shell.View.Open;
    public string? Refuse(string? key) => null;
    public Task<PageReply> DoAsync(string? key, PageOrder order, CancellationToken ct) => _driver.DoAsync(order, ct);
}

public static class PageRules
{
    /// <summary>Só https, e sem nome e senha dentro do endereço.</summary>
    public static Uri? Address(string url) => url.Length <= 2000 && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.UserInfo.Length == 0 ? u : null;

    /// <summary>
    /// Sites que só servem com a conta da pessoa: banco, e-mail, redes. Abrem no navegador dela, onde ela já entrou, e não na
    /// janela. O texto deles também não vai para modelo nenhum.
    /// </summary>
    public static bool Personal(string url) => Address(url) is not { } u || Hosts.Any(h => u.Host == h || u.Host.EndsWith("." + h, StringComparison.Ordinal))
        || u.Query.Contains("token", StringComparison.OrdinalIgnoreCase) || u.Query.Contains("session", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// O player web do Spotify e o login dele: abrem na janela, com a conta da pessoa. As regras do Spotify não deixam programa
    /// operar o player nem mandar o conteúdo para um modelo, então nenhuma ordem de clicar, escrever ou ler vale ali.
    /// </summary>
    public static bool Player(string url) => Address(url) is { Host: "open.spotify.com" or "accounts.spotify.com" };

    /// <summary>A tela de entrar na conta do Spotify.</summary>
    public static bool Login(string url) => Address(url) is { Host: "accounts.spotify.com" };

    /// <summary>A busca pronta no player. Tocar é um toque da pessoa.</summary>
    public static string PlayerSearch(string query) => "https://open.spotify.com/search/" + Uri.EscapeDataString(query.Trim());

    /// <summary>Abre no navegador da pessoa, fora da janela dela.</summary>
    public static bool Outside(string url) => Personal(url) && !Player(url);

    /// <summary>
    /// O Google desconfiou da rede e pediu para provar que não é robô. A mesma busca vai para outro buscador, em vez de deixar a
    /// pessoa parada ali. Nulo: a página é outra coisa.
    /// </summary>
    public static string? Instead(string url)
    {
        if (Address(url) is not { AbsolutePath: "/sorry/index" } u || !u.Host.StartsWith("www.google.", StringComparison.Ordinal)) return null;
        var asked = Regex.Match(Uri.UnescapeDataString(u.Query), @"/search\?(?:(?!q=)[^&#]*&)*q=(?<q>[^&#]+)");
        return asked.Success ? "https://duckduckgo.com/?kl=br-pt&q=" + asked.Groups["q"].Value : null;
    }

    /// <summary>O mapa abre no aplicativo de mapas do celular, que sabe guiar.</summary>
    public static bool Map(string url) => Address(url) is { } u && (u.Host == "maps.google.com" || u.Host.StartsWith("www.google.", StringComparison.Ordinal) && u.AbsolutePath.StartsWith("/maps", StringComparison.Ordinal));

    private static readonly string[] Hosts =
    [
        "mail.google.com", "drive.google.com", "docs.google.com", "calendar.google.com", "photos.google.com", "keep.google.com", "meet.google.com", "accounts.google.com", "myaccount.google.com", "gemini.google.com",
        "outlook.live.com", "outlook.office.com", "login.microsoftonline.com", "whatsapp.com", "telegram.org", "instagram.com", "facebook.com", "linkedin.com", "x.com", "twitter.com", "notion.so", "github.com", "claude.ai", "chatgpt.com",
        "spotify.com", "netflix.com", "primevideo.com", "disneyplus.com", "max.com", "acesso.gov.br",
        "bb.com.br", "caixa.gov.br", "itau.com.br", "banco.bradesco", "bradesco.com.br", "santander.com.br", "nubank.com.br", "bancointer.com.br", "inter.co", "c6bank.com.br", "sicredi.com.br", "sicoob.com.br", "mercadopago.com.br", "paypal.com", "picpay.com",
    ];
}

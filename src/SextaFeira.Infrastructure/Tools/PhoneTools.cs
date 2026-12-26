using System.Text.Json;
using SextaFeira.Application.Agent;
using SextaFeira.Application.Agent.Pages;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Mcp;

namespace SextaFeira.Infrastructure.Tools;

/// <summary>O que o celular sabe fazer com as próprias mãos, sem ajudante.</summary>
public interface IPhoneHands
{
    /// <summary>Abre um aplicativo instalado pelo nome. Falso se não achou.</summary>
    bool OpenApp(string name);
    void Open(string url);
    /// <summary>As teclas de música do Android, que valem para qualquer tocador.</summary>
    void MediaKey(string action);
    /// <summary>Volume da música do celular, de 0 a 100. Com <paramref name="set"/>, muda antes.</summary>
    int Volume(int? set = null);
    /// <summary>Pede ao aplicativo do Spotify para procurar e tocar. Falso se não está instalado.</summary>
    bool PlayInSpotify(string query);
    /// <summary>A janela de navegador dentro do aplicativo. Nula: as páginas abrem no navegador do celular.</summary>
    IPageShell? Page => null;
}

/// <summary>As ferramentas que na web dependem do ajudante, feitas pelo celular. Como lá, quem as escolhe é o código.</summary>
public sealed class PhoneTools(IPhoneHands hands, SpotifyPlayer spotify, LinkedInPoster linkedin, SiteFinder sites, IPageWindow? window = null) : IToolProvider
{
    /// <summary>Como o modelo da nuvem vê as mãos dela. Igual na web e no celular.</summary>
    internal const string OpenHelp = "Abre um site, um aplicativo ou uma busca na tela da pessoa. Use sempre que ela quiser ver, entrar, abrir ou assistir a algo. Você não lê o que abre.";
    internal const string OpenArgs = """{"type":"object","properties":{"what":{"type":"string","description":"Nome, como a pessoa disse. Comece com 'site' se for uma página da internet, ex.: site MSN Brasil"},"url":{"type":"string","description":"Endereço https, se você tem certeza. Serve para busca dentro do site e mapas, ex.: https://www.youtube.com/results?search_query=bolo"}},"required":["what"]}""";
    internal const string PlayHelp = "Toca uma música, artista, estilo ou playlist.";
    internal const string PlayArgs = """{"type":"object","properties":{"query":{"type":"string"}},"required":["query"]}""";
    internal const string MediaHelp = "Controla a música e o volume do aparelho.";
    internal const string MediaArgs = """{"type":"object","properties":{"action":{"type":"string","enum":["play_pause","next","previous","volume_up","volume_down","mute"]},"steps":{"type":"integer","description":"Quanto mudar o volume: 3 pouco, 5 normal, 15 muito"}},"required":["action"]}""";

    private IReadOnlyList<ITool>? _tools;
    public IReadOnlyList<ITool> GetTools() => _tools ??= [.. Create()];

    private IEnumerable<ITool> Create()
    {
        yield return Hand("open_on_computer", OpenHelp, OpenArgs, (a, _, ct) => OpenAsync(a.Required("what"), a.Str("url"), ct));
        yield return Hand("play_music", PlayHelp, PlayArgs, async (a, _, ct) =>
        {
            var query = a.Required("query");
            if (await spotify.PlayAsync(query, ct) is { Handled: true } played) return played.Text;
            return hands.PlayInSpotify(query) ? $"Pedi {query} no Spotify." : "O Spotify não está instalado neste celular.";
        });
        yield return Hand("media_control", MediaHelp, MediaArgs, async (a, _, ct) => { await ControlAsync(a.Required("action"), (a.Int("steps") ?? 5) * 2, ct); return "Pronto."; });
        yield return new FunctionTool("computer", "linkedin_post", "Publica um texto no LinkedIn do usuário.", Schema("text"), async (a, _, ct) =>
        {
            var text = a.Required("text");
            if (text.Length > LinkedInPoster.MaxText) return "Erro: o LinkedIn aceita até três mil letras. Encurta o texto e me pede de novo.";
            if (await linkedin.PostAsync(text, ct) is { } said) return said;
            hands.Open(LinkedInPoster.ShareUrl(text)); // sem conexão, a própria pessoa publica, com o texto já escrito
            return "Abri o LinkedIn com o texto. Confere e toca em publicar.";
        })
        { AnswersDirectly = true, Topics = ["linkedin", "linked"], Asks = a => new("publicar no seu LinkedIn", [new("texto", a.Str("text") ?? "")]) };
    }

    /// <summary>Primeiro o Spotify da pessoa, que pode estar tocando em outro aparelho; se não, a música deste celular.</summary>
    public async Task ControlAsync(string action, int amount, CancellationToken ct)
    {
        if (await spotify.DoAsync(action, amount, ct)) return;
        if (action == "volume") hands.Volume(amount);
        else if (action == "volume_up") hands.Volume(Math.Min(100, hands.Volume() + amount));
        else if (action == "volume_down") hands.Volume(Math.Max(0, hands.Volume() - amount));
        else if (action == "mute") hands.Volume(0);
        else hands.MediaKey(action);
    }

    private async Task<string> OpenAsync(string what, string? url, CancellationToken ct)
    {
        var name = WakeWord.Normalize(what);
        var clean = SiteFinder.Clean(what);
        // Uma busca ou um mapa já vem com o endereço inteiro. Com o nome só, o aplicativo instalado vale mais que o site.
        var page = clean != what.Trim() || url != null && Uri.TryCreate(url, UriKind.Absolute, out var deep) && deep.PathAndQuery.Length > 1;
        if (!page && (hands.OpenApp(name) || name is "configuracoes" or "ajustes" && hands.OpenApp("config"))) return $"Abrindo {what}.";
        var site = await sites.FindAsync(what, url, ct);
        await GoAsync(site.Url, ct);
        return Opened(clean, site);
    }

    /// <summary>Na janela dela, menos o que depende da conta da pessoa e o mapa: esses o celular abre onde ela já entrou.</summary>
    public async Task GoAsync(string url, CancellationToken ct)
    {
        if (window != null && !PageRules.Personal(url) && !PageRules.Map(url) && (await window.DoAsync(null, new(PageActions.Open, url), ct)).Ok) return;
        hands.Open(url);
    }

    internal static string Opened(string what, SiteFinder.Site site) => site.Sure ? $"Abrindo {what}." : $"Não tenho certeza do endereço de {what}, então abri a busca.";

    private static string Schema(params string[] names) => JsonSerializer.Serialize(new { type = "object", properties = names.ToDictionary(n => n, _ => new { type = "string" }) });
    private static FunctionTool Hand(string name, string description, string schema, Func<JsonElement, ToolContext, CancellationToken, Task<string>> run) =>
        new("computer", name, description, schema, run) { AnswersDirectly = true, Hidden = true, ForCapable = true };
}

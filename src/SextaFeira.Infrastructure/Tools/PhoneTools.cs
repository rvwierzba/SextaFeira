using System.Text.Json;
using SextaFeira.Application.Agent;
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
}

/// <summary>As ferramentas que na web dependem do ajudante, feitas pelo celular. Como lá, quem as escolhe é o código.</summary>
public sealed class PhoneTools(IPhoneHands hands, SpotifyPlayer spotify, LinkedInPoster linkedin) : IToolProvider
{
    private IReadOnlyList<ITool>? _tools;
    public IReadOnlyList<ITool> GetTools() => _tools ??= [.. Create()];

    private static readonly Dictionary<string, string> Sites = new()
    {
        ["google"] = "https://www.google.com", ["youtube"] = "https://www.youtube.com", ["gmail"] = "https://mail.google.com", ["whatsapp"] = "https://web.whatsapp.com",
        ["instagram"] = "https://www.instagram.com", ["facebook"] = "https://www.facebook.com", ["linkedin"] = "https://www.linkedin.com", ["github"] = "https://github.com", ["spotify"] = "https://open.spotify.com",
        ["wikipedia"] = "https://pt.wikipedia.org", ["mercado livre"] = "https://www.mercadolivre.com.br", ["amazon"] = "https://www.amazon.com.br", ["netflix"] = "https://www.netflix.com", ["maps"] = "https://maps.google.com", ["google maps"] = "https://maps.google.com",
    };

    private IEnumerable<ITool> Create()
    {
        yield return Hidden("open_on_computer", "Abre um aplicativo ou site no celular.", ["what"], (a, _) => Task.FromResult(Open(a.Required("what"))));
        yield return Hidden("play_music", "Toca uma música, artista ou playlist.", ["query"], async (a, ct) =>
        {
            var query = a.Required("query");
            if (await spotify.PlayAsync(query, ct) is { Handled: true } played) return played.Text;
            return hands.PlayInSpotify(query) ? $"Pedi {query} no Spotify." : "O Spotify não está instalado neste celular.";
        });
        yield return Hidden("media_control", "Pausa, pula e muda o volume.", ["action", "steps"], async (a, ct) => { await ControlAsync(a.Required("action"), (a.Int("steps") ?? 5) * 2, ct); return "Pronto."; });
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

    private string Open(string what)
    {
        var name = WakeWord.Normalize(what);
        var site = name.StartsWith("site ", StringComparison.Ordinal);
        if (site) name = name[5..];
        if (!site && hands.OpenApp(name)) return $"Abrindo {what}.";
        var url = Sites.GetValueOrDefault(name) ?? Address(what.Split(' ')[^1]);
        if (url == null) return $"Não achei {what} neste celular.";
        hands.Open(url);
        return $"Abrindo {what}.";
    }

    internal static string? Address(string text) =>
        text.Contains('.') && Uri.TryCreate(text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? text : "https://" + text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.') && uri.UserInfo.Length == 0 ? uri.AbsoluteUri : null;

    private static string Schema(params string[] names) => JsonSerializer.Serialize(new { type = "object", properties = names.ToDictionary(n => n, _ => new { type = "string" }) });
    private static FunctionTool Hidden(string name, string description, string[] fields, Func<JsonElement, CancellationToken, Task<string>> run) =>
        new("computer", name, description, Schema(fields), (a, _, ct) => run(a, ct)) { AnswersDirectly = true, Hidden = true };
}

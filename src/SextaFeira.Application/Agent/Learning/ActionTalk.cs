using System.Text.Json;
using System.Text.RegularExpressions;

namespace SextaFeira.Application.Agent.Learning;

/// <summary>
/// Do palpite do modelinho ao pedido pronto. Só vale o que tem dado, certeza e ferramenta; o resto segue para o modelo de
/// linguagem. As ações são as que não estragam nada se ela entender errado: tocar, volume, abrir, pesquisar, clima e pôr na lista.
/// </summary>
public static partial class ActionTalk
{
    /// <summary>Medidos em validação cruzada (Evals --actions --cross): abaixo disso, erra mais do que vale a pena.</summary>
    public const float Sure = 0.7f, Clear = 4f;

    // O que sobra em volta do nome e não faz parte dele.
    [GeneratedRegex(@"^(?:(?:sobre|por|pelo|pela|de|do|da|o|a|os|as|um|uma|uns|umas|aquel[ae]s?|ess[ae]s?) )*(?:(?:musicas?|cancao|som|faixa|jogo|joguinho|aplicativo|app|site|pagina|portal|programa|cidade) (?:(?:d[aeo]s?|chamad[ao]) )?)?(?=\S)", RegexOptions.CultureInvariant)] private static partial Regex Lead();
    [GeneratedRegex(@"^(?:(?:um|uma|alguma?s?|umas?|qualquer|outra?) )?(?:musicas?|musiquinha|som|sonzinho|som ai|coisa|ai|algo|playlist|radio)(?: (?:ai|boa|legal|qualquer))?$", RegexOptions.CultureInvariant)] private static partial Regex Anything();

    public static QuickCommands.Quick? Read(ActionGuess guess, string said, Func<string, bool> has, float sure = Sure, float clear = Clear)
    {
        if (guess.Label == ActionModel.None || guess.Probability < sure || Intents.Delicate(said)) return null;
        var needs = guess.Label is "abrir" or "pesquisar" or "lista";
        if (needs && guess.What.Length < 2 || (needs || guess.Label is "tocar" or "clima") && guess.Margin < clear) return null; // também quando achou que não havia dado
        var what = guess.What.Trim(' ', ',', '.', '!', '?');
        return guess.Label switch
        {
            "tocar" when has("play_music") => what.Length == 0 || Anything().IsMatch(Intents.Fold(what)) ? Tool("media_control", new { action = "play_pause", steps = 0 }) : Intents.PlayWhat(Core(what)),
            "abrir" when has("open_on_computer") => Intents.OpenWhat(Core(what)),
            "pesquisar" when has("web_search") && !ConversationAgent.ForLater(said) => ConversationAgent.Now(Regex.Replace(what, "^(?:sobre|por) ", "", RegexOptions.IgnoreCase)),
            "clima" when has("get_weather") => (what.Length > 2 ? Tool("get_weather", new { city = what }) : Tool("get_weather", new { })) with { Tell = true, Say = r => WeatherTalk.Say(r, said) },
            "lista" when has("manage_list") => Tool("manage_list", new { action = "add", list = guess.List.Length > 1 ? guess.List.ToLowerInvariant() : "compras", items = string.Join(';', Items().Split(what).Select(i => i.Trim()).Where(i => i.Length > 0)) }),
            "pausar" or "proxima" or "anterior" or "volume_mais" or "volume_menos" when has("media_control") =>
                Tool("media_control", new { action = guess.Label switch { "pausar" => "play_pause", "proxima" => "next", "anterior" => "previous", "volume_mais" => "volume_up", _ => "volume_down" }, steps = guess.Label.StartsWith("volume") ? 5 : 0 }),
            _ => null,
        };
    }

    /// <summary>
    /// O classificador de assunto tem certeza de outra coisa: regra, reclamação, e-mail, agenda. "Papo" não barra: disso o
    /// modelinho entende mais, treinou com centenas de frases.
    /// </summary>
    public static bool Disagrees(Route? route, QuickCommands.Quick quick) =>
        route is { Probability: >= Sure } && route.Topic is not (Topics.Chat or "pesquisa" or "musica" or "abrir") && route.Topic != Topics.Of(quick.Tool!);

    /// <summary>
    /// O código reconhece pelo verbo e às vezes age no que nem é pedido ("abre o olho"). O modelinho só pode vetar: trocar o
    /// dado piorava pedidos claros ("Padaria Sonho" virava "Padaria").
    /// </summary>
    public static QuickCommands.Quick? Check(QuickCommands.Quick quick, ActionGuess guess) =>
        quick.Tool is "play_music" or "open_on_computer" && guess is { Label: ActionModel.None, Probability: >= 0.6f } ? null : quick;

    [GeneratedRegex(@"\s*,\s*(?:e\s+)?|\s+e\s+")] private static partial Regex Items();

    /// <summary>"Aquela música trem bala" vira "trem bala"; o que tira é o que casa sem acento.</summary>
    internal static string Core(string what) => what[Lead().Match(Intents.Fold(what)).Length..];

    private static QuickCommands.Quick Tool(string name, object args) => new(null, name, JsonSerializer.Serialize(args, Readable));
    private static readonly JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}

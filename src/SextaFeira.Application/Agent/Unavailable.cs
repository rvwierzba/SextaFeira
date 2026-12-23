using System.Text.RegularExpressions;
using SextaFeira.Application.Agent.Learning;

namespace SextaFeira.Application.Agent;

/// <summary>
/// O que ela ainda não faz neste aparelho. Sem isto, o modelo pequeno dizia que o Gmail estava conectado e prometia
/// um lembrete que nunca ia tocar. Quem sabe quais ferramentas existem é o código, então é ele que responde.
/// </summary>
public static partial class Unavailable
{
    /// <param name="Tool">Começo do nome da ferramenta; se existe alguma, isto não se aplica.</param>
    /// <param name="Service">O que conectar, quando dá para conectar.</param>
    private sealed record Thing(string Topic, string Tool, Regex Asked, string Cannot, string? Service = null);

    private static readonly Thing[] All =
    [
        new("whatsapp", "whatsapp__", WhatsApp(), "mandar nem ler mensagens do WhatsApp"),
        new("lembrete", "set_reminder", Reminder(), "tocar lembrete nem timer com o aplicativo fechado"),
        new("email", "gmail__", Mail(), "abrir o seu Gmail", "Gmail"),
        new("agenda", "agenda__", Calendar(), "abrir a sua agenda", "Google Agenda"),
        new("drive", "drive__", Drive(), "abrir o seu Google Drive", "Google Drive"),
        new("musica", "play_music", Music(), "tocar música"),
        new("servico", "connect_service", Connect(), "me conectar às suas contas"),
        new("abrir", "open_on_computer", Never(), "abrir sites nem programas"),
        new("documento", "create_document", Never(), "criar documentos"),
        new("imagem", "create_image", Never(), "criar imagens"),
    ];

    // O modelo de vetores erra mais do que a expressão: só com bastante certeza.
    private const float Certain = 0.7f;

    /// <param name="has">Existe uma ferramenta que começa com este nome?</param>
    public static string? Answer(string said, Route? route, Func<string, bool> has, IReadOnlyList<AgentPair> recent)
    {
        var text = Intents.Prepare(said).Text;
        var thing = All.FirstOrDefault(t => t.Asked.IsMatch(text)) ?? All.FirstOrDefault(t => route is { Probability: >= Certain } && route.Topic == t.Topic);
        if (thing == null || has(thing.Tool)) return null;
        var onComputer = !has("connect_service");
        // No computador, só as contas têm um caminho; o resto depende do ajudante, que tem as próprias explicações.
        if (!onComputer) return thing.Service != null ? New($"Ainda não estou conectada ao seu {thing.Service}. Para conectar, diga: conecta {thing.Service}.", $"O seu {thing.Service} continua desconectado. É só dizer \"conecta {thing.Service}\" que eu abro a tela.")
            : thing.Topic == "whatsapp" ? New($"Ainda não consigo {thing.Cannot}.", "WhatsApp eu ainda não faço mesmo. Posso ajudar com outra coisa?") : null;
        return New(
            thing.Topic is "whatsapp" ? $"Ainda não consigo {thing.Cannot}." : $"Aqui no celular eu ainda não consigo {thing.Cannot}. Por enquanto, isso só funciona na versão do computador.",
            thing.Topic == "lembrete" ? "Isso eu ainda não faço no celular, e não quero prometer um aviso que não vai tocar. Posso anotar na sua lista, se você disser: coloca na lista."
                : "Entendi o pedido, mas isso eu ainda não faço aqui no celular. Posso ver o clima, pesquisar na internet, fazer contas ou cuidar das suas listas.",
            "Isso continua fora do meu alcance no celular. Me pede outra coisa?");

        string New(params string[] ways) => ways.FirstOrDefault(w => !recent.Any(p => p.Reply == w)) ?? ways[^1];
    }

    private const RegexOptions Opt = RegexOptions.CultureInvariant;
    private const string Verb = @"\b(?:le|leia|ler|ve|ver|veja|olha\w*|cheg\w+|tem|tenho|recebi|mand\w+|envi\w+|respond\w+|abr\w+|mostr\w+|conect\w+|acess\w+|entr(?:a|ar)|busc\w+|procur\w+|resum\w+|marc\w+|agend\w+|confer\w+)\b";

    [GeneratedRegex(@"^(?!.*@)(?=.*" + Verb + @").*\b(?:gmail|e-?mails?)\b", Opt)] private static partial Regex Mail();
    [GeneratedRegex(@"^(?=.*" + Verb + @").*\b(?:minha agenda|na agenda|calendario|meus compromissos)\b", Opt)] private static partial Regex Calendar();
    [GeneratedRegex(@"^(?=.*" + Verb + @").*\b(?:google drive|meu drive|no drive|google docs)\b", Opt)] private static partial Regex Drive();
    [GeneratedRegex(@"^(?:por favor,? )?(?:voce pode |pode )?me (?:lembr|avis)\w* (?:de|que|as|a|quando|hoje|amanha|daqui|em|tod[oa]s?|para|pra)\b|\b(?:cri|coloc|bot|p[oe]|marc|lig|program)\w* (?:um |o |a )?(?:timer|alarme|cronometro|lembrete|despertador)\b", Opt)] private static partial Regex Reminder();
    [GeneratedRegex(@"\b(?:mand|envi|le|ler|leia|respond|abr|chegou)\w*\b.*\b(?:whats ?app|whats|zap)\b", Opt)] private static partial Regex WhatsApp();
    [GeneratedRegex(@"^(?:toca|tocar|toque|poe|bota|coloca|abre|abrir|conecta)\b.*\b(?:musicas?|playlist|spotify)\b", Opt)] private static partial Regex Music();
    [GeneratedRegex(@"^(?:se )?(?:conecta|conectar|conecte|loga|logar)\b", Opt)] private static partial Regex Connect();
    [GeneratedRegex(@"(?!)", Opt)] private static partial Regex Never();
}

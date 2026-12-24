using System.Text.Json;
using System.Text.RegularExpressions;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Application.Agent;

/// <summary>
/// "Tem vaga nova?", "me fala mais da segunda", "marca como enviada": pedidos sobre o painel de automações da pessoa
/// (vagas, posts e casas). O código escolhe a ferramenta; o modelo não vê o conteúdo do painel.
/// </summary>
public static partial class PanelTalk
{
    public const string Source = "painel";
    private const RegexOptions Opt = RegexOptions.CultureInvariant;
    private const string Nth = @"(?:primeir|segund|terceir|quart|quint|ultim)[oa]";
    private const string Thing = @"(?:vagas?|posts?|postagem|postagens|casas?|imovel|imoveis)";

    [GeneratedRegex(@"\b(?:automacao|automacoes|painel|central)\b", Opt)] private static partial Regex Panel();
    [GeneratedRegex(@"\b(?:painel|central) de (?!automac)\w+|\bservicos\b", Opt)] private static partial Regex OtherPanel();
    [GeneratedRegex(@"\bvagas?\b", Opt)] private static partial Regex Jobs();
    [GeneratedRegex(@"\bposts?\b|\bpostage(?:m|ns)\b", Opt)] private static partial Regex Posts();
    [GeneratedRegex(@"\bcasas?\b|\bimove(?:l|is)\b", Opt)] private static partial Regex Houses();
    [GeneratedRegex(@"\berros? (?:d[aeo]s? )?(?:automac\w+|painel|central)\b", Opt)] private static partial Regex Errors();

    [GeneratedRegex(@"^(?:abre|abra|abrir|mostra|me mostra|mostre|entra|acessa|quero ver) (?:pra mim |ai |n[ao] |o |a |meu |minha |site |pagina |tela |d[aeo] )*(?:painel|central)(?: d[aeo]s? (?:minhas )?automac\w+)?(?: pra mim| ai)?$", Opt)] private static partial Regex Open();
    [GeneratedRegex(@"\b(?:como (?:\w+ )?funciona\w*|explica\w*|o que (?:e|faz|fazem)|pra que|para que|que horas|quando|que dias?|criterios?|quais (?:sao )?(?:as )?(?:minhas )?automac\w+)\b", Opt)] private static partial Regex About();
    [GeneratedRegex(@"\b(?:o que (?:que )?(?:tem|ha|chegou|apareceu)|como (?:esta|ta|estao|tao|anda|andam)|resumo|resume|novidades?|tem (?:algo|alguma coisa|coisa) nov[ao]|pendente|pendentes|confere|ve|olha)\b", Opt)] private static partial Regex News();
    [GeneratedRegex(@"^(?:(?:e|entao|tem|teve|chegou|chegaram|apareceu|apareceram|achou|acharam|encontrou|quais|que|quantas|quantos|me|mostra|mostre|fala|diz|conta|ve|veja|olha|lista|le|como|esta|estao|ta|tao|o que|sao|as|os|a|de|alguma?s?|algum|alguns|minhas|meus|eu|tenho|se|hoje|ai|pra mim|as minhas|voce|ja|novas?|novos?|nova) )*(?:vagas?(?: de (?:emprego|trabalho))?|posts?(?: d[oe] linkedin)?|postagens?|casas?|imoveis|erros?)(?: (?:novas?|novos?|pendentes?|hoje|ai|agora|pra mim|para mim|n[ao] painel|d[ao] painel|n[ao] central|d[ao] central|d[aeo]s? automac\w+|(?:pra|para) alugar|(?:d[oe]|pro|para o) linkedin|tem|tenho|que tem|chegou|chegaram|apareceu|apareceram|essa semana|disponive(?:l|is)|prontos?))*$", Opt)] private static partial Regex List();

    [GeneratedRegex(@"\b(?<n>" + Nth + @")\b|\b" + Thing + @" (?:numero )?(?<n>\d{1,2}|um|uma|dois|duas|tres|quatro|cinco)\b|\bnumero (?<n>\d{1,2}|um|dois|tres|quatro|cinco)\b", Opt)] private static partial Regex Which();
    [GeneratedRegex(@"\b" + Thing + @" (?:d[aeo]|n[ao]|em|sobre|com) (?<name>.+?)(?: (?:como|pra|para) \w+| n[ao] (?:linkedin|painel))?$", Opt)] private static partial Regex Named();
    [GeneratedRegex(@"\b(?:el[ea]|ess[ea]|est[ea])\b", Opt)] private static partial Regex It();

    [GeneratedRegex(@"^(?:pode )?(?:envi\w+|manda|mande|mandar|aprova|aprovar|dispara) ", Opt)] private static partial Regex Send();
    [GeneratedRegex(@"\b(?:e-?mail|rascunho|candidatura|vaga|" + Nth + @"|ela|essa|esse|ele)\b", Opt)] private static partial Regex Sendable();
    [GeneratedRegex(@"^(?:pode )?(?:publica|publique|publicar|posta|poste|postar) ", Opt)] private static partial Regex Publish();
    [GeneratedRegex(@"^(?:eu )?(?:ja )?(?<did>postei|publiquei|visitei|vi|enviei|mandei|resolvi|conclui)\b", Opt)] private static partial Regex Did();
    [GeneratedRegex(@"^(?:marca|marque|marcar|coloca|bota|poe|muda|mude|mudar|passa|deixa|volta) .*?(?:como|pra|para) (?:ja )?(?<status>\w+)$", Opt)] private static partial Regex Mark();
    [GeneratedRegex(@"^(?:pode )?(?:descarta|descarte|descartar|elimina|tira|remove|apaga|exclui) ", Opt)] private static partial Regex Discard();
    [GeneratedRegex(@"^(?:pode )?(?:conclui|concluir|conclua|resolve|resolver|finaliza) ", Opt)] private static partial Regex Finish();
    [GeneratedRegex(@"^(?:abre|abra|abrir|entra|acessa)\b", Opt)] private static partial Regex OpenIt();
    [GeneratedRegex(@"\b(?:mais|detalh\w+|le|leia|ler|conta|conte|fala|fale|diz|explica|mostra|como e|quero (?:ver|saber))\b", Opt)] private static partial Regex Detail();
    [GeneratedRegex(@"\b(?:nao|nunca|sem)\b", Opt)] private static partial Regex Not();

    /// <param name="before">A conversa até aqui: "a segunda" só vale logo depois de ela falar do painel.</param>
    public static QuickCommands.Quick? Match(string said, IReadOnlyList<AgentMessage> before, Func<string, bool> has)
    {
        var (text, original) = Intents.Prepare(said);
        if (text.Split(' ').Length > 16 || OtherPanel().IsMatch(text)) return null;
        var panel = Panel().IsMatch(text);
        if (!has("painel__itens"))
            return panel && text.Contains("automac") && has("connect_service") && (Open().IsMatch(text) || News().IsMatch(text)) ? Tool("connect_service", new { service = "automacoes" }) : null;
        if (Not().IsMatch(text)) return null;
        var section = Errors().IsMatch(text) ? "logs" : Jobs().IsMatch(text) ? "vagas" : Posts().IsMatch(text) ? "posts" : Houses().IsMatch(text) ? "casas" : "";
        if (section.Length == 0 && Open().IsMatch(text)) return Tool("painel__abrir", new { });
        if (panel && About().IsMatch(text)) return Tool("painel__sobre", new { assunto = section.Length > 0 ? section : "" });
        if (List().IsMatch(text)) return Tool("painel__itens", new { secao = section });

        var talking = Talking(before);
        var which = Which().Match(text) is { Success: true } n ? n.Groups["n"].Value : section.Length > 0 && Named().Match(text) is { Success: true } named ? Cut(original, named.Groups["name"]) : "";
        // Sem apontar o quê, só no meio do assunto: "marca como enviada" é sobre a última de que falaram.
        if (section.Length > 0 && which.Length > 0 || talking && (section.Length > 0 || which.Length > 0 || It().IsMatch(text) || Mark().IsMatch(text) || Did().IsMatch(text)))
        {
            string? act = Send().IsMatch(text) && Sendable().IsMatch(text) ? "enviar"
                : Publish().IsMatch(text) ? "publicar"
                : Did().Match(text) is { Success: true } did ? did.Groups["did"].Value
                : Mark().Match(text) is { Success: true } mark && (section.Length > 0 || Status(mark.Groups["status"].Value) != null) ? mark.Groups["status"].Value
                : Discard().IsMatch(text) ? "descartar" : Finish().IsMatch(text) ? "concluir" : OpenIt().IsMatch(text) ? "abrir"
                : Detail().IsMatch(text) || talking && which.Length > 0 && text.Split(' ').Length <= 4 ? "contar" : null;
            if (act != null) return Tool("painel__item", new { secao = section, qual = which, acao = act });
        }
        return panel && News().IsMatch(text) ? Tool("painel__itens", new { secao = section }) : null;
    }

    private static QuickCommands.Quick Tool(string name, object args) => new(null, name, JsonSerializer.Serialize(args));
    private static string Cut(string original, Group g) => original.Substring(g.Index, g.Length);

    private static bool Talking(IReadOnlyList<AgentMessage> before)
    {
        var at = before.ToList().FindLastIndex(m => m.Role == Roles.Tool);
        return at >= 0 && before[at].ToolName?.StartsWith(Source + "__", StringComparison.Ordinal) == true && before.Skip(at).Count(m => m.Role == Roles.User) < 2;
    }

    // Começo da palavra falada → o que a planilha guarda. Um status novo do painel vale pelo próprio nome.
    private static readonly (string Stem, string Status)[] Spoken =
    [
        ("envi", "enviado"), ("mand", "enviado"), ("conclu", "concluido"), ("feit", "concluido"), ("pront", "concluido"), ("finaliz", "concluido"),
        ("post", "postado"), ("public", "postado"), ("publiq", "postado"), ("visit", "visitado"), ("vi", "visitado"), ("avali", "visitado"),
        ("descart", "descartado"), ("resol", "resolvido"), ("pendent", "pendente"),
    ];

    /// <summary>"postei", "enviada", "concluir" → o status da planilha. Nulo se não é nenhum que o painel conhece.</summary>
    public static string? Status(string spoken, IEnumerable<string>? known = null)
    {
        var word = WakeWord.Normalize(spoken);
        if (word.Length < 2) return null;
        if (known?.FirstOrDefault(k => WakeWord.Normalize(k) is var s && (s == word || s.Length > 4 && word.Length > 4 && s[..^1] == word[..^1])) is { } own) return own;
        return Spoken.Where(s => s.Stem == "vi" ? word is "vi" or "vista" or "visto" : word.StartsWith(s.Stem, StringComparison.Ordinal)).Select(s => s.Status).FirstOrDefault();
    }

    /// <summary>"segunda", "dois" ou "3" → posição, a partir de zero. "ultima" → a última. Nulo se é um nome.</summary>
    public static int? Position(string which, int count) => WakeWord.Normalize(which) switch
    {
        "ultima" or "ultimo" => count - 1,
        "um" or "uma" or "primeiro" or "primeira" => 0,
        "dois" or "duas" or "segundo" or "segunda" => 1,
        "tres" or "terceiro" or "terceira" => 2,
        "quatro" or "quarto" or "quarta" => 3,
        "cinco" or "quinto" or "quinta" => 4,
        var n => int.TryParse(n, out var i) ? i - 1 : null,
    };
}

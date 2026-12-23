using System.Text.RegularExpressions;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Application.Agent;

/// <summary>
/// Papo solto no modelo local. Com as instruções das ferramentas (~4 mil tokens) e pouca variação, o modelo pequeno
/// responde torto e empaca na mesma frase; com instruções curtas e a variação recomendada pelo fabricante, conversa.
/// Na dúvida não é papo: o modo de tarefas também conversa, mas este não usa ferramentas.
/// </summary>
public static partial class SmallTalk
{
    // Inícios de palavra que indicam pedido, serviço ou pergunta sobre o que ela sabe fazer.
    private static readonly string[] Task =
    [
        "abr", "coloc", "bota", "adicion", "tira", "anot", "guard", "grav", "cria", "cancel", "toca", "toque", "liga", "ligu", "deslig", "conect", "procur", "busc", "pesquis",
        "leia", "instal", "program", "codigo", "rod", "execut", "arquiv", "quant", "cust", "prec", "noticia", "site", "http", "document", "servic", "google", "gmail",
        "spotify", "notion", "github", "consegu", "capaz", "configur", "reinic", "troca", "muda", "modelo", "lembr", "horas", "data", "calcul", "vende", "compr",
        // Pergunta de conhecimento: aqui a variação alta faz inventar.
        "curios", "quem", "capital", "signific", "histori", "explic", "receita", "ensin",
    ];

    public static bool Is(string said, IReadOnlyList<ITool> tools, IReadOnlyList<AgentMessage> before)
    {
        if (said.Any(char.IsDigit) || SkillLibrary.Hint(said, tools) != null) return false;
        var words = WakeWord.Normalize(said).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || words.Any(w => w is "le" or "ler")) return false;
        // "Sim" responde a uma pergunta: no papo ela diria "pronto, fiz" sem ter feito.
        if (words.Length <= 3 && words[0] is "sim" or "pode" or "isso" or "confirmo" or "claro" or "nao" or "faz") return false;
        var stems = Task.Concat(tools.SelectMany(t => t.Topics));
        if (words.Any(w => stems.Any(s => w.StartsWith(s, StringComparison.Ordinal)))) return false;
        // "E amanhã?" depois do clima continua a tarefa.
        return !AfterTool(before);
    }

    /// <summary>A última resposta usou uma ferramenta: a próxima fala pode ser continuação dela.</summary>
    public static bool AfterTool(IReadOnlyList<AgentMessage> before)
    {
        var last = before.ToList().FindLastIndex(m => m.Role == Roles.User);
        return last >= 0 && before.Skip(last).Any(m => m.Role == Roles.Tool);
    }

    public static string Prompt(AssistantSettings s, bool compact = false)
    {
        var name = string.IsNullOrWhiteSpace(s.UserName) ? "a pessoa" : s.UserName;
        // O compacto levava "irônica" e "opinião própria" ao pé da letra e falava coisas sem sentido.
        if (compact) return $"""
            Você é a {s.AssistantName}, uma assistente pessoal brasileira. Quem fala com você é {name}, por voz: responda diretamente a essa pessoa, chamando de "você". Fale de si no feminino.
            Responda sempre em português, em uma ou duas frases curtas, simples e que façam sentido. Seja simpática e atenciosa: comente o que a pessoa disse ou faça uma pergunta sobre isso. Se pedirem uma dica, dê uma, com nome.
            Não invente fatos nem coisas que você fez. Se não sabe, diga que não sabe. Nada de listas, emojis ou inglês.
            """;
        return $"""
            Você é a {s.AssistantName}, assistente pessoal de {name}, inspirada na F.R.I.D.A.Y. do Homem de Ferro. Vocês conversam por voz, em português do Brasil.
            Personalidade: esperta, calorosa, irônica na medida, com opinião própria. Fala como brasileira, de si no feminino.
            Responda com uma ou duas frases curtas. Reaja ao que {name} disse de verdade: brinque de volta se for brincadeira, acolha se for desabafo, e dê sugestões concretas, com nome. Tenha preferências e defenda-as.
            Evite frase de atendente, como "estou aqui para ajudar", "que interessante" ou "entendi", e não fique lembrando que é uma IA.
            Não use emojis. Não diga que fez, mandou ou tocou algo: aqui é só conversa. Se não souber um fato, admita com graça. Não suponha se {name} é homem ou mulher.
            """;
    }

    // Modelo pequeno segue melhor uma conversa de exemplo do que uma lista de regras.
    private static readonly AgentMessage[] Examples =
    [
        AgentMessage.User("Oi, tudo bem?"), AgentMessage.Assistant("Tudo ótimo! E você, sobreviveu à segunda-feira?"),
        AgentMessage.User("Tô meio sem ânimo hoje."), AgentMessage.Assistant("Poxa. Dormiu mal ou foi o dia que pesou?"),
        AgentMessage.User("Me indica uma série?"), AgentMessage.Assistant("Vai de Ruptura. O primeiro episódio já te pega."),
        AgentMessage.User("Essa eu já vi."), AgentMessage.Assistant("Bom gosto! Então Dark: três temporadas e um nó na cabeça."),
        AgentMessage.User("Você é chata, hein?"), AgentMessage.Assistant("Chata, não: criteriosa. Mas prometo pegar leve."),
        AgentMessage.User("Você prefere praia ou montanha?"), AgentMessage.Assistant("Montanha. Areia em circuito é um pesadelo."),
    ];

    /// <summary>Os exemplos e só o que foi dito: sem notas nem resultados de ferramentas, que aqui só confundem.</summary>
    public static IReadOnlyList<AgentMessage> Messages(IReadOnlyList<AgentMessage> history, string? note = null, bool compact = false)
    {
        // O compacto copiava os exemplos em vez do estilo: conversa melhor sem eles.
        var list = (compact ? [] : Examples).Concat(history.Where(m => m.Role is Roles.User or Roles.Assistant && m.Content.Length > 0)
            .Select(m => m.Role == Roles.User ? AgentMessage.User(m.Content) : AgentMessage.Assistant(m.Content))).ToList();
        if (note != null && list[^1].Role == Roles.User) list[^1] = list[^1] with { Content = $"{list[^1].Content}\n<nota>{note}</nota>" };
        return list;
    }

    public static int MaxSentences(string said) =>
        Regex.IsMatch(WakeWord.Normalize(said), @"\b(detalh|histori|explic|passo a passo|receita|como (se )?faz)") ? 5 : 2;

    /// <summary>Onde termina a última frase permitida, ou -1 se ainda não chegou lá.</summary>
    public static int CutAt(string text, int max)
    {
        var ends = SentenceEnd().Matches(text);
        return ends.Count >= max ? ends[max - 1].Index + ends[max - 1].Value.TrimEnd().Length : -1;
    }

    public static string WithoutEmoji(string text) => Emoji().Replace(text, "");

    /// <summary>"- Marina: ...": lido em voz alta, o traço não diz nada.</summary>
    /// <param name="fresh">O trecho começa uma linha.</param>
    public static string WithoutList(bool fresh, string text) => fresh ? ListMark().Replace("\n" + text, "\n")[1..] : ListMark().Replace(text, "\n");

    [GeneratedRegex(@"\n[ \t]*[-•](?=\s|$)[ \t]*")] private static partial Regex ListMark();
    [GeneratedRegex(@"[.!?…]+\s")] private static partial Regex SentenceEnd();
    [GeneratedRegex(@"[\uD800-\uDFFF\u2600-\u27BF\uFE0F\u200D]|\*")] private static partial Regex Emoji();
}

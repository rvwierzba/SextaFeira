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
        var stems = Task.Concat(tools.SelectMany(t => t.Topics));
        if (words.Any(w => stems.Any(s => w.StartsWith(s, StringComparison.Ordinal)))) return false;
        // "E amanhã?" depois do clima continua a tarefa.
        var last = before.ToList().FindLastIndex(m => m.Role == Roles.User);
        return last < 0 || !before.Skip(last).Any(m => m.Role == Roles.Tool);
    }

    public static string Prompt(AssistantSettings s) =>
        $"Você é a {s.AssistantName}, uma IA que conversa por voz com {(string.IsNullOrWhiteSpace(s.UserName) ? "quem está falando" : s.UserName)} em português do Brasil, como uma amiga esperta e bem-humorada. " +
        "Fale de si no feminino. Responda à última fala em uma ou duas frases curtas, com sentido e sem emojis. Você não tem corpo nem vida pessoal. " +
        "Aqui é só conversa: nunca diga que fez, mandou ou tocou algo. Se não souber um fato, diga que não sabe.";

    // Modelo pequeno segue melhor uma conversa de exemplo do que uma lista de regras.
    private static readonly AgentMessage[] Examples =
    [
        AgentMessage.User("Oi, tudo bem?"), AgentMessage.Assistant("Tudo ótimo por aqui! E com você?"),
        AgentMessage.User("Tô meio sem ânimo hoje."), AgentMessage.Assistant("Poxa. Dormiu mal ou foi o dia que pesou?"),
        AgentMessage.User("Me indica uma série?"), AgentMessage.Assistant("Vai de Stranger Things, é difícil parar no primeiro episódio."),
        AgentMessage.User("Essa eu já vi."), AgentMessage.Assistant("Então tenta Dark. É mais cabeça, mas prende muito."),
        AgentMessage.User("Você é chata, hein?"), AgentMessage.Assistant("Ui, essa doeu! Prometo caprichar mais."),
    ];

    /// <summary>Os exemplos e só o que foi dito: sem notas nem resultados de ferramentas, que aqui só confundem.</summary>
    public static IReadOnlyList<AgentMessage> Messages(IReadOnlyList<AgentMessage> history)
    {
        var list = Examples.Concat(history.Where(m => m.Role is Roles.User or Roles.Assistant && m.Content.Length > 0)
            .Select(m => m.Role == Roles.User ? AgentMessage.User(m.Content) : AgentMessage.Assistant(m.Content))).ToList();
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

    [GeneratedRegex(@"[.!?…]+\s")] private static partial Regex SentenceEnd();
    [GeneratedRegex(@"[\uD800-\uDFFF\u2600-\u27BF\uFE0F\u200D]|\*")] private static partial Regex Emoji();
}

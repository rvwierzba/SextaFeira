using System.Text.RegularExpressions;

namespace SextaFeira.Application.Agent;

/// <summary>
/// "Você consegue pesquisar no Google?" é pergunta sobre ela, não um pedido: responde na hora e se oferece.
/// Só vale quando a frase não traz nada concreto; "você consegue ver o preço do dólar?" é pedido e segue o caminho normal.
/// </summary>
public static partial class Abilities
{
    private sealed record Ability(string Tool, string[] About, string[] With, string Answer);

    private static readonly string[] Any =
        ["no", "na", "do", "da", "de", "pelo", "pela", "em", "o", "a", "os", "as", "um", "uma", "umas", "por", "exemplo", "pra", "para", "mim", "gente", "me", "tambem", "ai", "agora", "mesmo", "sobre",
         "coisa", "coisas", "algo", "alguma", "algumas", "algum", "qualquer", "meu", "meus", "minha", "minhas", "ou", "nao", "ne", "sozinha", "fazer", "faz", "isso"];

    private static readonly Ability[] All =
    [
        new("web_search", ["pesquisa", "pesquisas", "pesquisar", "procurar", "buscar", "busca", "buscas"], ["google", "internet", "web", "net", "navegador", "informacao", "informacoes"], "Consigo, sim. O que você quer que eu procure?"),
        new("gmail__search", ["email", "emails", "mail", "mails", "gmail"], ["e", "ler", "ver", "olhar", "acessar", "checar", "abrir"], "Consigo ler, sim. Quer que eu veja se chegou algum novo?"),
        new("get_weather", ["clima", "previsao"], ["tempo", "ver", "dizer", "olhar", "consultar"], "Consigo, sim. De qual cidade?"),
        new("where_am_i", ["localizacao"], ["buscar", "achar", "saber", "descobrir", "ver", "pegar", "onde", "eu", "estou", "to", "tempo", "real", "precisa", "exata", "atual", "maneira", "forma", "mais", "sem"], "Consigo, se você deixar. Me pergunta onde você está, e eu peço a permissão na tela."),
        new("play_music", ["musica", "musicas", "spotify", "playlist"], ["tocar", "colocar", "botar", "por"], "Consigo, sim. O que você quer ouvir?"),
        new("create_document", ["documento", "documentos", "planilha", "planilhas", "pdf", "word", "excel"], ["criar", "escrever", "montar", "e"], "Consigo, sim. Sobre o que vai ser?"),
        new("open_on_computer", ["site", "sites", "programa", "programas", "aplicativo", "aplicativos", "navegador", "youtube"], ["abrir", "acessar", "e"], "Consigo, sim. O que você quer que eu abra?"),
        new("set_reminder", ["lembrete", "lembretes", "alarme", "timer", "lembrar"], ["criar", "marcar", "colocar", "e"], "Consigo, sim. Do que eu te lembro, e quando?"),
    ];

    /// <param name="has">Existe uma ferramenta que começa com este nome?</param>
    public static string? Answer(string said, Func<string, bool> has)
    {
        if (Asks().Matches(WakeWord.Normalize(said)) is not [.., var asked]) return null;
        var words = asked.Groups["what"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // Ler ela lê; mandar, ainda não. Melhor dizer do que prometer.
        if (words.Any(w => w is "mandar" or "enviar" or "responder") && words.Any(w => w is "email" or "emails" or "mail" or "mails") && !has("gmail__send") && has("gmail__"))
            return "Ainda não. Por enquanto eu só leio os seus e-mails.";
        return All.FirstOrDefault(a => words.Any(a.About.Contains) && words.All(w => a.About.Contains(w) || a.With.Contains(w) || Any.Contains(w)) && has(a.Tool))?.Answer;
    }

    [GeneratedRegex(@"(?:\b(?:voce|vc|tu)(?: (?:ja|tambem|ai))? (?:consegue|sabe|e capaz de)|\bse (?:voce|vc) pode) (?<what>.+?)(?=$| (?:voce|vc) (?:consegue|sabe))", RegexOptions.CultureInvariant)]
    private static partial Regex Asks();
}

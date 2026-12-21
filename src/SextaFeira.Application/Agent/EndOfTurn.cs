namespace SextaFeira.Application.Agent;

/// <summary>
/// A pessoa terminou ou só parou para pensar? Olha se a frase ficou no ar ("me lembra de...", "coloca leite e...").
/// Errar aqui custa pouco: se ela voltar a falar antes da resposta, as duas partes viram um pedido só.
/// </summary>
public static class EndOfTurn
{
    // Palavras que em português pedem continuação (já sem acento, como sai de WakeWord.Normalize).
    private static readonly HashSet<string> Open =
    [
        "de", "do", "da", "dos", "das", "em", "no", "na", "nos", "nas", "num", "numa", "para", "pra", "pro", "por", "pelo", "pela",
        "com", "sem", "sobre", "ate", "entre", "ao", "aos", "e", "ou", "mas", "que", "se", "porque", "quando", "como", "onde", "qual",
        "o", "a", "os", "as", "um", "uma", "uns", "umas", "meu", "minha", "meus", "minhas", "seu", "sua", "esse", "essa", "este", "esta",
        "eh", "ah", "hum", "hmm", "tipo", "entao", "coloca", "adiciona", "pesquisa", "procura", "preciso", "gostaria",
    ];

    // Fecham uma pergunta: "por quê?", "faz como?", "você está onde?".
    private static readonly HashSet<string> ClosesQuestion = ["que", "como", "quando", "onde", "qual"];

    public static bool LooksUnfinished(string text)
    {
        var t = text.TrimEnd();
        if (t.EndsWith("...") || t.EndsWith('…') || t.EndsWith(',')) return true;
        var words = WakeWord.Normalize(t).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2) return false; // "É." e "Então?" sozinhos são respostas
        if (words[^2] == "me" && words[^1] is ("lembra" or "lembre" or "avisa" or "diz" or "fala")) return words.Length <= 3;
        return Open.Contains(words[^1]) && !(t.EndsWith('?') && ClosesQuestion.Contains(words[^1]));
    }
}

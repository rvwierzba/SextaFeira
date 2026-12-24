using System.Text.RegularExpressions;

namespace SextaFeira.Application.Agent;

/// <summary>
/// Em que língua está uma fala. Ela conversa em português e acompanha quem falar outra língua: ouve, responde e fala nela.
/// Decide pelas palavras mais comuns de cada uma, sem modelo. Na dúvida, fica na língua em que a conversa estava.
/// </summary>
public static partial class SpokenLanguage
{
    public const string Portuguese = "pt";

    private static readonly Dictionary<string, (string Name, HashSet<string> Words, string Wait)> Known = new()
    {
        ["pt"] = ("português", Set("o a os as um uma de do da dos das em no na nos nas que e é não com para pra por se eu você ele ela isso esse essa este esta meu minha seu sua foi está estou tem tenho ser mais mas como qual quais quem quando onde quanto muito já também me te lhe ao à às são sim oi olá bom boa hoje amanhã agora aqui vou vai quero pode obrigado obrigada tudo bem hora horas depois ontem mim só até sem sobre toca abre fala me"), ""),
        ["en"] = ("inglês", Set("the a an is are am was were be been what when where who why how which of in on at to for from with and or but not no yes it its it's i i'm you you're he she we they me my your his her our their this that these those do does did don't can can't could would will won't should have has had there here please thanks thank hello hi hey good morning night today tomorrow now tell show play open stop much many some any about just like want need know get let's let speak weather time sure ok"), "One moment."),
        ["es"] = ("espanhol", Set("el la los las un una unos unas de del en que y es no con para por se yo tú usted él ella eso ese esta este mi tu su fue está estoy tiene tengo ser más pero como cómo cuál quién cuándo dónde cuánto muy ya también me te le al son sí hola buenos buenas días hoy mañana ahora aquí voy va quiero puede puedes gracias todo bien hora ayer sin sobre qué hay hace hacer favor muchas dime noches lluvia tiempo"), "Un momento."),
        ["fr"] = ("francês", Set("le la les un une des du de en que et est pas ne non oui avec pour par se je tu vous il elle on nous ils ça ce cet cette mon ma ton votre était suis ai a ont être plus mais comme quel quelle qui quand où combien très déjà aussi me te lui au aux sont bonjour salut bonsoir aujourd'hui demain maintenant ici veux peux pouvez merci tout bien heure hier sans sur quoi fait faire est-ce c'est j'ai qu'est s'il plaît temps dis"), "Un instant."),
        ["it"] = ("italiano", Set("il lo la i gli le un uno una di del della in che e è non con per si io tu lei lui noi questo questa quello mio mia tuo sua era sono ho ha hai essere più ma come quale chi quando dove quanto molto già anche mi ti al ciao buongiorno buonasera oggi domani adesso qui voglio puoi può grazie tutto bene ora ore ieri senza su cosa che c'è fare fa favore dimmi tempo nel alla"), "Un momento."),
        ["de"] = ("alemão", Set("der die das ein eine einen von im in den dem dass und ist nicht mit für zu sich ich du sie er es wir ihr mein dein war bin habe hat haben sein mehr aber wie welche wer wann wo wieviel sehr schon auch mich dir mir sind ja nein hallo guten morgen tag abend heute jetzt hier will kann kannst können danke alles gut uhr gestern ohne über was gibt machen bitte wetter spiel öffne sag auf am"), "Einen Moment."),
    };
    private static HashSet<string> Set(string words) => [.. words.Split(' ')];

    public static bool IsPortuguese(string language) => language == Portuguese;
    public static string NameOf(string language) => Known.TryGetValue(language, out var l) ? l.Name : language;
    /// <summary>"Um instante", na língua da conversa.</summary>
    public static string Wait(string language) => Known[language].Wait;

    /// <param name="before">A língua da conversa até aqui. Para sair dela é preciso certeza: um "ok" ou "play" não bastam.</param>
    public static string Detect(string text, string before = Portuguese)
    {
        var words = Word().Matches(Name().Replace(text.ToLowerInvariant().Replace('’', '\''), " ")).Select(m => m.Value).ToList();
        if (words.Count == 0) return before;
        var scores = Known.ToDictionary(l => l.Key, l => words.Count(l.Value.Words.Contains));
        var current = scores.GetValueOrDefault(before);
        var (best, hits) = scores.OrderByDescending(s => s.Value).Select(s => (s.Key, s.Value)).First();
        if (best == before || hits <= current) return before;
        // "Toca The Dark Side of the Moon": o pedido é em português, o resto é nome.
        if (IsPortuguese(before) && Known[before].Words.Contains(words[0]) && !Known[best].Words.Contains(words[0])) return before;
        // Pelo menos duas palavras só daquela língua, e uma boa parte da frase: um nome de música em inglês não troca a língua.
        var own = words.Distinct().Count(w => Known[best].Words.Contains(w) && !Known[before].Words.Contains(w));
        return best == Portuguese || own >= 2 && hits * 3 >= words.Count || own == words.Distinct().Count() && Greeting().IsMatch(text) ? best : before;
    }

    /// <summary>O que dizer ao modelo quando a conversa não está em português. Nulo se está.</summary>
    public static string? Hint(string language) => IsPortuguese(language) ? null : $"a pessoa falou em {NameOf(language)}: responda só em {NameOf(language)}";

    [GeneratedRegex(@"[\p{L}]+(?:'[\p{L}]+)?")] private static partial Regex Word();
    // O nome dela não diz em que língua a pessoa fala.
    [GeneratedRegex(@"\b(?:sexta[ -]?feira|friday|sexta)\b")] private static partial Regex Name();
    [GeneratedRegex(@"^\W*(?:hello|hi|good (?:morning|night|evening)|hola|buenos d[ií]as|bonjour|bonsoir|salut|ciao|buongiorno|hallo|guten (?:morgen|tag|abend)|thank you|thanks|gracias|merci|grazie|danke)\b", RegexOptions.IgnoreCase)] private static partial Regex Greeting();
}

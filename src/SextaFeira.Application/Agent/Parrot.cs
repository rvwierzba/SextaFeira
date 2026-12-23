namespace SextaFeira.Application.Agent;

/// <summary>
/// Modelo pequeno às vezes devolve a frase da pessoa ("estou testando você" → "Testando você!") ou repete a própria
/// resposta anterior, e daí não sai mais: cada repetição no histórico puxa a próxima. Pega isso antes de virar voz.
/// </summary>
public static class Parrot
{
    private static readonly HashSet<string> Greetings =
        ["bom dia", "boa tarde", "boa noite", "tudo bem", "tudo bom", "tudo certo", "ate mais", "ate logo", "ate amanha", "muito obrigada", "oi tudo bem", "ola tudo bem"];

    // Repetir estas é normal.
    private static readonly HashSet<string> Short = ["sim", "nao", "nao sei", "de nada", "certo", "ok", "pronto", "feito", "claro", "isso", "por nada"];

    /// <summary>A resposta inteira é só um pedaço da fala da pessoa.</summary>
    public static bool Echoes(string reply, string said)
    {
        var (r, s) = (WakeWord.Normalize(reply), WakeWord.Normalize(said));
        var words = Count(r);
        return words >= 2 && words * 2 >= Count(s) && !Greetings.Contains(r) && $" {s} ".Contains($" {r} ");
    }

    /// <summary>Repete uma resposta recente, dada a outra pergunta. Perguntar a mesma coisa de novo pode dar a mesma resposta.</summary>
    public static bool Repeats(string reply, string said, IReadOnlyList<AgentPair> recent)
    {
        var r = WakeWord.Normalize(reply);
        if (r.Length == 0 || Short.Contains(r) || Greetings.Contains(r) || AsksAgain(said)) return false;
        return recent.Any(p => WakeWord.Normalize(p.Reply) == r && !(said.Contains('?') && Similar(p.Said, said)));
    }

    /// <summary>
    /// Outra forma para uma resposta pronta que ela acabou de dar; nulo se não precisa. Ouvir a mesma frase três vezes
    /// parece defeito, mesmo quando a resposta está certa.
    /// </summary>
    public static string? Again(string ready, string said, IReadOnlyList<Domain.Agent.AgentMessage> before)
    {
        var recent = Recent(before);
        if (ready.EndsWith('?') || AsksAgain(said) || Short.Contains(WakeWord.Normalize(ready)) || ready.Split(' ').Length < 5 || recent.Count == 0 || recent[^1].Reply is not { } last) return null;
        if (last == ready) return $"Como eu disse: {char.ToLowerInvariant(ready[0])}{ready[1..]}";
        return last.EndsWith(ready[1..], StringComparison.Ordinal) ? "A resposta ainda é a mesma. Se não era isso que você queria saber, me pergunta de outro jeito?" : null;
    }

    /// <summary>A primeira frase ecoa a pessoa ou é quase a de uma resposta recente, com outras palavras.</summary>
    public static bool StartsAlike(string reply, string said, IReadOnlyList<AgentPair> recent)
    {
        var first = FirstSentence(reply);
        if (Echoes(first, said)) return true;
        return !AsksAgain(said) && Words(first).Length >= 4 && recent.Any(p => Overlap(first, FirstSentence(p.Reply)) >= 0.5);
    }

    private static string FirstSentence(string text)
    {
        var t = text.Trim();
        var end = t.IndexOfAny(['.', '!', '?', '…']);
        return end < 0 ? t : t[..end];
    }

    /// <summary>Ainda pode virar repetição? Enquanto puder, o texto não sai.</summary>
    public static bool MustHold(string soFar, IReadOnlyList<AgentPair> recent)
    {
        var t = soFar.TrimEnd();
        var end = t.IndexOfAny(['.', '!', '?', '…']);
        if ((end < 0 || end == t.Length - 1) && t.Length <= 80) return true;
        var n = WakeWord.Normalize(t);
        return recent.Any(p => WakeWord.Normalize(p.Reply).StartsWith(n, StringComparison.Ordinal));
    }

    /// <summary>As últimas trocas, da mais antiga para a mais nova.</summary>
    public static IReadOnlyList<AgentPair> Recent(IReadOnlyList<Domain.Agent.AgentMessage> before)
    {
        var pairs = new List<AgentPair>();
        var said = "";
        foreach (var m in before.TakeLast(16))
            if (m.Role == Domain.Agent.Roles.User) said = m.Content;
            else if (m.Role == Domain.Agent.Roles.Assistant && m.Content.Length > 0) pairs.Add(new(said, m.Content));
        return pairs.TakeLast(5).ToList();
    }

    /// <summary>Duas falas que dizem quase o mesmo.</summary>
    public static bool Similar(string a, string b) => Overlap(a, b) >= 0.6;

    private static double Overlap(string a, string b)
    {
        var (x, y) = (Words(a), Words(b));
        if (x.Length == 0 || y.Length == 0) return 0;
        return x.Intersect(y).Count() / (double)Math.Max(x.Length, y.Length);
    }

    private static bool AsksAgain(string said) => WakeWord.Normalize(said) is var s && (s.Contains("repet") || s.Contains("de novo") || s.Contains("outra vez") || s.Contains("nao ouvi") || s.Contains("nao entendi"));
    private static string[] Words(string t) => WakeWord.Normalize(t).Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
    private static int Count(string normalized) => normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
}

/// <summary>O que a pessoa disse e o que ouviu de volta.</summary>
public sealed record AgentPair(string Said, string Reply);

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SextaFeira.Application.Agent;

/// <summary>Detecta e remove a palavra de ativação ("Sexta-Feira", "Ei Sexta"...) de uma transcrição.</summary>
public static class WakeWord
{
    private static readonly string[] Fillers = ["ei", "hey", "ok", "oi", "ola", "olá", "e ai", "e aí", "fala", "oye", "hi"];
    private static readonly HashSet<string> FillerTokens = ["ei", "hey", "ok", "okay", "oi", "ola", "e", "ai", "fala", "oye", "hi", "alo", "opa", "eai", "ae"];

    private static readonly Regex Greeting = new("^(?:bom dia|boa tarde|boa noite|tudo bem|tudo bom|muito obrigad[oa]) ", RegexOptions.CultureInvariant);

    public static string Normalize(string text)
    {
        var decomposed = text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
        }
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    /// <summary>
    /// Procura a palavra de ativação nas primeiras palavras da frase.
    /// Retorna true e o comando sem a palavra de ativação (pode ser vazio se a pessoa só chamou).
    /// </summary>
    public static bool TryStrip(string transcript, IEnumerable<string> wakeWords, out string command)
    {
        command = transcript.Trim();
        var normalized = Normalize(transcript);
        if (normalized.Length == 0) return false;

        // "Bom dia, Sexta-feira, tudo bem?": o cumprimento faz parte do que foi dito a ela.
        if (Greeting.Match(normalized) is { Success: true } hello && TryStrip(DropLeadingWords(transcript, 2), wakeWords, out var after)
            && Normalize(DropLeadingWords(transcript, 2)) != Normalize(after) && !after.EndsWith(transcript.Trim(), StringComparison.Ordinal))
        {
            var said = Regex.Match(transcript, @"[\p{L}\p{N}]+[^\p{L}\p{N}]+[\p{L}\p{N}]+").Value;
            command = after.Length == 0 ? said + "." : $"{said}, {char.ToLowerInvariant(after[0])}{after[1..]}";
            return true;
        }

        // Ordena das mais longas para as mais curtas ("sexta feira" antes de "sexta").
        var candidates = wakeWords.Select(Normalize).Where(w => w.Length > 0).Distinct()
            .SelectMany(w => w == "sexta feira" ? new[] { w, "sex feira" } : [w]) // erro comum do reconhecedor
            .Select(w => w.Split(' ')).OrderByDescending(w => w.Length).ThenByDescending(w => w.Sum(t => t.Length)).ToList();
        var words = normalized.Split(' ');

        // Antes da palavra de ativação só podem vir até 3 interjeições ("ei", "ok", "oi"...),
        // senão "hoje é sexta?" ativaria a assistente.
        for (var start = 0; start <= Math.Min(3, words.Length - 1); start++)
        {
            if (start > 0 && !FillerTokens.Contains(words[start - 1])) break;
            foreach (var wake in candidates)
            {
                if (start + wake.Length > words.Length) continue;
                var matches = true;
                for (var k = 0; k < wake.Length && matches; k++)
                    matches = SoundsLike(words[start + k], wake[k], allowTypo: wake.Length > 1);
                if (!matches) continue;

                command = DropLeadingWords(transcript, start + wake.Length);
                return true;
            }
        }

        return TryStripTrailing(transcript, words, candidates, out command);
    }

    private static readonly HashSet<string> Weekdays = ["segunda", "terca", "quarta", "quinta", "sabado", "domingo", "feira"];

    /// <summary>Palavras que, antes de "sexta-feira", indicam o dia da semana e não um chamado.</summary>
    private static readonly HashSet<string> DayContext =
    [
        .. Weekdays, "a", "na", "da", "de", "pra", "para", "ate", "e", "ou", "essa", "esta", "nessa", "nesta", "dessa", "desta", "toda",
        "cada", "uma", "numa", "ultima", "proxima", "outra", "aquela", "naquela", "hoje", "amanha", "desde", "era", "foi", "so", "que",
    ];

    /// <summary>
    /// Vocativo no fim: "que horas são, Sexta-Feira?". O reconhecedor nem sempre põe a vírgula: aceita também outra
    /// pontuação antes do nome ou, sem nenhuma, uma pergunta em que o nome não parece o dia da semana.
    /// </summary>
    private static bool TryStripTrailing(string transcript, string[] words, List<string[]> candidates, out string command)
    {
        command = transcript.Trim();
        var body = transcript.TrimEnd(' ', '.', '!', '?', ',');
        var comma = body.LastIndexOfAny([',', '?', '!', '.', ';']);
        if (comma <= 0)
        {
            if (!transcript.TrimEnd().EndsWith('?')) return false;
            var named = candidates.FirstOrDefault(w => w.Length > 1 && w.Length < words.Length && w.SequenceEqual(words[^w.Length..]));
            if (named == null || DayContext.Contains(words[^(named.Length + 1)])) return false;
            var spoken = Regex.Matches(transcript, @"[\p{L}\p{N}]+");
            command = transcript[..spoken[^named.Length].Index].TrimEnd(' ', '-') + "?";
            return true;
        }
        var tail = Normalize(transcript[comma..]).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var wake = candidates.FirstOrDefault(w => w.Length > 1 && w.Length == tail.Length);
        if (wake == null || !wake.Zip(tail).All(p => SoundsLike(p.Second, p.First, allowTypo: true))) return false;
        var before = words.Length - tail.Length - 1;
        if (before < 0 || Weekdays.Contains(words[before])) return false; // "quinta, sexta-feira" é lista de dias
        command = transcript[..(transcript[comma] == '?' ? comma + 1 : comma)].Trim();
        return true;
    }

    /// <summary>
    /// Igualdade tolerante a erros de transcrição ("sesta", "cesta", "sexta"): palavras com 4+ letras
    /// podem diferir em uma letra.
    /// </summary>
    private static bool SoundsLike(string heard, string expected, bool allowTypo)
    {
        if (heard == expected) return true;
        heard = Phonetic(heard);
        expected = Phonetic(expected);
        if (heard == expected) return true;
        if (!allowTypo || expected.Length < 4 || Math.Abs(heard.Length - expected.Length) > 1) return false;
        return EditDistanceAtMostOne(heard, expected);
    }

    /// <summary>Forma fonética simplificada do português: "sexta", "sesta" e "cesta" viram "sesta".</summary>
    private static string Phonetic(string w) =>
        Regex.Replace(w.Replace("ss", "s").Replace("x", "s").Replace("z", "s"), "c(?=[ei])", "s");

    private static bool EditDistanceAtMostOne(string a, string b)
    {
        int i = 0, j = 0, edits = 0;
        while (i < a.Length && j < b.Length)
        {
            if (a[i] == b[j]) { i++; j++; continue; }
            if (++edits > 1) return false;
            if (a.Length > b.Length) i++;
            else if (a.Length < b.Length) j++;
            else { i++; j++; }
        }
        return edits + (a.Length - i) + (b.Length - j) <= 1;
    }

    internal static int EditDistance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
                (diagonal, row[j]) = (row[j], Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[^1];
    }

    public static bool IsOnlyFiller(string text)
    {
        var n = Normalize(text);
        return n.Length == 0 || Fillers.Contains(n);
    }

    private static string DropLeadingWords(string original, int count)
    {
        var matches = Regex.Matches(original, @"[\p{L}\p{N}]+");
        if (count <= 0 || matches.Count == 0) return original.Trim();
        if (count >= matches.Count) return "";
        var cut = matches[count - 1].Index + matches[count - 1].Length;
        return original[cut..].TrimStart(' ', ',', '.', '!', '?', '-', ':', ';').Trim();
    }
}

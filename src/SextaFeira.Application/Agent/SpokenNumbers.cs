using System.Globalization;
using System.Text.RegularExpressions;

namespace SextaFeira.Application.Agent;

/// <summary>
/// Escreve por extenso números, horas, datas e valores antes de virar voz. Fica no código porque modelo pequeno erra
/// ("tringenta e cinco") e a voz lê algarismos do jeito dela.
/// </summary>
public static partial class SpokenNumbers
{
    private static readonly string[] Small = ["zero", "um", "dois", "três", "quatro", "cinco", "seis", "sete", "oito", "nove", "dez", "onze", "doze",
        "treze", "quatorze", "quinze", "dezesseis", "dezessete", "dezoito", "dezenove"];
    private static readonly string[] Tens = ["", "", "vinte", "trinta", "quarenta", "cinquenta", "sessenta", "setenta", "oitenta", "noventa"];
    private static readonly string[] Hundreds = ["", "cento", "duzentos", "trezentos", "quatrocentos", "quinhentos", "seiscentos", "setecentos", "oitocentos", "novecentos"];
    private static readonly string[] Months = ["janeiro", "fevereiro", "março", "abril", "maio", "junho", "julho", "agosto", "setembro", "outubro", "novembro", "dezembro"];
    private static readonly string[] Ordinals = ["", "primeiro", "segundo", "terceiro", "quarto", "quinto", "sexto", "sétimo", "oitavo", "nono", "décimo"];
    // Terminam em "a", mas são masculinas.
    private static readonly HashSet<string> Masculine = ["dia", "dias", "problema", "problemas", "programa", "programas", "sistema", "sistemas", "mapa", "mapas", "para", "da", "na", "a", "e", "metade", "idioma", "idiomas", "tema", "temas", "quilograma", "quilogramas", "grama", "gramas"];
    private static readonly HashSet<string> Feminine = ["vez", "vezes", "noite", "noites", "tarde", "tardes", "mãe", "mães", "mulher", "mulheres", "ligação", "ligações", "opção", "opções", "reunião", "reuniões", "questão", "questões", "mão", "mãos", "lição", "lições", "informação", "informações", "sessão", "sessões", "televisão", "televisões", "parte", "partes", "chave", "chaves", "luz", "luzes", "série", "séries", "fase", "fases", "flor", "flores"];

    // Número brasileiro: 1.234 (milhar), 5,42 (decimal). Não mexe em nomes como F1, MP3 ou versões como 3.5.
    private const string Number = @"(?<![\w.,/:-])(?<n>\d{1,3}(?:\.\d{3})+|\d+)(?:,(?<d>\d+))?";

    [GeneratedRegex(@"(?<![\d/])(?<cue>(?:dia|em|até|desde|no|do|de) )?(?<d>\d{1,2})/(?<m>\d{1,2})(?:/(?<y>\d{4}))?(?![\d/])(?=(?:\s+(?<next>\p{L}+))?)")] private static partial Regex Date();
    [GeneratedRegex(@"(?<![\w:])(?<h>[01]?\d|2[0-3])(?:h(?<m>[0-5]\d)?|:(?<m>[0-5]\d))(?![\w:])")] private static partial Regex Time();
    [GeneratedRegex(@"(?<c>R\$|US\$)\s*(?<n>\d{1,3}(?:\.\d{3})+|\d+)(?:,(?<d>\d{1,2}))?(?<big>\s+(?:mil|milhão|milhões|bilhão|bilhões)\b)?")] private static partial Regex Money();
    [GeneratedRegex(@"(?<!\w)(?<n>\d{1,2})(?<g>[ºª])")] private static partial Regex Ordinal();
    [GeneratedRegex(Number + @"\s*(?:°\s*C?|º\s*C)(?!\w)")] private static partial Regex Degrees();
    [GeneratedRegex(Number + @"\s*%")] private static partial Regex Percent();
    [GeneratedRegex(Number + @"(?![\w]|[.,/:-]\d)(?=(?:\s+(?<next>\p{L}+))?)")] private static partial Regex Plain();

    public static string Expand(string text)
    {
        if (!text.Any(char.IsDigit)) return text;
        var t = Date().Replace(text, m =>
        {
            var (d, mo) = (int.Parse(m.Groups["d"].Value), int.Parse(m.Groups["m"].Value));
            if (d is < 1 or > 31 || mo is < 1 or > 12) return m.Value;
            // "1/2 xícara", "nota 8/10" e "24/7" não são datas.
            if (!m.Groups["y"].Success && !m.Groups["cue"].Success && (m.Groups["d"].Length < 2 || m.Groups["m"].Length < 2)) return d == 1 && mo == 2 && IsFeminine(m.Groups["next"].Value) ? "meia" : Fraction(d, mo);
            return $"{m.Groups["cue"].Value}{(d == 1 ? "primeiro" : Words(d))} de {Months[mo - 1]}{(m.Groups["y"].Success ? " de " + Words(long.Parse(m.Groups["y"].Value)) : "")}";
        });
        t = Time().Replace(t, m =>
        {
            var (h, min) = (int.Parse(m.Groups["h"].Value), m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value) : 0);
            return $"{Words(h, true)}{(min == 0 ? h is 0 or 1 ? " hora" : " horas" : " e " + Words(min))}";
        });
        t = Money().Replace(t, m =>
        {
            var (one, many) = m.Groups["c"].Value == "R$" ? ("real", "reais") : ("dólar", "dólares");
            if (m.Groups["big"].Success) return $"{Value(m)}{m.Groups["big"].Value}{(m.Groups["big"].Value.EndsWith("mil") ? "" : " de")} {many}";
            var whole = Parse(m);
            var cents = m.Groups["d"].Success ? int.Parse(m.Groups["d"].Value.PadRight(2, '0')) : 0;
            var spokenCents = $"{Words(cents)} centavo{(cents == 1 ? "" : "s")}";
            if (whole == 0 && cents > 0) return spokenCents;
            var millions = whole >= 1_000_000 && whole % 1_000_000 == 0 ? "de " : "";
            return $"{Words(whole)} {millions}{(whole == 1 ? one : many)}{(cents > 0 ? " e " + spokenCents : "")}";
        });
        t = Degrees().Replace(t, m => $"{Value(m)} {(Parse(m) == 1 && !m.Groups["d"].Success ? "grau" : "graus")}");
        t = Percent().Replace(t, m => $"{Value(m)} por cento");
        t = Ordinal().Replace(t, m => int.Parse(m.Groups["n"].Value) is > 0 and <= 10 and var i ? m.Groups["g"].Value == "ª" ? Ordinals[i][..^1] + "a" : Ordinals[i] : m.Value);
        return Plain().Replace(t, m => Value(m, IsFeminine(m.Groups["next"].Value)));
    }

    private static string Fraction(int a, int b) => (a, b) switch
    {
        (1, 2) => "meio", (1, 3) => "um terço", (2, 3) => "dois terços", (1, 4) => "um quarto", (3, 4) => "três quartos",
        (24, 7) => "vinte e quatro por sete", _ => $"{Words(a)} de {Words(b)}",
    };

    private static bool IsFeminine(string next)
    {
        var w = next.ToLowerInvariant();
        return !Masculine.Contains(w) && (Feminine.Contains(w) || new[] { "a", "as", "ade", "ades", "gem", "gens", "ção", "ções" }.Any(w.EndsWith));
    }

    private static long Parse(Match m) => long.TryParse(m.Groups["n"].Value.Replace(".", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : long.MaxValue;

    private static string Value(Match m, bool feminine = false)
    {
        var digits = m.Groups["n"].Value;
        // Códigos e telefones: algarismo por algarismo.
        if (digits.Length > 1 && digits[0] == '0' || digits.Length > 9 && !digits.Contains('.') || digits.Length > 15) return Digits(digits);
        var whole = Words(Parse(m), feminine);
        if (!m.Groups["d"].Success) return whole;
        var d = m.Groups["d"].Value;
        return $"{whole} vírgula {(d[0] == '0' || d.Length > 2 ? Digits(d) : Words(long.Parse(d)))}";
    }

    private static string Digits(string s) => string.Join(' ', s.Where(char.IsDigit).Select(c => Small[c - '0']));

    internal static string Words(long n, bool feminine = false)
    {
        if (n < 20) return feminine && n == 1 ? "uma" : feminine && n == 2 ? "duas" : Small[n];
        if (n < 100) return Tens[n / 10] + (n % 10 > 0 ? " e " + Words(n % 10, feminine) : "");
        if (n == 100) return "cem";
        if (n < 1000)
        {
            var hundred = Hundreds[n / 100];
            if (feminine && n >= 200) hundred = hundred[..^2] + "as";
            return hundred + (n % 100 > 0 ? " e " + Words(n % 100, feminine) : "");
        }
        if (n < 1_000_000) return (n / 1000 == 1 ? "mil" : Words(n / 1000, feminine) + " mil") + Rest(n % 1000, feminine);
        var (unit, one, many) = n < 1_000_000_000 ? (1_000_000L, "milhão", "milhões") : (1_000_000_000L, "bilhão", "bilhões");
        return $"{Words(n / unit)} {(n / unit == 1 ? one : many)}{Rest(n % unit, feminine)}";
    }

    // "mil e duzentos", "mil e cinco", mas "mil duzentos e trinta".
    private static string Rest(long r, bool feminine) =>
        r == 0 ? "" : (r < 100 || r < 1000 && r % 100 == 0 ? " e " : " ") + Words(r, feminine);
}

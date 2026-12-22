using System.Text.RegularExpressions;

namespace SextaFeira.Application.Agent;

/// <summary>O que dá para saber, pelo código, de um pedido de documento: formato, onde guardar e quem escreve.</summary>
public sealed partial record MakeRequest(string Format, string Place, string Maker, bool Drive)
{
    private const RegexOptions Opt = RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\b(?:google )?drive\b|\bgoogle (?:docs|documentos|planilhas|sheets)\b", Opt)] private static partial Regex ToDrive();
    [GeneratedRegex(@"\b(?:n[ao]s?|em|pr[ao]s?|para [ao]s?|dentro d[aeo]) (?:minh[ao]s? |meus? )?(?<p>area de trabalho|desktop|documentos|downloads|imagens|fotos)\b|\bna (?:minha )?(?<p>pasta [\p{L}\d][\p{L}\d _-]{0,40}?)[.!?,]?$", Opt)] private static partial Regex Where();
    [GeneratedRegex(@"\b(?:claude?|claud[ei]\w*|cloud)\b", Opt)] private static partial Regex Claude();
    [GeneratedRegex(@"\b(?:gemini|gemeni|jemini|antigravity)\b", Opt)] private static partial Regex Gemini();
    /// <summary>"Faz um PDF disso": falta o assunto, que está nas falas de antes.</summary>
    [GeneratedRegex(@"\b(?:isso|disso|nisso|isto|disto|esse assunto|esse tema|essa pesquisa|dessa pesquisa)\b", Opt)] private static partial Regex Earlier();

    // O primeiro que aparecer na lista vence: "planilha em PDF" é um PDF.
    private static readonly (string Format, Regex Heard)[] Formats =
    [
        ("pdf", new(@"\bp\.?d\.?f\b|\bpe de efe\b", Opt)), ("csv", new(@"\bcsv\b", Opt)), ("xlsx", new(@"\b(?:planilhas?|excel|xlsx|sheets)\b", Opt)), ("docx", new(@"\b(?:word|docx?|uorde?)\b", Opt)),
        ("md", new(@"\b(?:markdown|marc?down|\.?md|eme de)\b", Opt)), ("html", new(@"\bhtml\b", Opt)), ("txt", new(@"\b(?:txt|arquivo de texto|texto simples|texto puro)\b", Opt)),
    ];

    public static MakeRequest Read(string said)
    {
        var text = Intents.Fold(said.Trim());
        return new(Formats.FirstOrDefault(f => f.Heard.IsMatch(text)).Format ?? "docx", Where().Match(text).Groups["p"].Value,
            Gemini().IsMatch(text) ? "antigravity" : Claude().IsMatch(text) ? "claude" : "", ToDrive().IsMatch(text));
    }

    public static bool NeedsEarlier(string said) => Earlier().IsMatch(Intents.Fold(said));
}

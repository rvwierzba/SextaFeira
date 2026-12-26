using System.Text.RegularExpressions;

namespace SextaFeira.Application.Agent;

/// <summary>
/// Os modelos de fala foram treinados com português e escrevem nomes estrangeiros pelo som: "Gmail" saía "e mail", "Gimeo"
/// ou "Gimeil". Cada forma daqui saiu de uma gravação (tests/SextaFeira.Evals --ears) e não é palavra do português.
/// </summary>
public static partial class HeardNames
{
    private static readonly (Regex Heard, string Name)[] All =
    [
        (Gmail(), "Gmail"), (Phone(), "iPhone"), (Spotify(), "Spotify"), (WhatsApp(), "WhatsApp"), (YouTube(), "YouTube"),
        (GitHub(), "GitHub"), (Corinthians(), "Corinthians"), (Baixaki(), "Baixaki"), (Mail(), "e-mail$1"),
    ];

    public static string Fix(string heard) => All.Aggregate(heard, (text, n) => n.Heard.Replace(text, n.Name));

    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\b(?:g|gu|gi|ji|dji)[ -]?(?:e[ -]?)?mail\b|\b(?:gi|ji|dji)m(?:e|ei|eo|eu|ea|el|eio|eia|eil|eiu|ail)\b", Opt)] private static partial Regex Gmail();
    [GeneratedRegex(@"\bi[ -]?(?:pone|fone|phone)\b|\baifone\b", Opt)] private static partial Regex Phone();
    [GeneratedRegex(@"\b(?:e?spot[iy]?f+(?:y|ai|e)?|e?spotif+)\b", Opt)] private static partial Regex Spotify();
    [GeneratedRegex(@"\b(?:wh?ats|uats|uots|uótis|uátis)[ -]?(?:app?|zap)\b", Opt)] private static partial Regex WhatsApp();
    [GeneratedRegex(@"\b(?:you[ -]?tube|iutub[ei]?)\b", Opt)] private static partial Regex YouTube();
    [GeneratedRegex(@"\b(?:gu?|b)it[ -]?(?:hub|rub|hab|rab)\b", Opt)] private static partial Regex GitHub();
    [GeneratedRegex(@"\bcor[ií]n(?:tins|tinas|tians|thians|tianos)\b", Opt)] private static partial Regex Corinthians();
    [GeneratedRegex(@"\bbaixa king\b", Opt)] private static partial Regex Baixaki();
    [GeneratedRegex(@"\be[ -]?mail(s?)\b", Opt)] private static partial Regex Mail();
}

using System.Text.RegularExpressions;

namespace SextaFeira.Application.Agent;

/// <summary>
/// "Coloquei na lista de compras." Sem ter chamado nada, é mentira: os dois modelos pequenos fazem isso.
/// Quem sabe se algo foi feito é o código; a resposta que afirma o contrário não chega a ser falada.
/// </summary>
public static partial class Claims
{
    // "Entendido." "Pronto, Ana!" "Claro," antes do que importa.
    private const string Opening = @"^\W*(?:(?:entendi(?:do)?|pronto|prontinho|feito|certo|ok|okay|beleza|claro|combinado|perfeito|ta bom|esta bem|tudo bem|sim|ja|agora|eu)\b(?:,? \w+(?=[,.!]))?\W*)*";

    /// <summary>A resposta começa dizendo que já fez algo que só uma ferramenta faz.</summary>
    public static bool Done(string reply) => Did().IsMatch(Intents.Fold(reply));

    /// <summary>Ainda não dá para saber: falta chegar a palavra que decide.</summary>
    public static bool Undecided(string soFar) => Start().Match(Intents.Fold(soFar)) is var m && !soFar[m.Length..].TrimStart().Contains(' ') && soFar.Length <= 80;

    [GeneratedRegex(Opening, RegexOptions.CultureInvariant)]
    private static partial Regex Start();
    [GeneratedRegex(Opening + @"(?:coloquei|botei|adicionei|acrescentei|inclui|anotei|marquei|agendei|programei|criei|salvei|guardei|enviei|mandei|removi|tirei|apaguei|cancelei|esvaziei)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Did();
}

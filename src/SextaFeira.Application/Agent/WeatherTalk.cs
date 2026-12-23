using System.Text.RegularExpressions;

namespace SextaFeira.Application.Agent;

/// <summary>
/// "Como está o tempo?" tem resposta certa nos números: o código a monta na hora. Pelo modelo, a mesma frase levava de
/// 4 a 10 segundos no processador, e às vezes saía com o dia trocado.
/// </summary>
public static partial class WeatherTalk
{
    /// <summary>A resposta falada, ou nulo se a pergunta pede mais do que isto (aí o modelo conta).</summary>
    public static string? Say(string result, string said)
    {
        var text = Intents.Prepare(said).Text;
        if (Place().Match(result) is not { Success: true } place || Now().Match(result) is not { Success: true } now) return null;
        if (OtherDay().IsMatch(text)) return null;
        var day = text.Contains("depois de amanha") ? "Depois de amanhã" : Tomorrow().IsMatch(text) ? "Amanhã" : "Hoje";
        var days = Day().Matches(result).ToDictionary(m => m.Groups["day"].Value);
        if (!days.TryGetValue(day, out var d)) return null;

        var where = place.Groups["note"].Value is var note && note.StartsWith("localização") && place.Groups["name"].Value.StartsWith("onde") ? "Onde você está" : $"Em {place.Groups["name"].Value}";
        var (min, max, rain) = (d.Groups["min"].Value, d.Groups["max"].Value, int.TryParse(d.Groups["rain"].Value, out var r) ? r : -1);
        // O provedor de internet erra a cidade: melhor dizer que é um palpite.
        var guess = note.StartsWith("palpite") ? " Se essa não é a sua cidade, me diz qual é." : "";
        var when = day.ToLowerInvariant();
        if (rain >= 0 && Rain().IsMatch(text))
        {
            var chance = rain >= 60 ? $"É bem provável: {rain}% de chance de chuva" : rain >= 30 ? $"Pode ser: {rain}% de chance de chuva" : $"Acho difícil: só {rain}% de chance de chuva";
            return $"{chance} {when} {char.ToLowerInvariant(where[0])}{where[1..]}, com máxima de {max} graus.{guess}";
        }
        if (day != "Hoje") return $"{where}, {when}: {d.Groups["sky"].Value}, entre {min} e {max} graus{(rain >= 0 ? $", com {rain}% de chance de chuva" : "")}.{guess}";
        var (degrees, feels) = (now.Groups["now"].Value, now.Groups["feels"].Value);
        var far = int.TryParse(degrees, out var a) && int.TryParse(feels, out var b) && Math.Abs(a - b) >= 3;
        return $"{where} faz {degrees} {(degrees is "1" or "-1" ? "grau" : "graus")} agora{(far ? $", com sensação de {feels}" : "")}, {now.Groups["sky"].Value}. Hoje chega a {max}{(rain >= 0 ? $", com {rain}% de chance de chuva" : "")}.{guess}";
    }

    private const RegexOptions Opt = RegexOptions.CultureInvariant | RegexOptions.Multiline;
    [GeneratedRegex(@"^Local: (?<name>[^(,\r\n]+?)(?:,[^(\r\n]*?)?(?: \((?<note>[^\r\n]*)\))?\r?$", Opt)] private static partial Regex Place();
    [GeneratedRegex(@"^Agora: (?<now>-?\d+)°C \(sensação (?<feels>-?\d+)°C\), (?<sky>[^,\r\n]+),", Opt)] private static partial Regex Now();
    [GeneratedRegex(@"^(?<day>Hoje|Amanhã|Depois de amanhã): (?<sky>[^,\r\n]+), mín (?<min>-?\d+)°C, máx (?<max>-?\d+)°C, chance de chuva (?<rain>\d*)", Opt)] private static partial Regex Day();
    [GeneratedRegex(@"\b(?:segunda|terca|quarta|quinta|sexta|sabado|domingo|semana|dia \d+|manha|tarde|noite|madrugada|umidade|vento)\b", Opt)] private static partial Regex OtherDay();
    [GeneratedRegex(@"\bamanha\b", Opt)] private static partial Regex Tomorrow();
    [GeneratedRegex(@"\bchov\w*|\bchuva\b", Opt)] private static partial Regex Rain();
}

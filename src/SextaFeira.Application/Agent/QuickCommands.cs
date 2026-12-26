using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SextaFeira.Application.Agent;

/// <summary>
/// Hora, data, timer e leitura de lista respondidos na hora, sem o modelo de IA. Só vale quando a frase inteira é o pedido;
/// qualquer coisa a mais ("...e me conta uma piada") segue o caminho normal.
/// </summary>
public static partial class QuickCommands
{
    public sealed record Quick(string? Reply, string? Tool = null, string? ArgumentsJson = null)
    {
        /// <summary>O modelo conta o resultado; sem isso, a saída da ferramenta já é a resposta.</summary>
        public bool Tell { get; init; }
        /// <summary>O "pronto" fica só na tela: a pessoa já vê o que aconteceu.</summary>
        public bool Quiet { get; init; }
        /// <summary>Monta a resposta com o resultado, sem o modelo. Nulo se não sabe: aí o modelo conta.</summary>
        public Func<string, string?>? Say { get; init; }
        /// <summary>O que dizer quando a busca volta vazia: assim ninguém inventa um resultado.</summary>
        public string? Empty { get; init; }
        /// <summary>Ferramenta que abre o primeiro resultado ("lê o e-mail da Marina").</summary>
        public string? Open { get; init; }
        /// <summary>A pessoa mandou pesquisar: além de contar, abre a busca na tela dela.</summary>
        public bool Show { get; init; }
        /// <summary>Assunto citado, para escolher entre os resultados.</summary>
        public string About { get; init; } = "";
    }

    private static readonly CultureInfo PtBr = new("pt-BR");
    private static readonly Dictionary<string, int> Numbers = Enumerable.Range(1, 99)
        .SelectMany(n => new[] { (WakeWord.Normalize(SpokenNumbers.Words(n)), n), (WakeWord.Normalize(SpokenNumbers.Words(n, true)), n) })
        .Append(("catorze", 14)).DistinctBy(p => p.Item1).ToDictionary(p => p.Item1, p => p.Item2);

    [GeneratedRegex(@"^(?:(?:ei|oi|ola) )?sexta(?: feira)? ")] private static partial Regex Name();
    [GeneratedRegex(@"^(?:me (?:diz|fala) )?(?:que horas? (?:sao|e|que e|tem)|qual (?:e )?a hora)(?: (?:agora|ai|por favor))*$")] private static partial Regex Hour();
    [GeneratedRegex(@"^(?:me (?:diz|fala) )?(?:que|qual) (?:dia|data|e a data)(?: da semana)? (?:e|de) hoje$|^hoje e que dia$")] private static partial Regex Today();
    [GeneratedRegex(@"^(?:(?:por favor )?(?:coloca|bota|poe|faz|cria|inicia|liga|marca|quero|me da) )?(?:um |o )?(?:timer|cronometro) (?:de|para|pra|em|daqui a) (?<t>.+?)(?: (?:para|pra|pro|do|da|de) (?:o |a )?(?<label>\p{L}[\p{L} ]{1,40}))?(?: por favor)?$")] private static partial Regex Timer();
    [GeneratedRegex(@"^me (?:avisa|avise|chama) (?:em|daqui a|daqui) (?<t>.+?)(?: por favor)?$")] private static partial Regex Warn();

    [GeneratedRegex(@"(?:timer|cronometro) (?:para|pra) (?:as )?\S+(?: \S+)? horas?$")] private static partial Regex HourOnly();

    [GeneratedRegex(@"^(?:o )?que (?:e que )?(?:tem|ta|esta|falta) (?:na|n) (?:minha )?lista (?:de |do |da )?(?<list>\p{L}+)$|^(?:me )?(?:mostra|mostre|le|leia|fala|diz) (?:a |minha |a minha )?lista (?:de |do |da )?(?<list>\p{L}+)$")] private static partial Regex ShowList();

    [GeneratedRegex(@"^(?:(?:quais|que)(?: sao)?(?: os)?(?: meus)? (?:lembretes?|timers?)(?: (?:que )?(?:eu )?(?:tenho|tem|estao|ta) ?(?:hoje|ativos?|marcados?|pendentes?|ligados?)?)?|(?:eu )?tenho algum (?:lembrete|timer)|(?:me )?(?:mostra|le|fala|diz) (?:os )?meus (?:lembretes|timers))(?: agora)?$")] private static partial Regex ShowReminders();

    public static Quick? Match(string userText, DateTime now)
    {
        var text = Name().Replace(WakeWord.Normalize(userText), "");
        if (Hour().IsMatch(text)) return new Quick(now.Hour is 0 or 1 ? $"É {now:H'h'mm}." : $"São {now:H'h'mm}.");
        if (Today().IsMatch(text)) return new Quick($"Hoje é {now.ToString("dddd, d 'de' MMMM", PtBr)}.");

        // O modelo pequeno lia a hora da nota como se fosse um lembrete.
        if (ShowReminders().IsMatch(text)) return new Quick(null, "list_reminders", "{}") { Tell = true };

        if (ShowList().Match(text) is { Success: true } show)
            return new Quick(null, "manage_list", JsonSerializer.Serialize(new { action = "show", list = WithAccents(show.Groups["list"].Value, userText) }));

        var m = Timer().Match(text);
        if (!m.Success) m = Warn().Match(text);
        if (!m.Success || Seconds(m.Groups["t"].Value) is not { } seconds) return null;
        // "...para o arroz e outro de vinte": são dois pedidos. "Para 7 horas" pode ser a hora do relógio.
        if ($" {m.Groups["label"].Value} ".Contains(" e ") || HourOnly().IsMatch(text)) return null;
        return new Quick(null, "set_timer", JsonSerializer.Serialize(new { seconds, label = WithAccents(m.Groups["label"].Value, userText) }));
    }

    /// <summary>Devolve o trecho como a pessoa disse ("macarrão"), já que a comparação é feita sem acento.</summary>
    private static string WithAccents(string plain, string original)
    {
        var said = original.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', plain.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => said.LastOrDefault(s => WakeWord.Normalize(s) == w)?.Trim('.', ',', '!', '?') ?? w));
    }

    /// <summary>"dez minutos", "uma hora e meia", "2 horas e 15 minutos". Null se sobrar qualquer palavra que não entendeu.</summary>
    internal static int? Seconds(string text)
    {
        if (text == "meia hora") return 1800;
        var total = 0;
        var unit = 0;
        var number = new List<string>();
        foreach (var word in text.Split(' '))
        {
            var u = word switch { "hora" or "horas" or "h" => 3600, "minuto" or "minutos" or "min" => 60, "segundo" or "segundos" => 1, _ => 0 };
            if (u == 0)
            {
                if (word == "e" && number.Count == 0) continue;
                number.Add(word);
                continue;
            }
            if (Read(number) is not { } n || unit != 0 && u >= unit) return null;
            total += n * u;
            unit = u;
            number.Clear();
        }
        // "uma hora e meia"
        if (number is ["meia"] or ["meio"] && unit > 1) { total += unit / 2; number.Clear(); }
        return number.Count == 0 && total is > 0 and <= 86400 ? total : null;
    }

    private static int? Read(List<string> words)
    {
        var s = string.Join(' ', words);
        return int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is > 0 and < 10000 ? n : Numbers.TryGetValue(s, out var w) ? w : null;
    }
}

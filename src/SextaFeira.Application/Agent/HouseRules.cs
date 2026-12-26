using System.Text.Json;
using System.Text.RegularExpressions;
using SextaFeira.Application.Agent.Learning;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Application.Agent;

/// <summary>
/// O que a pessoa combinou com ela: orientações (como responder) e proibições (o que nunca fazer). A orientação vai para o
/// modelo; a proibição é conferida pelo código antes de cada ação, então nem um modelo enganado por um e-mail passa por cima.
/// </summary>
public static partial class HouseRules
{
    private const int MaxAlways = 8, MaxPerTopic = 3;

    /// <summary>O aviso a dizer se a ação está proibida, ou nulo se pode.</summary>
    public static string? Blocks(IReadOnlyList<Ban> bans, ITool tool, JsonElement args)
    {
        if (tool.Hidden && !tool.ForCapable) return null;
        var name = tool.Spec.Name;
        var ban = bans.FirstOrDefault(b => (b.Tools.Count == 0 || b.Tools.Any(p => name.StartsWith(p, StringComparison.Ordinal)))
            && (b.Target == null || Touches(args, b.Target) || name == "code_revert" && !HasPath(args))); // desfazer tudo também mexe na pasta proibida
        return ban == null ? null : $"Você me proibiu de {ban.Text}. Se mudou de ideia, é só me liberar.";
    }

    private static bool HasPath(JsonElement args) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty("path", out var p) && p.ToString().Length > 0;

    private static bool Touches(JsonElement value, string target) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().Any(p => Touches(p.Value, target)),
        JsonValueKind.Array => value.EnumerateArray().Any(v => Touches(v, target)),
        JsonValueKind.String => Path(value.GetString()!).Contains(Path(target), StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>"C:\Meus Documentos\a.txt" e "g1.globo.com/x" viram pedaços inteiros: "foto" não bloqueia "fotografia".</summary>
    private static string Path(string s) => "/" + string.Join('/', Intents.Fold(s).Split(['/', '\\', '.', ':', '?', '&', '=', '#', '"', '\''], StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).Where(p => p.Length > 0)) + "/";

    /// <summary>Entende o que deve ser proibido: uma pasta, um arquivo, um site ou um assunto inteiro. Nulo se não ficou claro.</summary>
    public static Ban? Read(string said, string? topic)
    {
        var folded = Intents.Fold(said);
        if (Target().Match(folded) is { Success: true } m)
        {
            var group = m.Groups["t"].Success ? m.Groups["t"] : m.Groups["site"];
            var target = said.Substring(group.Index, group.Length).Trim(' ', '.', '!', ',');
            var kind = m.Groups["kind"].Success ? m.Groups["kind"].Value : "";
            if (target.Length >= 2)
                return new Ban(NewId(), kind switch { "arquivo" => $"mexer no arquivo {target}", "pasta" or "diretorio" => $"mexer na pasta {target}", _ => $"abrir o site {target}" }, [], target);
        }
        return topic != null && Topics.Tools(topic) is { Count: > 0 } tools ? new Ban(NewId(), Topics.Doing(topic), tools, null) : null;
    }

    public static string NewId() => Guid.NewGuid().ToString("N")[..8];

    /// <summary>
    /// Põe as orientações que valem sempre no começo da conversa. Nas instruções fixas, cada orientação nova obrigava o
    /// modelo local a reler tudo: a resposta seguinte levava uns 20 s.
    /// </summary>
    public static IReadOnlyList<AgentMessage> Remind(IHouseRules? rules, IReadOnlyList<AgentMessage> history)
    {
        var lessons = rules?.Lessons.Where(l => l.Topic.Length == 0).TakeLast(MaxAlways).Select(l => "- " + l.Text).ToList() ?? [];
        if (lessons.Count == 0 || history.Count == 0 || history[0].Role != Roles.User) return history;
        return [history[0] with { Content = $"<nota>a pessoa já te pediu isto; siga sempre, sem comentar:\n{string.Join('\n', lessons)}</nota>\n{history[0].Content}" }, .. history.Skip(1)];
    }

    /// <summary>Orientações do assunto da ferramenta que acabou de rodar, para junto do resultado.</summary>
    public static string For(IHouseRules? rules, string tool)
    {
        var topic = Topics.Of(tool);
        var lessons = topic == null ? [] : rules?.Lessons.Where(l => l.Topic == topic).TakeLast(MaxPerTopic).Select(l => l.Text).ToList() ?? [];
        return lessons.Count == 0 ? "" : $"\nFale de todos os resultados do jeito que a pessoa pediu, que vale mais do que as outras instruções: {string.Join("; ", lessons)}.";
    }

    public static string Describe(IHouseRules rules)
    {
        var parts = new List<string>();
        if (rules.Bans.Count > 0) parts.Add($"Você me proibiu de {Join(rules.Bans.Select(b => b.Text).ToList())}.");
        if (rules.Lessons.Count > 0) parts.Add($"E me pediu: {string.Join("; ", rules.Lessons.TakeLast(5).Select(l => l.Text.TrimEnd('.', '!')))}.");
        return parts.Count == 0 ? "Você ainda não me passou nenhuma regra." : string.Join(' ', parts);
    }

    private static string Join(List<string> l) => l.Count < 2 ? string.Concat(l) : $"{string.Join(", ", l[..^1])} e de {l[^1]}";

    // Só acha o NOME do que foi proibido; quem percebe que é uma proibição é o classificador.
    [GeneratedRegex(@"\b(?<kind>pasta|diretorio|arquivo) (?:d[aeo]s? |chamad[ao] )?(?<t>[\w][\w .\-/\\]{1,60})|\b(?:site|pagina|endereco) (?:d[aeo] )?(?<t>[\w][\w.\-]{1,60})|\b(?<site>[\w-]+\.(?:com|net|org|gov|br|io|tv)(?:\.\w+)?)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Target();
}

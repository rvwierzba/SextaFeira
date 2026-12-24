using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Application.Agent;

/// <summary>
/// Conta o que veio do Gmail e dos outros serviços quando não há, no aparelho, um modelo que saiba ler. O Gemma do Google não
/// pode ver isso, e o modelo do celular é pequeno demais: quem conta é o código, na hora e sem inventar.
/// </summary>
public static partial class PrivateTalk
{
    private const int Listed = 5, ReadChars = 600;
    private static readonly CultureInfo Br = new("pt-BR");
    private static readonly string[] Order = ["Primeiro", "Segundo", "Terceiro", "Quarto", "Quinto"];

    public static string Tell(string tool, string output)
    {
        if (ExternalContent.IsError(output)) return "O serviço não respondeu direito. Tenta de novo daqui a pouco.";
        JsonElement json;
        try { json = JsonSerializer.Deserialize<JsonElement>(output); }
        catch (JsonException) { return Read(output); }
        if (List(json, "threads") is { } threads) return Mails(threads);
        if (List(json, "messages") is { Count: > 0 } messages) return Mail(messages[^1]);
        var events = List(json, "events") ?? (tool.StartsWith("agenda__", StringComparison.Ordinal) ? List(json, "items") : null);
        if (events != null) return Events(events);
        foreach (var name in new[] { "textContent", "fileContent", "content", "text", "body" }) if (Text(json, name) is { Length: > 0 } text) return Read(text);
        var items = json.ValueKind == JsonValueKind.Array ? json.EnumerateArray().ToList() : json.ValueKind == JsonValueKind.Object ? json.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Array).Select(p => p.Value.EnumerateArray().ToList()).FirstOrDefault() : null;
        if (items == null) return json.ValueKind == JsonValueKind.Object && Name(json) is { } one ? $"Achei: {one}." : "Feito.";
        var names = items.Select(Name).OfType<string>().ToList();
        return names.Count == 0 ? "Não achei nada." : $"Achei {(names.Count == 1 ? "um" : names.Count.ToString(Br))}. {string.Join(". ", names.Take(Listed))}.{(names.Count > Listed ? " E tem mais." : "")}";
    }

    private static string Mails(List<JsonElement> threads)
    {
        if (threads.Count == 0) return "Não achei nenhum e-mail.";
        var lines = threads.Take(Listed).Select((t, i) =>
        {
            var m = List(t, "messages") is { Count: > 0 } inside ? inside[^1] : t;
            var about = Text(m, "subject") is { Length: > 0 } s ? s : "sem assunto";
            return $"{(threads.Count == 1 ? "" : Order[i] + ", ")}{Who(m)}: {about.TrimEnd('.', ' ')}.";
        });
        return $"{(threads.Count == 1 ? "Achei um e-mail." : $"Achei {threads.Count} e-mails.")} {string.Join(' ', lines)} {(threads.Count == 1 ? "Quer que eu leia?" : "Quer que eu leia algum?")}";
    }

    private static string Mail(JsonElement m) =>
        $"{Who(m)} escreveu{(Text(m, "subject") is { Length: > 0 } s ? $", sobre {s.TrimEnd('.', ' ')}" : "")}. {Read(Text(m, "plaintextBody") ?? Text(m, "body") ?? Text(m, "snippet") ?? "")}".Trim();

    private static string Events(List<JsonElement> events)
    {
        if (events.Count == 0) return "Não tem nada marcado.";
        var lines = events.Take(Listed).Select(e => $"{When(e)}: {(Text(e, "summary") ?? Text(e, "title")) ?? "compromisso sem título"}.");
        return $"{(events.Count == 1 ? "Tem um compromisso." : $"Tem {events.Count} compromissos.")} {string.Join(' ', lines)}{(events.Count > Listed ? " E tem mais depois." : "")}";
    }

    private static string When(JsonElement e)
    {
        var start = e.TryGetProperty("start", out var s) ? s : e.TryGetProperty("startTime", out s) ? s : default;
        var text = start.ValueKind == JsonValueKind.String ? start.GetString() : Text(start, "dateTime") ?? Text(start, "date");
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at)) return "Sem horário";
        var local = at.ToOffset(TimeZoneInfo.Local.GetUtcOffset(at));
        var day = (local.Date - DateTime.Today).Days switch { 0 => "Hoje", 1 => "Amanhã", > 1 and < 7 => Br.TextInfo.ToTitleCase(local.ToString("dddd", Br)[..1]) + local.ToString("dddd", Br)[1..], _ => local.ToString("d 'de' MMMM", Br) };
        return text!.Length <= 10 ? $"{day}, o dia todo" : $"{day}, às {local.ToString("H:mm", Br)}";
    }

    /// <summary>O começo do texto, até o fim de uma frase, sem endereços da internet.</summary>
    private static string Read(string text)
    {
        text = Spaces().Replace(Links().Replace(text, " "), " ").Trim();
        if (text.Length == 0) return "Está vazio.";
        if (text.Length <= ReadChars) return text;
        var end = text.LastIndexOfAny(['.', '!', '?'], ReadChars);
        return $"{text[..(end > 200 ? end + 1 : ReadChars)]} O resto está no site.";
    }

    private static string Who(JsonElement m) => (Text(m, "sender") ?? Text(m, "from")) is { Length: > 0 } from ? Address().Replace(from, "").Trim(' ', '"') is { Length: > 0 } name ? name : from.Trim('<', '>', ' ') : "Alguém";
    private static string? Name(JsonElement e) => e.ValueKind == JsonValueKind.String ? e.GetString() : new[] { "title", "full_name", "name", "summary", "subject" }.Select(n => Text(e, n)).FirstOrDefault(t => t is { Length: > 0 });
    private static string? Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static List<JsonElement>? List(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().ToList() : null;

    [GeneratedRegex(@"<[^>]*>")] private static partial Regex Address();
    [GeneratedRegex(@"<?https?://\S+")] private static partial Regex Links();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    // ── "Lê o segundo" ───────────────────────────────────────

    [GeneratedRegex(@"^(?:entao |sim,? |pode,? |por favor,? )*(?:le|leia|ler|abre|abra|abrir)(?: pra mim| para mim)? (?:o |a |esse|este|ele)?\s?(?<n>primeir|segund|terceir|quart|quint|ultim)?[oa]?(?: e-?mails?)?(?: pra mim| para mim| por favor)*[.!]?$", RegexOptions.CultureInvariant)]
    private static partial Regex ReadOne();

    /// <summary>O id do e-mail que a pessoa apontou na última lista. Nulo se não apontou nenhum.</summary>
    public static string? Pointed(string said, IReadOnlyList<AgentMessage> before)
    {
        if (before.LastOrDefault(m => m.Role == Roles.Tool) is not { ToolName: "gmail__search_threads" } found || before.Skip(before.ToList().IndexOf(found)).Count(m => m.Role == Roles.User) > 1) return null;
        if (ReadOne().Match(Intents.Prepare(said).Text) is not { Success: true } m) return null;
        var ids = ThreadIds(ExternalContent.Unwrap(found.Content));
        var at = m.Groups["n"].Value switch { "segund" => 1, "terceir" => 2, "quart" => 3, "quint" => 4, "ultim" => ids.Count - 1, "primeir" => 0, _ => ids.Count == 1 ? 0 : -1 };
        return at >= 0 && at < ids.Count ? ids[at] : null;
    }

    private static List<string> ThreadIds(string output)
    {
        try { return List(JsonSerializer.Deserialize<JsonElement>(output), "threads")?.Select(t => Text(t, "id") ?? "").ToList() ?? []; }
        catch (JsonException) { return Ids().Matches(output).Select(m => m.Groups["id"].Value).ToList(); } // veio cortado
    }

    [GeneratedRegex(@"\{\s*""id""\s*:\s*""(?<id>[^""]+)""(?=[^{}]*""messages"")", RegexOptions.CultureInvariant)]
    private static partial Regex Ids();

    // ── O que pode ir para a nuvem ───────────────────────────

    /// <summary>A conversa sem nada do que foi lido nos serviços: nem os resultados, nem o que ela contou deles.</summary>
    public static IReadOnlyList<AgentMessage> Strip(IReadOnlyList<AgentMessage> history, Func<string?, bool> isPrivate)
    {
        var clean = new List<AgentMessage>();
        var hidden = false;
        var any = history.Any(m => m.Role == Roles.Tool && isPrivate(m.ToolName) || ExternalContent.IsIn(m.Note));
        if (!any) return history;
        for (var i = 0; i < history.Count; i++)
        {
            var m = history[i];
            if (m.Role == Roles.User)
            {
                hidden = false;
                clean.Add(m with { Note = ExternalContent.IsIn(m.Note) ? null : m.Note, Content = Summary().Replace(m.Content, "") });
                for (var k = i + 1; k < history.Count && history[k].Role != Roles.User; k++) hidden |= history[k].Role == Roles.Tool && isPrivate(history[k].ToolName);
                hidden |= ExternalContent.IsIn(m.Note);
                if (hidden && i < history.Count - 1) clean.Add(AgentMessage.Assistant("Já respondi."));
            }
            else if (!hidden) clean.Add(m);
        }
        return clean;
    }

    [GeneratedRegex(@"^<nota>antes disto.*?</nota>\n", RegexOptions.Singleline)] private static partial Regex Summary();
}

using System.Globalization;
using System.Text.RegularExpressions;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Infrastructure.Tools;

/// <summary>Timers, lembretes e listas. Tudo local, sem conta nem chave.</summary>
public static class PersonalTools
{
    private static readonly CultureInfo PtBr = new("pt-BR");

    public static IEnumerable<ITool> Create(ReminderStore reminders, ListStore lists, TimeProvider? clock = null)
    {
        clock ??= TimeProvider.System;

        yield return new FunctionTool("builtin", "set_timer",
            "Inicia um timer (contagem regressiva). Você avisa em voz alta quando acabar.",
            """{"type":"object","properties":{"seconds":{"type":"integer","description":"duração total em segundos (10 minutos = 600)"},"label":{"type":"string","description":"para que é, ex.: macarrão"}},"required":["seconds"]}""",
            (a, ctx, _) =>
            {
                if (a.Int("seconds") is not { } seconds || seconds is < 1 or > 86400) return Text("Erro: duração inválida. Use de 1 segundo a 24 horas.");
                var r = reminders.Add(a.Str("label") ?? "", clock.GetUtcNow().AddSeconds(seconds), true, ctx.DeviceId);
                return Text($"Timer de {Duration(seconds)} iniciado{(r.Text.Length > 0 ? $": {r.Text}" : "")}.");
            }) { AnswersDirectly = true };

        yield return new FunctionTool("builtin", "set_reminder",
            "Cria um lembrete para uma data e hora. Você avisa em voz alta na hora.",
            """{"type":"object","properties":{"text":{"type":"string","description":"o que lembrar"},"when":{"type":"string","description":"data e hora local no formato AAAA-MM-DDTHH:MM, calculada a partir da hora atual do contexto"}},"required":["text","when"]}""",
            (a, ctx, _) =>
            {
                if (!DateTime.TryParse(Regex.Replace(a.Required("when"), @"(\d{1,2})h(\d{2})$", "$1:$2"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var when))
                    return Text("Erro: data inválida. Use AAAA-MM-DDTHH:MM.");
                if (!MentionsHour(ctx.UserText)) return Text("Erro: a pessoa não disse a hora e você não pode inventar. Pergunte a que horas.");
                when = DateTime.SpecifyKind(when, DateTimeKind.Unspecified);
                var due = new DateTimeOffset(when, SystemPromptBuilder.BrasiliaTimeZone.GetUtcOffset(when));
                if (due <= clock.GetUtcNow()) return Text($"Erro: {when:dd/MM HH:mm} já passou. Agora são {Local(clock.GetUtcNow()):dd/MM/yyyy HH:mm}.");
                reminders.Add(a.Required("text"), due, false, ctx.DeviceId);
                return Text($"Combinado, eu te lembro {Day(when)} às {when.ToString(when.Minute == 0 ? "H'h'" : "H'h'mm", PtBr)}: {a.Required("text")}.");
            }) { AnswersDirectly = true };

        yield return new FunctionTool("builtin", "list_reminders", "Mostra os timers e lembretes pendentes.", FunctionTool.NoParams,
            (_, _, _) =>
            {
                var items = reminders.List();
                return Text(items.Count == 0 ? "Nenhum timer ou lembrete pendente."
                    : string.Join("\n", items.Select(r => $"- id {r.Id}: {(r.IsTimer ? "timer " : "")}{r.Text} — {Local(r.DueAt).ToString("ddd dd/MM HH:mm:ss", PtBr)}")));
            }) { Harmless = true };

        yield return new FunctionTool("builtin", "cancel_reminder", "Cancela um timer ou lembrete pelo id (veja list_reminders).",
            """{"type":"object","properties":{"id":{"type":"string"}},"required":["id"]}""",
            (a, _, _) => Text(reminders.Remove(a.Str("id") is { Length: > 0 } id ? id : reminders.List() is [var only] ? only.Id : "") ? "Cancelado." : "Erro: não sei qual cancelar. Pendentes: " + string.Join("; ", reminders.List().Select(r => $"id {r.Id} = {(r.IsTimer ? "timer " : "")}{r.Text} {Local(r.DueAt).ToString("dd/MM HH:mm", PtBr)}")))) { AnswersDirectly = true };

        yield return new FunctionTool("builtin", "manage_list",
            "Listas do usuário (compras, tarefas...): mostrar, adicionar, remover itens ou esvaziar.",
            """{"type":"object","properties":{"action":{"type":"string","enum":["show","add","remove","clear"]},"list":{"type":"string","description":"nome da lista, ex.: compras"},"items":{"type":"string","description":"itens separados por ponto e vírgula (add/remove)"}},"required":["action"]}""",
            (a, _, _) =>
            {
                var list = (a.Str("list") ?? "").Trim().ToLowerInvariant();
                var items = Regex.Split(a.Str("items") ?? "", @";|,(?!\d)").SelectMany(i => i.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToArray();
                var action = a.Required("action");
                if (list.Length == 0)
                {
                    if (action != "show") return Text("Erro: diga o nome da lista.");
                    var all = lists.All().Where(p => p.Value.Count > 0).ToList();
                    return Text(all.Count == 0 ? "Nenhuma lista ainda." : string.Join("\n", all.Select(p => $"{p.Key}: {string.Join(", ", p.Value)}")));
                }
                switch (action)
                {
                    case "add" when items.Length > 0: lists.Add(list, items); break;
                    case "remove" when items.Length > 0:
                        var removed = items.SelectMany(i => lists.Remove(list, i)).ToList();
                        if (removed.Count == 0) return Text($"Erro: não achei isso na lista {list}. Ela tem: {string.Join(", ", lists.Get(list))}.");
                        break;
                    case "clear": lists.Clear(list); return Text($"Esvaziei a lista de {list}.");
                    case "show": break;
                    default: return Text("Erro: informe os itens.");
                }
                var now = lists.Get(list);
                if (now.Count == 0) return Text($"A lista de {list} está vazia.");
                var done = action switch { "add" => $"Coloquei {Join(items)}. ", "remove" => "Tirei. ", _ => "" };
                return Text($"{done}Na lista de {list}: {Join(now)}.");
            },
            approval: a => a.Str("action") == "clear" ? $"esvaziar a lista de {a.Str("list")}" : null) { AnswersDirectly = true };
    }

    private static readonly Regex HourCue = new(
        @"\d|\b(uma|duas|tres|quatro|cinco|seis|sete|oito|nove|dez|onze|doze|treze|quatorze|catorze|quinze|dezesseis|dezessete|dezoito|dezenove|vinte|meio dia|meia noite|horas?|minutos?|manha|tarde|noite|cedo|madrugada|almoco)\b",
        RegexOptions.Compiled);

    /// <summary>Texto vazio = chamada sem fala por trás (testes, outras telas): não há o que conferir.</summary>
    internal static bool MentionsHour(string userText) => userText.Length == 0 || HourCue.IsMatch(WakeWord.Normalize(userText));

    private static string Duration(int seconds) => Join(new[] { (seconds / 3600, "hora"), (seconds / 60 % 60, "minuto"), (seconds % 60, "segundo") }
        .Where(p => p.Item1 > 0).Select(p => $"{p.Item1} {p.Item2}{(p.Item1 > 1 ? "s" : "")}").ToList());

    private static string Day(DateTime when) => when.ToString("dddd, d 'de' MMMM,", PtBr);

    private static string Join(IReadOnlyList<string> items) =>
        items.Count < 2 ? string.Concat(items) : $"{string.Join(", ", items.Take(items.Count - 1))} e {items[^1]}";

    private static DateTimeOffset Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, SystemPromptBuilder.BrasiliaTimeZone);
    private static Task<string> Text(string s) => Task.FromResult(s);
}

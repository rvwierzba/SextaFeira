using System.Globalization;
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
                return Text($"Timer de {seconds} segundos iniciado; termina às {Local(r.DueAt):HH:mm:ss}.");
            });

        yield return new FunctionTool("builtin", "set_reminder",
            "Cria um lembrete para uma data e hora. Você avisa em voz alta na hora.",
            """{"type":"object","properties":{"text":{"type":"string","description":"o que lembrar"},"when":{"type":"string","description":"data e hora local no formato AAAA-MM-DDTHH:MM, calculada a partir da hora atual do contexto"}},"required":["text","when"]}""",
            (a, ctx, _) =>
            {
                if (!DateTime.TryParse(a.Required("when"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var when))
                    return Text("Erro: data inválida. Use AAAA-MM-DDTHH:MM.");
                when = DateTime.SpecifyKind(when, DateTimeKind.Unspecified);
                var due = new DateTimeOffset(when, SystemPromptBuilder.BrasiliaTimeZone.GetUtcOffset(when));
                if (due <= clock.GetUtcNow()) return Text($"Erro: {when:dd/MM HH:mm} já passou. Agora são {Local(clock.GetUtcNow()):dd/MM/yyyy HH:mm}.");
                reminders.Add(a.Required("text"), due, false, ctx.DeviceId);
                return Text($"Lembrete criado para {when.ToString("dddd, d 'de' MMMM, HH:mm", PtBr)}.");
            });

        yield return new FunctionTool("builtin", "list_reminders", "Mostra os timers e lembretes pendentes.", FunctionTool.NoParams,
            (_, _, _) =>
            {
                var items = reminders.List();
                return Text(items.Count == 0 ? "Nenhum timer ou lembrete pendente."
                    : string.Join("\n", items.Select(r => $"- id {r.Id}: {(r.IsTimer ? "timer " : "")}{r.Text} — {Local(r.DueAt).ToString("ddd dd/MM HH:mm:ss", PtBr)}")));
            });

        yield return new FunctionTool("builtin", "cancel_reminder", "Cancela um timer ou lembrete pelo id (veja list_reminders).",
            """{"type":"object","properties":{"id":{"type":"string"}},"required":["id"]}""",
            (a, _, _) => Text(reminders.Remove(a.Required("id")) ? "Cancelado." : "Erro: não existe lembrete com esse id. Use list_reminders."));

        yield return new FunctionTool("builtin", "manage_list",
            "Listas do usuário (compras, tarefas...): mostrar, adicionar, remover itens ou esvaziar.",
            """{"type":"object","properties":{"action":{"type":"string","enum":["show","add","remove","clear"]},"list":{"type":"string","description":"nome da lista, ex.: compras"},"items":{"type":"string","description":"itens separados por ponto e vírgula (add/remove)"}},"required":["action"]}""",
            (a, _, _) =>
            {
                var list = (a.Str("list") ?? "").Trim().ToLowerInvariant();
                var items = (a.Str("items") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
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
                    case "clear": lists.Clear(list); return Text($"Lista {list} esvaziada.");
                    case "show": break;
                    default: return Text("Erro: informe os itens.");
                }
                var now = lists.Get(list);
                return Text(now.Count == 0 ? $"A lista {list} está vazia." : $"Lista {list}: {string.Join(", ", now)}.");
            },
            approval: a => a.Str("action") == "clear" ? $"esvaziar a lista {a.Str("list")}" : null);
    }

    private static DateTimeOffset Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, SystemPromptBuilder.BrasiliaTimeZone);
    private static Task<string> Text(string s) => Task.FromResult(s);
}

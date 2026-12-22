using System.Text.Json;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Infrastructure.Tools;

/// <summary>Ações que só o código chama, a partir do que a pessoa disse: o modelo não as vê nem consegue usá-las.</summary>
public static class HouseRulesTools
{
    public static IEnumerable<ITool> Create(IHouseRules rules, BackgroundTaskStore tasks)
    {
        // Proibir e liberar passam pelo "sim": a pessoa ouve o que foi entendido antes de valer.
        yield return new FunctionTool("builtin", "forbid", "Proíbe uma ação.", FunctionTool.NoParams, (a, _, _) =>
        {
            var ban = a.Deserialize<Ban>()!;
            rules.Add(ban);
            return Task.FromResult($"Combinado: não vou mais {ban.Text}.");
        }, a => $"me proibir de {a.Str("Text")}") { Hidden = true, AnswersDirectly = true };

        yield return new FunctionTool("builtin", "allow", "Desfaz uma proibição.", FunctionTool.NoParams, (a, _, _) =>
            Task.FromResult(rules.Remove(a.Required("id")) ? $"Liberado: posso voltar a {a.Str("text")}." : "Erro: essa proibição não existe mais."),
            a => $"voltar a poder {a.Str("text")}") { Hidden = true, AnswersDirectly = true };

        yield return new FunctionTool("builtin", "background_search", "Pesquisa em segundo plano.", FunctionTool.NoParams, (a, ctx, _) =>
            Task.FromResult(tasks.Add(a.Required("query"), ctx.DeviceId)
                ? "Deixa comigo. Vou pesquisando e te aviso quando tiver a resposta."
                : $"Já estou com {BackgroundTaskStore.Max} pesquisas na fila. Espera eu terminar uma?")) { Hidden = true, AnswersDirectly = true };
    }
}

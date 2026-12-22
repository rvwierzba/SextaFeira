using SextaFeira.Domain.Agent;

namespace SextaFeira.Application.Agent;

/// <summary>
/// Escolhe quais ferramentas oferecer em cada turno. Menos ferramentas = respostas mais certeiras em modelos
/// pequenos e menos tokens nas cotas gratuitas. Também é um controle de segurança: as ferramentas que alteram o
/// código só existem quando O USUÁRIO fala do código, nunca porque uma página da web mandou.
/// </summary>
public static class ToolSelector
{
    private const int MaxExternalTools = 24;

    // Comparados por início de palavra, sem acento.
    private static readonly string[] CodeStems =
        ["codigo", "programa", "autoprogram", "compil", "commit", "refator", "bug", "repositorio", "backend", "frontend", "hud", "reinici", "implement"];

    public static IReadOnlyList<ITool> Select(IReadOnlyList<ITool> all, IReadOnlyList<AgentMessage> history, string topicWord = "")
    {
        var recentUser = history.Where(m => m.Role == Roles.User).TakeLast(3).Select(m => m.Content);
        var words = WakeWord.Normalize(string.Join(' ', recentUser.Append(topicWord))).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var wantsCode = words.Any(w => CodeStems.Any(s => w.StartsWith(s, StringComparison.Ordinal)));

        // Um "tudo bem?" não precisa carregar as instruções do Gmail: no modelo local, isso custa minutos.
        var inUse = history.TakeLast(8).SelectMany(m => m.ToolCalls ?? []).Select(c => c.Name).ToHashSet();
        var activeSources = all.Where(t => inUse.Contains(t.Spec.Name)).Select(t => t.Source).ToHashSet();
        bool OnTopic(ITool t) => t.Topics.Count == 0 || activeSources.Contains(t.Source)
            || words.Any(w => t.Topics.Any(s => w.StartsWith(s, StringComparison.Ordinal)));

        var external = all.Where(t => t.Source.StartsWith("mcp:") && OnTopic(t)).ToList();
        if (external.Count > MaxExternalTools)
        {
            var keys = words.Where(w => w.Length > 3).Select(w => w[..Math.Min(w.Length, 5)]).ToHashSet();
            external = external
                .OrderByDescending(t => WakeWord.Normalize($"{t.Spec.Name.Replace('_', ' ')} {t.Spec.Description}")
                    .Split(' ').Count(w => w.Length > 3 && keys.Contains(w[..Math.Min(w.Length, 5)])))
                .Take(MaxExternalTools).ToList();
        }

        return all.Where(t => !t.Hidden).Where(t => t.Source.StartsWith("mcp:") ? external.Contains(t) : t.Source switch
        {
            "programmer" => wantsCode,
            // Com um programador de verdade à disposição, o modelo local não tenta programar sozinho.
            "code" => wantsCode && all.All(o => o.Source != "programmer"),
            _ => OnTopic(t),
        }).ToList();
    }
}

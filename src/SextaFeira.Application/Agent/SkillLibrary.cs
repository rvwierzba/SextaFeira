using System.Text;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Application.Agent;

/// <summary>
/// Guias curtos de como fazer cada tarefa (pasta Skills). O texto fica na parte fixa do prompt, que o modelo local lê uma
/// vez só; a cada fala entra apenas a dica do assunto dela. Cabeçalho opcional de cada arquivo:
/// exige (só vale se houver ferramenta com esse início), quando (inícios de palavra) e dica.
/// </summary>
public static class SkillLibrary
{
    private sealed record Skill(string? Needs, string[] When, string? Hint, string Text)
    {
        public bool Fits(IReadOnlyList<ITool> tools) => Needs == null || tools.Any(t => t.Spec.Name.StartsWith(Needs, StringComparison.Ordinal));
    }

    private static readonly Lazy<IReadOnlyList<Skill>> Skills = new(() =>
        typeof(SkillLibrary).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("skill.")).Order(StringComparer.Ordinal).Select(Read).ToList());

    public static string For(IReadOnlyList<ITool> tools) => string.Join('\n', Skills.Value.Where(s => s.Fits(tools)).Select(s => "- " + s.Text));

    /// <summary>As dicas dos assuntos da fala, ou null. Lembrar na hora evita que um modelo pequeno invente a resposta.</summary>
    public static string? Hint(string userText, IReadOnlyList<ITool> tools)
    {
        var words = WakeWord.Normalize(userText).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hints = Skills.Value.Where(s => s.Hint != null && s.Fits(tools)
            && words.Any(w => s.When.Any(stem => w.StartsWith(stem, StringComparison.Ordinal)))).Select(s => s.Hint).Take(2).ToList();
        return hints.Count == 0 ? null : string.Join("; ", hints);
    }

    private static Skill Read(string name)
    {
        using var reader = new StreamReader(typeof(SkillLibrary).Assembly.GetManifestResourceStream(name)!, Encoding.UTF8);
        var text = reader.ReadToEnd().ReplaceLineEndings("\n").Trim();
        string? Take(string key)
        {
            if (!text.StartsWith(key + ": ", StringComparison.Ordinal)) return null;
            var parts = text.Split('\n', 2);
            text = parts[1];
            return parts[0][(key.Length + 2)..].Trim();
        }
        var needs = Take("exige");
        var when = Take("quando")?.Split(',', StringSplitOptions.TrimEntries) ?? [];
        return new Skill(needs, when, Take("dica"), text.Trim());
    }
}

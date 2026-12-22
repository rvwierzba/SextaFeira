using System.Text.RegularExpressions;

namespace SextaFeira.Companion;

public sealed record Skill(string Name, string About, string Folder);

/// <summary>
/// As skills que a pessoa já instalou para o Claude ou o Gemini. O programador recebe uma cópia: pode ler, e o que mexer ali não
/// volta para a original.
/// </summary>
public sealed partial class SkillShelf(IReadOnlyList<string>? roots = null)
{
    private const long MaxBytes = 5_000_000;
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private readonly IReadOnlyList<string> _roots = roots ?? [Path.Combine(Home, ".claude", "skills"), Path.Combine(Home, ".gemini", "skills"), Path.Combine(Home, ".agents", "skills")];

    [GeneratedRegex(@"^(?<k>name|description):[ \t]*(?<v>.+)$", RegexOptions.Multiline)] private static partial Regex Field();

    public IReadOnlyList<Skill> All()
    {
        var found = new List<Skill>();
        foreach (var folder in _roots.Where(Directory.Exists).SelectMany(Directory.EnumerateDirectories))
        {
            var file = Path.Combine(folder, "SKILL.md");
            if (!File.Exists(file)) continue;
            var head = File.ReadAllText(file);
            var fields = Field().Matches(head[..Math.Min(head.Length, 4000)]).DistinctBy(m => m.Groups["k"].Value).ToDictionary(m => m.Groups["k"].Value, m => m.Groups["v"].Value.Trim().Trim('"', '\''));
            var name = Path.GetFileName(folder);
            if (found.All(s => s.Name != name)) found.Add(new(name, fields.GetValueOrDefault("description", ""), folder));
        }
        return found;
    }

    public string Describe()
    {
        var all = All();
        if (all.Count == 0) return "Não achei nenhuma skill instalada neste computador.";
        var names = all.Select(s => s.Name.Replace('-', ' ')).ToList();
        return $"Você tem {(names.Count == 1 ? "uma skill" : $"{names.Count} skills")}: {(names.Count == 1 ? names[0] : $"{string.Join(", ", names.SkipLast(1))} e {names[^1]}")}. Eu passo elas para quem for programar ou escrever para mim.";
    }

    /// <summary>Copia as skills para uma pasta de rascunho e devolve o trecho do pedido que manda usá-las. Vazio se não há nenhuma.</summary>
    public string Lend(string folder)
    {
        var all = All();
        if (all.Count == 0) return "";
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        long total = 0;
        foreach (var skill in all)
            foreach (var file in new DirectoryInfo(skill.Folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                if ((total += file.Length) > MaxBytes) break;
                var target = Path.Combine(folder, skill.Name, Path.GetRelativePath(skill.Folder, file.FullName));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                file.CopyTo(target);
            }
        return $"""


            A pessoa instalou estas skills (boas práticas dela). Leia o SKILL.md das que combinam com o pedido e siga, desde que não contrariem as regras acima:
            {string.Join('\n', all.Select(s => $"- {Path.Combine(folder, s.Name, "SKILL.md").Replace('\\', '/')}: {(s.About.Length > 250 ? s.About[..250] : s.About)}"))}
            """;
    }
}

using SextaFeira.Domain.Agent;

namespace SextaFeira.Companion;

/// <param name="Passed">Nulo quando a mudança não tem o que testar (só documentação, por exemplo).</param>
public sealed record CheckResult(bool? Passed, string Errors);

public interface IChecks { Task<CheckResult> RunAsync(IReadOnlyList<ChangedFile> files, CancellationToken ct); }

/// <summary>Compila e testa o que mudou: a solução .NET e cada pasta com um package.json que tenha "build".</summary>
public sealed class ProjectChecks(string root, string stateFolder) : IChecks
{
    private const int MaxErrors = 6000;

    public async Task<CheckResult> RunAsync(IReadOnlyList<ChangedFile> files, CancellationToken ct)
    {
        var code = files.Where(f => !f.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)).Select(f => f.Path).ToList();
        var webs = code.Select(PackageFolder).OfType<string>().Distinct().ToList();
        var runs = new List<Task<ShellResult>>();
        if (code.Any(f => PackageFolder(f) == null) && Directory.EnumerateFiles(root, "*.sln*").FirstOrDefault() is { } solution)
            // Pasta de compilação à parte: não briga com o que estiver aberto no editor nem com o próprio ajudante.
            runs.Add(Shell.RunAsync("dotnet", ["test", solution, "-c", "Release", "--nologo", "-v", "q", "--artifacts-path", Path.Combine(stateFolder, "build")], root, ct,
                TimeSpan.FromMinutes(10), env: new Dictionary<string, string?> { ["MSBUILDDISABLENODEREUSE"] = "1", ["DOTNET_CLI_UI_LANGUAGE"] = "en" }));
        if (Shell.Find("npm") is { } npm)
            foreach (var web in webs.Where(w => Directory.Exists(Path.Combine(w, "node_modules"))))
                runs.Add(Shell.RunAsync(npm, ["run", "build"], web, ct, TimeSpan.FromMinutes(5)));
        if (runs.Count == 0) return new(null, "");
        var failed = (await Task.WhenAll(runs)).Where(r => !r.Ok).Select(r => Relevant(r.All)).ToList();
        return new(failed.Count == 0, string.Join("\n\n", failed));
    }

    private string? PackageFolder(string file)
    {
        for (var dir = Path.GetDirectoryName(Path.Combine(root, file)); dir != null && dir.Length >= root.Length; dir = Path.GetDirectoryName(dir))
            if (File.Exists(Path.Combine(dir, "package.json"))) return dir;
        return null;
    }

    /// <summary>Só o que ajuda a corrigir: erros de compilação e testes que falharam, sem repetir.</summary>
    internal static string Relevant(string output)
    {
        var lines = output.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0 && !l.Contains(": warning ")).Distinct().ToList();
        var text = string.Join('\n', lines);
        return text.Length <= MaxErrors ? text : text[..(MaxErrors / 2)] + "\n…\n" + text[^(MaxErrors / 2)..];
    }
}

using SextaFeira.Domain.Agent;

namespace SextaFeira.Companion;

/// <summary>
/// O repositório da pessoa, sem cópia. Antes de cada trabalho guarda uma foto de tudo (inclusive do que ela ainda não
/// salvou), para saber o que o programador mudou e desfazer só isso.
/// </summary>
public sealed class Workspace(string root)
{
    public string Root { get; } = Path.GetFullPath(root);

    public async Task<string> SnapshotAsync(CancellationToken ct = default)
    {
        // Índice à parte: o "git add" da pessoa continua como estava.
        var index = Path.Combine(Path.GetTempPath(), $"sexta-{Guid.NewGuid():N}.index");
        try
        {
            var own = Path.Combine(await GitDirAsync(ct), "index");
            if (File.Exists(own)) File.Copy(own, index);
            var env = new Dictionary<string, string?> { ["GIT_INDEX_FILE"] = index };
            await GitAsync(["add", "-A"], ct, env);
            return (await GitAsync(["write-tree"], ct, env)).Trim();
        }
        finally { File.Delete(index); }
    }

    public async Task<IReadOnlyList<ChangedFile>> ChangesAsync(string before, string after, CancellationToken ct = default)
    {
        var kinds = (await GitAsync(["diff", "--no-renames", "--name-status", "-z", before, after], ct)).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Chunk(2).Where(p => p.Length == 2).ToDictionary(p => p[1], p => p[0]);
        return (await GitAsync(["diff", "--no-renames", "--numstat", "-z", before, after], ct)).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('\t', 3)).Where(p => p.Length == 3)
            .Select(p => new ChangedFile(p[2], kinds.GetValueOrDefault(p[2]) switch { "A" => "novo", "D" => "apagado", _ => "mudou" },
                int.TryParse(p[0], out var a) ? a : 0, int.TryParse(p[1], out var r) ? r : 0)).ToList();
    }

    public Task<string> DiffAsync(string before, string after, CancellationToken ct = default) => GitAsync(["diff", "--no-renames", "--no-color", "--no-ext-diff", before, after], ct);

    /// <summary>Volta estes arquivos ao que eram. Devolve os que a pessoa mudou depois: neles não mexe.</summary>
    public async Task<IReadOnlyList<string>> RestoreAsync(string before, string after, IEnumerable<ChangedFile> files, CancellationToken ct = default)
    {
        var touched = (await ChangesAsync(after, await SnapshotAsync(ct), ct)).Select(f => f.Path).ToHashSet();
        var (kept, restore) = (new List<string>(), new List<string>());
        foreach (var file in files)
        {
            if (touched.Contains(file.Path)) kept.Add(file.Path);
            else if (file.Kind == "novo") File.Delete(Path.Combine(Root, file.Path));
            else restore.Add(file.Path);
        }
        foreach (var some in restore.Chunk(50)) await GitAsync(["restore", $"--source={before}", "--worktree", "--", .. some], ct);
        // No Windows, o fim de linha regravado faz o git achar que o arquivo mudou. Reconhece só os idênticos ao que já estava no índice.
        var original = Blobs(await GitAsync(["ls-tree", "-r", "-z", before], ct), 2);
        var staged = Blobs(await GitAsync(["ls-files", "-s", "-z"], ct), 1);
        foreach (var same in restore.Where(f => original.GetValueOrDefault(f) is { } blob && staged.GetValueOrDefault(f) == blob).Chunk(50)) await GitAsync(["add", "--", .. same], ct);
        return kept;
    }

    private static Dictionary<string, string> Blobs(string listing, int column) => listing.Split('\0', StringSplitOptions.RemoveEmptyEntries)
        .Select(l => l.Split('\t', 2)).Where(p => p.Length == 2).GroupBy(p => p[1]).ToDictionary(g => g.Key, g => g.First()[0].Split(' ')[column]);

    /// <summary>Grava só estes arquivos e envia. O que mais a pessoa estiver mexendo fica de fora.</summary>
    public async Task<CompanionReply> SaveAsync(IReadOnlyList<ChangedFile> files, string message, CancellationToken ct = default)
    {
        string[] paths = [.. files.Select(f => f.Path)];
        await GitAsync(["add", "-A", "--", .. paths], ct);
        var commit = await TryGitAsync(["commit", "-F", "-", "--", .. paths], ct, input: message);
        if (!commit.Ok) return new(false, "O Git não aceitou gravar a mudança.");
        return await PushAsync(ct);
    }

    public const string NotPushed = "Salvei no seu computador, mas o GitHub não aceitou o envio. Pode ser a internet, o login ou mudanças novas por lá.";

    public async Task<CompanionReply> PushAsync(CancellationToken ct = default)
    {
        var push = await TryGitAsync(["push"], ct, new Dictionary<string, string?> { ["GIT_TERMINAL_PROMPT"] = "0", ["GCM_INTERACTIVE"] = "never" }, timeout: TimeSpan.FromMinutes(2));
        return new(true, push.Ok ? "Pronto, salvei e enviei para o GitHub." : NotPushed);
    }

    /// <summary>"dono/projeto" no GitHub, ou nulo.</summary>
    public async Task<string?> RepositoryAsync(CancellationToken ct = default) =>
        await TryGitAsync(["remote", "get-url", "origin"], ct) is { Ok: true } r && System.Text.RegularExpressions.Regex.Match(r.Output.Trim(), @"github\.com[/:](?<r>[\w.-]+/[\w.-]+?)(?:\.git)?/?$") is { Success: true } m ? m.Groups["r"].Value : null;

    // O git executa o que estiver em .git/hooks e em alguns ajustes de .git/config: um programador não pode plantar nada ali.
    public async Task<IReadOnlyDictionary<string, byte[]>> GitInternalsAsync(CancellationToken ct = default)
    {
        var dir = await GitDirAsync(ct);
        var hooks = Path.Combine(dir, "hooks");
        return (Directory.Exists(hooks) ? Directory.GetFiles(hooks, "*", SearchOption.AllDirectories) : [])
            .Append(Path.Combine(dir, "config")).Where(File.Exists).ToDictionary(f => f, File.ReadAllBytes);
    }

    /// <summary>Verdadeiro se alguém mexeu; nesse caso, já voltou ao que era.</summary>
    /// <remarks>Não chama o git antes de consertar: o ajuste plantado já seria usado.</remarks>
    public static bool RepairGitInternals(IReadOnlyDictionary<string, byte[]> before)
    {
        var hooks = Path.Combine(Path.GetDirectoryName(before.Keys.First(f => Path.GetFileName(f) == "config"))!, "hooks");
        var planted = (Directory.Exists(hooks) ? Directory.GetFiles(hooks, "*", SearchOption.AllDirectories) : []).Except(before.Keys).ToList();
        var changed = before.Where(b => !File.Exists(b.Key) || !File.ReadAllBytes(b.Key).AsSpan().SequenceEqual(b.Value)).ToList();
        foreach (var file in planted) File.Delete(file);
        foreach (var (file, content) in changed) { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllBytes(file, content); }
        return planted.Count + changed.Count > 0;
    }

    private async Task<string> GitDirAsync(CancellationToken ct) => Path.GetFullPath((await GitAsync(["rev-parse", "--git-dir"], ct)).Trim(), Root);

    private async Task<string> GitAsync(string[] args, CancellationToken ct, IReadOnlyDictionary<string, string?>? env = null)
    {
        var r = await TryGitAsync(args, ct, env);
        return r.Ok ? r.Output : throw new InvalidOperationException($"git {args[0]}: {r.Error.Trim()}");
    }

    private Task<ShellResult> TryGitAsync(string[] args, CancellationToken ct, IReadOnlyDictionary<string, string?>? env = null, string? input = null, TimeSpan? timeout = null) =>
        Shell.RunAsync("git", ["-c", "core.quotepath=false", "-c", "core.safecrlf=false", .. args], Root, ct, timeout, input, env: env);
}

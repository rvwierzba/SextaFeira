using System.Text.Json;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Companion;

/// <param name="Text">A resposta final, para falar.</param>
/// <param name="Session">Para continuar a mesma conversa ao corrigir um teste que falhou.</param>
public sealed record Work(bool Ok, string Text, string? Session);

/// <summary>Um programador de IA de linha de comando. Todos recebem o mesmo limite: ler e editar o projeto, sem rodar comandos nem ver senhas.</summary>
public interface IProgrammerCli
{
    string Id { get; }
    string Name { get; }
    Task<Programmer> CheckAsync(CancellationToken ct);
    /// <summary>Abre o login do próprio serviço no navegador. A senha nunca passa por aqui.</summary>
    Task LoginAsync(CancellationToken ct);
    /// <param name="editing">Chamado quando passa a mudar arquivos.</param>
    Task<Work> WorkAsync(Workspace workspace, string prompt, string? session, Action editing, CancellationToken ct);
    /// <summary>Pesquisa na internet e responde com um texto, ou gera uma imagem. Trabalha numa pasta de rascunho e não vê o resto do computador.</summary>
    Task<Work> WriteAsync(string folder, string prompt, CancellationToken ct) => throw new NotSupportedException();
}

public abstract class ProgrammerCli : IProgrammerCli
{
    protected static readonly TimeSpan Limit = TimeSpan.FromMinutes(20);
    /// <summary>Nem ler: guardam senhas, chaves e conversas.</summary>
    protected static readonly string[] Secret = [".env", ".env.local", "data", ".git"];

    public abstract string Id { get; }
    public abstract string Name { get; }
    protected abstract string InstallUrl { get; }
    protected abstract string? Locate();
    protected abstract string[] LoginArgs { get; }
    protected abstract string[] StatusArgs { get; }
    public abstract Task<Work> WorkAsync(Workspace workspace, string prompt, string? session, Action editing, CancellationToken ct);
    public abstract Task<Work> WriteAsync(string folder, string prompt, CancellationToken ct);

    protected string Exe => Locate() ?? throw new InvalidOperationException($"O {Name} não está instalado.");

    public async Task<Programmer> CheckAsync(CancellationToken ct)
    {
        if (Locate() is not { } exe) return new(Id, Name, Programmer.Install, InstallUrl);
        var status = await Shell.RunAsync(exe, StatusArgs, Path.GetTempPath(), ct, TimeSpan.FromSeconds(30), env: CleanEnvironment());
        return status.Ok ? new(Id, Name, Programmer.Ready, "") : new(Id, Name, Programmer.SignIn, "Falta entrar na sua conta.");
    }

    public Task LoginAsync(CancellationToken ct) => Shell.RunAsync(Exe, LoginArgs, Path.GetTempPath(), ct, TimeSpan.FromMinutes(5), env: CleanEnvironment());

    /// <summary>
    /// Usa o plano em que a pessoa entrou. Uma chave de API esquecida no ambiente seria cobrada à parte, sem aviso.
    /// </summary>
    protected static Dictionary<string, string?> CleanEnvironment() =>
        Environment.GetEnvironmentVariables().Keys.Cast<string>()
            .Where(k => k != "CLAUDE_CONFIG_DIR" && (k.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) || k.StartsWith("ANTHROPIC", StringComparison.OrdinalIgnoreCase)
                || k is "GEMINI_API_KEY" or "GOOGLE_API_KEY"))
            .ToDictionary(k => k, _ => (string?)null);

    protected static JsonElement? Parse(string line)
    {
        try { using var doc = JsonDocument.Parse(line); return doc.RootElement.Clone(); }
        catch (JsonException) { return null; }
    }

    protected static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
}

/// <param name="shared">Pasta com a cópia das skills da pessoa, que ele pode ler além do projeto.</param>
public sealed class ClaudeCli(string? shared = null) : ProgrammerCli
{
    public override string Id => "claude";
    public override string Name => "Claude";
    protected override string InstallUrl => "https://code.claude.com/docs/en/setup";
    protected override string[] LoginArgs => ["auth", "login"];
    protected override string[] StatusArgs => ["auth", "status"];

    protected override string? Locate()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var exe = OperatingSystem.IsWindows() ? "claude.exe" : "claude";
        if (Shell.Find("claude") is { } onPath) return onPath;
        if (Path.Combine(home, ".local", "bin", exe) is var native && File.Exists(native)) return native;
        // O aplicativo de desktop traz o mesmo programa, numa pasta que muda a cada versão.
        string[] roots = OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data"),
               Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude-code")]
            : OperatingSystem.IsMacOS() ? [Path.Combine(home, "Library", "Application Support", "Claude", "claude-code")] : [];
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true };
        return roots.Where(Directory.Exists).SelectMany(r => Directory.EnumerateFiles(r, exe, options)).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    internal static string Settings()
    {
        var secret = Secret.SelectMany(s => new[] { $"Read(./{s})", $"Read(./{s}/**)", $"Edit(./{s})", $"Edit(./{s}/**)" });
        var guards = ProjectGuards.Untouchable.Select(g => $"Edit(**/{g})").Append($"Edit(./{ProjectGuards.CompanionFolder}/**)");
        return JsonSerializer.Serialize(new { permissions = new { deny = secret.Concat(guards) } });
    }

    public override Task<Work> WorkAsync(Workspace workspace, string prompt, string? session, Action editing, CancellationToken ct) =>
        AskAsync(workspace.Root, ["--permission-mode", "acceptEdits", "--tools", "Read,Edit,Write,Glob,Grep", "--settings", Settings(),
            .. shared != null && Directory.Exists(shared) ? ["--add-dir", shared] : Array.Empty<string>(), .. session == null ? Array.Empty<string>() : ["--resume", session]], prompt, session, editing, ct);

    // Só leitura e internet. Fora da pasta de rascunho, a leitura pediria permissão, e aqui não há quem dê.
    public override Task<Work> WriteAsync(string folder, string prompt, CancellationToken ct) =>
        AskAsync(folder, ["--tools", "WebSearch,WebFetch,Read", "--allowedTools", "WebSearch,WebFetch"], prompt, null, () => { }, ct);

    private async Task<Work> AskAsync(string folder, string[] options, string prompt, string? session, Action editing, CancellationToken ct)
    {
        var (work, id) = ((Work?)null, session);
        var run = await Shell.RunAsync(Exe, ["-p", "--output-format", "stream-json", "--verbose", "--permission-prompts", "none", "--setting-sources", "project", "--strict-mcp-config", .. options],
            folder, ct, Limit, prompt, line =>
            {
                if (Parse(line) is not { } e) return;
                if (Text(e, "session_id") is { Length: > 0 } s) id = s;
                switch (Text(e, "type"))
                {
                    case "assistant" when e.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var parts) && parts.ValueKind == JsonValueKind.Array:
                        if (parts.EnumerateArray().Any(p => Text(p, "name") is "Edit" or "Write")) editing();
                        break;
                    case "result":
                        work = new(!(e.TryGetProperty("is_error", out var bad) && bad.ValueKind == JsonValueKind.True) && Text(e, "subtype") == "success", Text(e, "result"), id);
                        break;
                }
            }, CleanEnvironment());
        return work ?? new(false, run.Error.Trim(), id);
    }
}

public sealed class AntigravityCli(string stateFolder, string? shared = null) : ProgrammerCli
{
    public override string Id => "antigravity";
    public override string Name => "Antigravity";
    protected override string InstallUrl => "https://antigravity.google/docs/getting-started";
    protected override string[] LoginArgs => ["login"];
    protected override string[] StatusArgs => ["login", "--status"];

    protected override string? Locate()
    {
        var exe = OperatingSystem.IsWindows() ? "agy.exe" : "agy";
        string[] usual = [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin", exe),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", exe)];
        return Shell.Find("agy") ?? usual.FirstOrDefault(File.Exists);
    }

    internal static string Settings(string root)
    {
        var at = root.Replace('\\', '/').TrimEnd('/');
        var secret = Secret.SelectMany(s => new[] { $"read_file({at}/{s})", $"read_file({at}/{s}/**)", $"write_file({at}/{s})", $"write_file({at}/{s}/**)" });
        var guards = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => ProjectGuards.Untouchable.Contains(Path.GetFileName(f))).Select(f => $"write_file({f.Replace('\\', '/')})")
            .Append($"write_file({at}/{ProjectGuards.CompanionFolder}/**)");
        return JsonSerializer.Serialize(new { agentMode = "accept-edits", allowNonWorkspaceAccess = false, permissions = new { deny = secret.Concat(guards).Append("command(*)") } });
    }

    public override async Task<Work> WorkAsync(Workspace workspace, string prompt, string? session, Action editing, CancellationToken ct)
    {
        var settings = Path.Combine(stateFolder, "antigravity.json");
        await File.WriteAllTextAsync(settings, Settings(workspace.Root), ct);
        var work = await OnceAsync(workspace.Root, settings, prompt, session, editing, ct);
        // Ao pedir algo proibido, ele encerra calado no meio do trabalho. Uma cobrança o faz seguir sem aquilo.
        for (var i = 0; i < 2 && work is { Ok: true, Text.Length: 0, Session: not null }; i++)
            work = await OnceAsync(workspace.Root, settings, "Isso não é permitido aqui. Siga sem essa ação, termine o pedido e dê a resposta final.", work.Session, editing, ct);
        return work;
    }

    public override async Task<Work> WriteAsync(string folder, string prompt, CancellationToken ct)
    {
        var settings = Path.Combine(stateFolder, "antigravity-escrita.json");
        await File.WriteAllTextAsync(settings, """{"agentMode":"accept-edits","allowNonWorkspaceAccess":false,"permissions":{"deny":["command(*)"]}}""", ct);
        var work = await OnceAsync(folder, settings, prompt, null, () => { }, ct);
        for (var i = 0; i < 2 && work is { Ok: true, Text.Length: 0, Session: not null }; i++)
            work = await OnceAsync(folder, settings, "Isso não é permitido aqui. Siga sem essa ação, termine o pedido e dê a resposta final.", work.Session, () => { }, ct);
        return work;
    }

    private async Task<Work> OnceAsync(string folder, string settings, string prompt, string? session, Action editing, CancellationToken ct)
    {
        var (work, id) = ((Work?)null, session);
        var run = await Shell.RunAsync(Exe, ["-p", prompt, "--output-format", "stream-json", "--settings", settings, "--disable-slash-commands", .. shared != null && Directory.Exists(shared) ? ["--add-dir", shared] : Array.Empty<string>(), .. session == null ? Array.Empty<string>() : ["--conversation", session]],
            folder, ct, Limit, onLine: line =>
            {
                if (Parse(line) is not { } e) return;
                if (Text(e, "conversation_id") is { Length: > 0 } c) id = c;
                if (e.TryGetProperty("step_update", out var step) && Text(step, "tool_name") is { } tool && (tool.Contains("edit") || tool.Contains("write"))) editing();
                if (e.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.Object)
                    work = new(Text(r, "status") == "SUCCESS", Text(r, "response"), Text(r, "conversation_id") is { Length: > 0 } last ? last : id);
            }, env: CleanEnvironment());
        return work ?? new(false, run.Error.Trim(), id);
    }
}

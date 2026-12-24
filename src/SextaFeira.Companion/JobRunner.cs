using System.Text.Json;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Companion;

/// <summary>O último trabalho, com as fotos de antes e depois. Fica em disco: dá para desfazer mesmo depois de reiniciar.</summary>
public sealed record SavedJob(CodeResult Result, string Before, string After, string? Session, DateTime AtUtc, SavedJob? Previous = null)
{
    private bool IsOpen => Result is { Files.Count: > 0, Saved: false };

    /// <summary>As mudanças ainda não salvas nem desfeitas, da mais nova para a mais antiga.</summary>
    public IEnumerable<SavedJob> Open() { for (var j = this; j != null; j = j.Previous) if (j.IsOpen) yield return j; }
}

/// <summary>Um pedido do começo ao fim: foto, programador, testes, correções e relatório.</summary>
public sealed class JobRunner
{
    private const int MaxFixes = 2, MaxDiff = 120_000, MaxSummary = 600;
    private static readonly TimeSpan SameTalk = TimeSpan.FromMinutes(30);

    private readonly Workspace _workspace;
    private readonly IReadOnlyList<IProgrammerCli> _programmers;
    private readonly IChecks _checks;
    private readonly string _file;
    private readonly Func<string>? _extra;

    public Task<string?> RepositoryAsync(CancellationToken ct) => _workspace.RepositoryAsync(ct);
    public SavedJob? Last { get; private set; }
    public string? Phase { get; private set; }
    public event Action<string?>? PhaseChanged;

    /// <param name="extra">Acrescentado ao fim de cada pedido novo: as skills da pessoa.</param>
    public JobRunner(Workspace workspace, IReadOnlyList<IProgrammerCli> programmers, IChecks checks, string stateFolder, Func<string>? extra = null)
    {
        _extra = extra;
        (_workspace, _programmers, _checks, _file) = (workspace, programmers, checks, Path.Combine(stateFolder, "ultimo.json"));
        try { Last = File.Exists(_file) ? JsonSerializer.Deserialize<SavedJob>(File.ReadAllText(_file)) : null; }
        catch (JsonException) { /* arquivo cortado ao meio: só perde o "desfazer" do último pedido */ }
    }

    public async Task<CodeResult> RunAsync(CodeJob job, CancellationToken ct)
    {
        var cli = _programmers.First(p => p.Id == job.Programmer);
        Step("lendo o código");
        var before = await _workspace.SnapshotAsync(ct);
        var git = await _workspace.GitInternalsAsync(ct);
        // Se da última vez ele só perguntou algo, esta fala é a resposta.
        var session = Last is { Result: { Files.Count: 0, Ok: true } last } saved && last.Programmer == job.Programmer && DateTime.UtcNow - saved.AtUtc < SameTalk ? saved.Session : null;
        try
        {
            var work = await cli.WorkAsync(_workspace, session == null ? Prompt(job.Request, job.Forbidden) + _extra?.Invoke() : $"A pessoa respondeu, falando: «{job.Request}». Siga com as mesmas regras.", session, () => Step("mudando o código"), ct);
            var (files, after, warning) = await InspectAsync(before, git, job.Forbidden, ct);
            var check = new CheckResult(null, "");
            for (var fixes = 0; work.Ok && files.Count > 0; fixes++)
            {
                Step("rodando os testes");
                check = await _checks.RunAsync(files, ct);
                if (check.Passed != false || fixes == MaxFixes) break;
                Step("corrigindo o que falhou nos testes");
                var fix = await cli.WorkAsync(_workspace, $"Rodei a compilação e os testes, e algo falhou. Corrija sem enfraquecer nem apagar testes, e repita a resposta final para ser falada. Saída:\n\n{check.Errors}", work.Session, () => { }, ct);
                work = fix with { Session = fix.Session ?? work.Session };
                (files, after, var again) = await InspectAsync(before, git, job.Forbidden, ct);
                warning ??= again;
            }
            if (!work.Ok)
            {
                await _workspace.RestoreAsync(before, after, files, ct);
                return Remember(new(job.Id, job.Programmer, job.Request, false, $"O {cli.Name} não conseguiu terminar{Reason(work.Text)}. Deixei o código como estava.", [], null, null, ""), before, before, null);
            }
            if (files.Any(f => Path.GetFileName(f.Path) == ProjectGuards.Sensitive))
                warning = $"{warning} Ele mexeu na parte que controla a conversa e as minhas confirmações. Vale olhar antes de aplicar.".Trim();
            var diff = files.Count == 0 ? "" : await _workspace.DiffAsync(before, after, ct);
            return Remember(new(job.Id, job.Programmer, job.Request, true, Limit(Spoken(work.Text), MaxSummary), files, check.Passed, warning, Limit(diff, MaxDiff)), before, after, work.Session);
        }
        catch (Exception ex)
        {
            // Cancelado ou quebrado no meio: nada pela metade.
            Workspace.RepairGitInternals(git);
            var after = await _workspace.SnapshotAsync(CancellationToken.None);
            await _workspace.RestoreAsync(before, after, await _workspace.ChangesAsync(before, after));
            var text = ex is OperationCanceledException ? "Parei, e o código está como antes." : $"Não consegui: {Limit(ex.Message, 200)} O código está como antes.";
            return Remember(new(job.Id, job.Programmer, job.Request, false, text, [], null, null, ""), before, before, null);
        }
        finally { Step(null); }
    }

    /// <summary>O que mudou, já sem o que ele não podia ter mudado.</summary>
    private async Task<(IReadOnlyList<ChangedFile> Files, string After, string? Warning)> InspectAsync(string before, IReadOnlyDictionary<string, byte[]> git, IReadOnlyList<string> banned, CancellationToken ct)
    {
        var planted = Workspace.RepairGitInternals(git);
        var after = await _workspace.SnapshotAsync(ct);
        var files = await _workspace.ChangesAsync(before, after, ct);
        var forbidden = files.Where(f => ProjectGuards.Untouchable.Contains(Path.GetFileName(f.Path), StringComparer.OrdinalIgnoreCase)
            || f.Path.StartsWith(ProjectGuards.CompanionFolder + "/", StringComparison.OrdinalIgnoreCase)
            || f.Path.StartsWith(ProjectGuards.WorkflowFolder + "/", StringComparison.OrdinalIgnoreCase)
            || banned.Any(b => Within(f.Path, b))).ToList();
        if (forbidden.Count > 0)
        {
            await _workspace.RestoreAsync(before, after, forbidden, ct);
            after = await _workspace.SnapshotAsync(ct);
            files = await _workspace.ChangesAsync(before, after, ct);
        }
        return (files, after, planted || forbidden.Count > 0 ? "Ele tentou mexer onde não pode, e eu desfiz essa parte." : null);
    }

    /// <summary>"Pagamentos" vale para a pasta Pagamentos em qualquer lugar, mas não para PagamentosAntigos.</summary>
    internal static bool Within(string path, string target) =>
        $"/{path}/".Contains($"/{target.Replace('\\', '/').Trim('/', ' ')}/", StringComparison.OrdinalIgnoreCase);

    public async Task<CompanionReply> UndoAsync(CancellationToken ct)
    {
        if (Last?.Open().FirstOrDefault() is not { } last)
            return new(false, Last is { Result.Saved: true } ? "Essa mudança já foi salva no histórico do Git. Para voltar atrás, me pede a mudança contrária." : "Não tenho nenhuma mudança minha para desfazer.");
        var kept = await _workspace.RestoreAsync(last.Before, last.After, last.Result.Files, ct);
        var older = last.Previous?.Open().FirstOrDefault();
        if (older != null) Keep(older);
        else Keep(new(last.Result with { Files = [], Diff = "", Applied = false, Pending = 0 }, last.Before, last.Before, null, DateTime.UtcNow));
        var said = kept.Count > 0 ? $"Desfiz, menos {(kept.Count == 1 ? "um arquivo que mudou" : $"{kept.Count} arquivos que mudaram")} depois disso. {(kept.Count == 1 ? "Nesse" : "Nesses")} eu não mexi."
            : older == null ? "Desfiz. O código está como antes." : "Desfiz a última. A mudança anterior continua no código.";
        return new(true, said);
    }

    public async Task<CompanionReply> SaveAsync(CancellationToken ct)
    {
        if (Last?.Open().ToList() is not { Count: > 0 } open) return Last is { Result.Saved: true } ? new(true, "Essa mudança já está salva.") : new(false, "Não tenho nenhuma mudança para salvar.");
        var (last, result) = (open[0], open[0].Result);
        // Só o que os programadores mexeram, e sem o que um criou e o outro apagou.
        var theirs = open.SelectMany(j => j.Result.Files).Select(f => f.Path).ToHashSet();
        var files = (await _workspace.ChangesAsync(open[^1].Before, last.After, ct)).Where(f => theirs.Contains(f.Path)).ToList();
        var name = _programmers.First(p => p.Id == result.Programmer).Name;
        var title = result.Summary.Split(['\n', '.'], 2)[0].Trim();
        var reply = await _workspace.SaveAsync(files, $"feat: {Limit(title.Length > 0 ? title : "mudança pedida por voz", 90)}\n\n{string.Join("\n", open.AsEnumerable().Reverse().Select(j => j.Result.Summary))}\n\nFeito pela Sexta-Feira com o {name}.\n", ct);
        if (reply.Ok) Keep(last with { Result = result with { Saved = true, Pending = 0 }, Session = null, Previous = null });
        return reply;
    }

    /// <summary>Publica um pedido feito de longe, já como versão nova do aplicativo. Só ele: nada mais pode ir junto nem ficar faltando.</summary>
    public async Task<CompanionReply> PublishAsync(string id, CancellationToken ct)
    {
        if (Last is not { } last || last.Result.JobId != id) return new(false, "Essa mudança não está mais no computador.");
        if (last.Result.Saved) return await _workspace.PushAsync(ct) is { Text: Workspace.NotPushed } no ? no with { Ok = false } : new(true, "Publiquei no GitHub."); // da outra vez, só o envio falhou
        if (last.Result.Files.Count == 0 || last.Open().Count() != 1) return new(false, "Tem outra mudança minha esperando no computador. Resolve essa por lá primeiro.");
        var theirs = last.Result.Files.Select(f => f.Path).ToHashSet();
        if ((await _workspace.ChangesAsync("HEAD", await _workspace.SnapshotAsync(ct), ct)).Any(f => !theirs.Contains(f.Path)))
            return new(false, "Tem mudança sua no computador que ainda não foi salva, e publicar sem ela poderia sair quebrado.");
        var version = AppRelease.Bump(_workspace.Root, last.Result.Summary, DateTime.Now);
        var after = await _workspace.SnapshotAsync(ct);
        Keep(last with { After = after, Result = last.Result with { Files = await _workspace.ChangesAsync(last.Before, after, ct) } });
        var reply = await SaveAsync(ct);
        return !reply.Ok || reply.Text == Workspace.NotPushed ? new(false, reply.Text) : new(true, version == null ? "Publiquei no GitHub." : $"Publiquei. A versão {version} do aplicativo fica pronta em uns dez minutos.");
    }

    public void MarkApplied() { if (Last is { } l) Keep(Applied(l)); }
    private static SavedJob Applied(SavedJob job) => job with { Result = job.Result with { Applied = true }, Previous = job.Previous is { } p ? Applied(p) : null };

    private CodeResult Remember(CodeResult result, string before, string after, string? session)
    {
        var job = new SavedJob(result, before, after, session, DateTime.UtcNow, Last?.Open().FirstOrDefault());
        Keep(job with { Result = result with { Pending = job.Open().SelectMany(j => j.Result.Files).Select(f => f.Path).Distinct().Count() } });
        return Last!.Result;
    }

    private void Keep(SavedJob job)
    {
        Last = job;
        File.WriteAllText(_file, JsonSerializer.Serialize(job));
    }

    private void Step(string? phase)
    {
        if (Phase == phase) return;
        Phase = phase;
        PhaseChanged?.Invoke(phase);
    }

    private static string Limit(string s, int max) => s.Length <= max ? s : s[..max] + "…";
    private static string Reason(string text) => text.Trim() is { Length: > 0 } t ? $": {Limit(t.ReplaceLineEndings(" "), 200).TrimEnd('.')}" : "";

    private const string Answer = "RESPOSTA:";

    /// <summary>Só a resposta final: alguns programadores juntam nela os recados do meio do caminho.</summary>
    internal static string Spoken(string text) => text.LastIndexOf(Answer, StringComparison.OrdinalIgnoreCase) is >= 0 and var i ? text[(i + Answer.Length)..].Trim(' ', '*', '\r', '\n') : text.Trim();

    internal static string Prompt(string request, IReadOnlyList<string> forbidden) => $"""
        Você é o programador deste projeto. A pessoa dona dele fez este pedido falando em voz alta (a transcrição pode ter erros):

        «{request}»

        Como trabalhar:
        - Leia antes a documentação do projeto (README e a pasta .agents, se existirem) e siga as convenções que encontrar. O que você fizer precisa valer para todas as versões do projeto que existirem (web e celular).
        - Faça só o que foi pedido, por completo e do jeito mais simples. Crie ou ajuste testes e documentação quando a mudança pedir.
        - Você só pode ler e editar arquivos desta pasta. Não rode comandos: eu compilo e testo depois, e te devolvo os erros.
        - Não abra arquivos de senhas nem a pasta data.{(forbidden.Count > 0 ? $" A pessoa proibiu mexer em: {string.Join(", ", forbidden)}." : "")}
        - Se for uma pergunta, só responda. Se o pedido estiver vago a ponto de você poder fazer a coisa errada, não mude nada e faça uma única pergunta.

        Comece a resposta final com "{Answer}". O que vier depois será lido em voz alta: no máximo duas frases curtas, em português do Brasil, dizendo o que mudou na prática para quem usa. Sem nomes de arquivos, código, links nem formatação, e sem falar de compilação ou testes: disso eu conto.
        """;
}

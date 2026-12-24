using System.Text.Json;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Infrastructure.Tools;

/// <summary>
/// Pedidos de código entregues a um programador de IA no computador da pessoa. O modelo local conversa; quem programa é o
/// Claude ou o Antigravity, e só depois de a pessoa escolher ou dizer "sim".
/// </summary>
public sealed class ProgrammerTools(IProgrammerBridge bridge, ISettingsStore settings, IHouseRules rules) : IToolProvider
{
    public const string Decide = "code_decide", Answer = "code_answer";
    private const string Source = "programmer";
    internal const string WhatNow = "Quer que eu aplique, salve no GitHub ou desfaça?";

    // Inclui o que o reconhecimento de voz costuma escrever no lugar dos nomes.
    internal static readonly Dictionary<string, string[]> Heard = new()
    {
        ["claude"] = ["claud", "cloud", "clod", "claudi", "clau", "clowd"],
        ["antigravity"] = ["antigrav", "anti", "gravit", "gravid", "gravi", "google"],
    };

    /// <summary>Sem ajudante, elas ainda aparecem no container, para explicar o que falta; fora dele, vale a edição direta.</summary>
    public IReadOnlyList<ITool> GetTools() => bridge.Connected || !settings.Current.SelfCode.Enabled ? [.. Create()] : [];

    private IEnumerable<ITool> Create()
    {
        yield return Tool("code_task", "Pede a um programador de IA uma mudança no código do projeto (criar, corrigir, refatorar). Passe o pedido completo, nas palavras da pessoa.",
            """{"type":"object","properties":{"request":{"type":"string"}},"required":["request"]}""", StartAsync, Ask);

        yield return Tool("code_undo", "Desfaz a última mudança de código, ou para a que está em andamento.", FunctionTool.NoParams,
            async (_, c, ct) => await bridge.UndoAsync(c.CompanionKey, ct),
            _ => bridge.Phase != null ? null /* "para" vale na hora */ : new("desfazer a última mudança no código", []));

        yield return Tool("code_save", "Grava a última mudança de código e envia ao GitHub.", FunctionTool.NoParams,
            async (_, c, ct) => await bridge.SaveAsync(c.CompanionKey, ct),
            _ => bridge.Last is { Pending: > 0 } last ? new(
                $"{(last.ChecksPassed == false ? "gravar, mesmo com os testes falhando," : "gravar")} {Count(last.Pending)} e enviar para o GitHub", []) : null);

        yield return Tool("code_apply", "Troca para a versão nova, com a última mudança de código.", FunctionTool.NoParams,
            async (_, c, ct) => await bridge.ApplyAsync(c.CompanionKey, ct), _ => new("montar a versão nova e trocar para ela", []));

        yield return new FunctionTool(Source, "code_status", "Diz como está a mudança de código em andamento ou o que a última fez.", FunctionTool.NoParams,
            (_, _, _) => Task.FromResult(Status())) { AnswersDirectly = true, Harmless = true, Refuses = Refuses };

        // Só o código abre estas duas, depois de contar um resultado.
        yield return Tool(Decide, "", FunctionTool.NoParams, (a, c, ct) => a.Str("action") switch
        {
            "apply" => bridge.ApplyAsync(c.CompanionKey, ct),
            "save" => bridge.SaveAsync(c.CompanionKey, ct),
            _ => bridge.UndoAsync(c.CompanionKey, ct),
        }, _ => bridge.Last is { } last ? new("", []) { Choice = new(WhatNow, "action", [.. Options(last)]) } : null, hidden: true);
        yield return Tool(Answer, "", FunctionTool.NoParams, StartAsync, _ => new("", []) { Choice = new("", "request", []) }, hidden: true);
    }

    private static IEnumerable<ChoiceOption> Options(CodeResult last)
    {
        if (!last.Applied) yield return new("apply", "aplicar", ["aplic", "atualiz", "instal"]);
        yield return new("save", "salvar no GitHub", ["salv", "github", "guard", "grav", "commit", "sobe", "envi"]);
        yield return new("undo", "desfazer", ["desfa", "desfi", "volt", "revert", "descart"]);
    }

    private FunctionTool Tool(string name, string description, string schema, Func<JsonElement, ToolContext, CancellationToken, Task<CompanionReply>> run, Func<JsonElement, ApprovalRequest?> ask, bool hidden = false) =>
        new(Source, name, description, schema, async (a, c, ct) => (await run(a, c, ct)).Text) // a frase já explica o que houve: o modelo não a reconta
        { AnswersDirectly = true, Hidden = hidden, Asks = ask, Refuses = Refuses };

    private string? Refuses(ToolContext context) => bridge.Refuse(context.CompanionKey);

    private List<Programmer> Ready => bridge.Programmers.Where(p => p.State == Programmer.Ready).ToList();

    /// <summary>O escolhido, o citado no pedido ou o único disponível. Nulo = perguntar.</summary>
    private Programmer? Chosen(JsonElement args)
    {
        var ready = Ready;
        if (args.Str("programmer") is { } id && ready.FirstOrDefault(p => p.Id == id) is { } picked) return picked;
        var words = WakeWord.Normalize(args.Str("request") ?? "").Split(' ');
        var named = ready.Where(p => words.Any(w => Heard[p.Id].Any(h => h.Length > 4 && w.StartsWith(h, StringComparison.Ordinal)))).ToList();
        return named.Count == 1 ? named[0] : ready.Count == 1 ? ready[0] : null;
    }

    private ApprovalRequest? Ask(JsonElement args)
    {
        if (Ready.Count == 0 || bridge.Phase != null) return null; // a própria ferramenta explica
        IReadOnlyList<ApprovalDetail> details = [new("pedido", args.Str("request") ?? "")];
        return Chosen(args) is { } one ? new($"pedir para o {one.Name} mexer no código", details)
            : new("mexer no código", details)
            {
                Choice = new($"Consigo pedir isso. Quem faz: {Join(Ready.Select(p => "o " + p.Name))}?", "programmer",
                    [.. Ready.Select(p => new ChoiceOption(p.Id, p.Name, Heard[p.Id]))]),
            };
    }

    private async Task<CompanionReply> StartAsync(JsonElement args, ToolContext context, CancellationToken ct)
    {
        if (bridge.Phase is { } phase) return new(false, $"Já tem uma mudança em andamento: {phase}. Espera terminar, ou me pede para parar.");
        if (Ready.Count == 0) { bridge.ShowSetup(); return new(false, "Nenhum programador está pronto. Abri na tela o que falta para entrar na sua conta."); }
        if (Chosen(args) is not { } programmer) return new(false, "Me diz qual deles você quer usar.");
        if (args.Str("request") is not { Length: > 0 } request) return new(false, "Me diz o que você quer mudar.");
        var reply = await bridge.StartAsync(context.CompanionKey, context.DeviceId, programmer.Id, request,
            rules.Bans.Where(b => b.Tools.Count == 0).Select(b => b.Target).OfType<string>().ToList(), ct);
        return reply.Ok ? new(true, $"Combinado, passei para o {programmer.Name}. Pode continuar falando comigo, eu te aviso quando ele terminar.") : reply;
    }

    private string Status() =>
        bridge.Phase is { } phase ? $"Ainda trabalhando: {phase}."
        : bridge.Last is { } last ? $"A última mudança: {last.Summary} {(last.Files.Count == 0 ? "" : last.Saved ? "Já está no GitHub." : last.Applied ? "Já está valendo, mas falta salvar no GitHub." : "Falta aplicar ou salvar.")}".Trim()
        : "Nenhuma mudança no código por enquanto.";

    /// <summary>O que ela fala quando o trabalho termina.</summary>
    public static string Report(CodeResult r, IReadOnlyList<Programmer> programmers)
    {
        var name = programmers.FirstOrDefault(p => p.Id == r.Programmer)?.Name ?? "programador";
        if (!r.Ok) return r.Summary;
        var summary = SpeechText.Clean(r.Summary);
        if (r.Files.Count == 0) return $"O {name} respondeu: {summary}";
        var tests = r.ChecksPassed switch { true => "Os testes passaram.", false => "Mas os testes ainda falham, então eu desfaria.", _ => "" };
        return string.Join(' ', new[] { $"O {name} terminou.", summary, tests, r.Warning, WhatNow }.Where(s => !string.IsNullOrWhiteSpace(s)));
    }

    private static string Count(int files) => files == 1 ? "um arquivo" : $"{files} arquivos";
    private static string Join(IEnumerable<string> names) => names.ToList() is var l && l.Count < 2 ? string.Concat(l) : $"{string.Join(", ", l.SkipLast(1))} ou {l[^1]}";
}

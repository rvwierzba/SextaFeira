using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Mcp;

namespace SextaFeira.Infrastructure.Tools;

/// <summary>Um pedido de mudança no código dela, feito longe do computador.</summary>
/// <param name="Step">Onde está: um dos passos de <see cref="RemoteCode"/>.</param>
/// <param name="Note">O último recado, pronto para falar.</param>
/// <param name="Job">O trabalho no ajudante, depois que começou.</param>
public sealed record RemoteRequest(int Number, string Programmer, string Text, string Step, string Note, string? Job, bool Open);

/// <summary>
/// O celular não alcança o computador de casa. O recado passa por uma issue no repositório: o aplicativo escreve, a web lê
/// e entrega ao ajudante, e a resposta volta como comentário. Só vale o que a dona do repositório escreveu.
/// </summary>
public sealed partial class RemoteCode(IHttpClientFactory http, ConnectionStore store, IConfiguration config)
{
    public const string Asked = "pedido", Working = "andamento", Ready = "pronto", Publish = "publicar", Undo = "desfazer", Published = "publicado", Undone = "desfeito", Failed = "falhou", Answered = "resposta";
    private static readonly ServiceRecipe GitHub = ServiceCatalog.All.First(s => s.Id == "github");

    public string Repository { get; } = config["Repository"] ?? "rvwierzba/SextaFeira";
    public string? Token => store.Connected().Any(s => s.Id == "github") ? store.Secrets(GitHub).GetValueOrDefault("token") : null;

    public sealed class RefusedException(string message) : Exception(message);

    // Só a última linha conta, e só o que ela mesma escreveu ali.
    [GeneratedRegex(@"\A(?<text>.*?)\s*<!-- sexta:(?<step>\w+)(?: (?<arg>\w+))? -->\s*\z", RegexOptions.Singleline)] private static partial Regex Mark();
    private static string Marked(string text, string step, string? arg = null) =>
        $"{text.Replace("<!--", "").Replace("-->", "").Replace("@", "@\u200B").Trim()}\n\n<!-- sexta:{step}{(arg == null ? "" : " " + arg)} -->"; // sem avisar quem não tem nada com isso

    /// <summary>O pedido mais recente, aberto ou não. Nulo se nunca houve um.</summary>
    public async Task<RemoteRequest?> LatestAsync(CancellationToken ct)
    {
        var owner = Repository.Split('/')[0];
        var issues = await SendAsync(HttpMethod.Get, $"issues?creator={owner}&state=all&sort=created&direction=desc&per_page=20", null, ct);
        foreach (var issue in issues.EnumerateArray())
        {
            if (issue.TryGetProperty("pull_request", out _) || !Mine(issue) || Read(issue) is not { Success: true } first || first.Groups["step"].Value != Asked) continue;
            var number = issue.GetProperty("number").GetInt32();
            var request = new RemoteRequest(number, first.Groups["arg"].Value, first.Groups["text"].Value.Trim(), Asked, "", null, issue.GetProperty("state").GetString() == "open");
            foreach (var comment in (await SendAsync(HttpMethod.Get, $"issues/{number}/comments?per_page=100", null, ct)).EnumerateArray())
                if (Mine(comment) && Read(comment) is { Success: true } said)
                    request = request with { Step = said.Groups["step"].Value, Note = said.Groups["text"].Value.Trim(), Job = said.Groups["step"].Value == Working ? said.Groups["arg"].Value : request.Job };
            return request;
        }
        return null;

        bool Mine(JsonElement e) => string.Equals(e.GetProperty("user").GetProperty("login").GetString(), owner, StringComparison.OrdinalIgnoreCase);
        static Match Read(JsonElement e) => Mark().Match(e.GetProperty("body").GetString() ?? "");
    }

    public async Task AskAsync(string programmer, string request, CancellationToken ct) =>
        await SendAsync(HttpMethod.Post, "issues", new { title = "Pedido: " + (request.Length > 70 ? request[..70] + "…" : request).ReplaceLineEndings(" "), body = Marked(request, Asked, programmer) }, ct);

    public async Task SayAsync(int number, string step, string text, CancellationToken ct, string? job = null, bool close = false)
    {
        await SendAsync(HttpMethod.Post, $"issues/{number}/comments", new { body = Marked(text, step, job) }, ct);
        if (close) await SendAsync(HttpMethod.Patch, $"issues/{number}", new { state = "closed" }, ct);
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, $"{config["ServiceUrls:github-api"] ?? "https://api.github.com"}/repos/{Repository}/{path}") { Content = body == null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token ?? throw new RefusedException("Conecte o GitHub em Serviços primeiro."));
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.UserAgent.ParseAdd("SextaFeira");
        try
        {
            using var response = await http.CreateClient("github").SendAsync(request, ct);
            if (response.IsSuccessStatusCode) return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            throw new RefusedException(response.StatusCode is HttpStatusCode.Unauthorized ? "O GitHub não aceita mais o token. Conecte de novo em Serviços."
                : response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound ? "O token do GitHub não tem permissão para isso. Ele precisa da permissão Issues, de leitura e escrita, no repositório da Sexta-feira." : "O GitHub recusou o pedido.");
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException && !ct.IsCancellationRequested) { throw new RefusedException("O GitHub não respondeu. Tenta de novo daqui a pouco."); }
    }
}

/// <summary>O que o ajudante precisa saber fazer para atender um pedido de longe.</summary>
public interface IRemoteProgrammer
{
    /// <summary>Verdadeiro se há um ajudante aberto, só um, na pasta deste repositório.</summary>
    bool Serves(string repository);
    IReadOnlyList<Programmer> Programmers { get; }
    CodeResult? Last { get; }
    string? Phase { get; }
    Task<CompanionReply> StartRemoteAsync(string repository, CodeJob job, CancellationToken ct);
    /// <param name="order">"publish", "undo" ou "apply".</param>
    Task<CompanionReply> OrderRemoteAsync(string repository, string order, string? job, CancellationToken ct);
}

/// <summary>Do lado do computador: leva o pedido ao ajudante e conta o resultado. Um passo por vez, sem guardar nada: o estado é a própria issue.</summary>
public sealed class RemoteCodeDesk(RemoteCode remote, IRemoteProgrammer helper, IHouseRules rules)
{
    private DateTime _startedUtc;
    /// <summary>Quanto o ajudante tem para dizer que começou.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(2);

    public async Task StepAsync(CancellationToken ct)
    {
        if (remote.Token == null || !helper.Serves(remote.Repository) || helper.Phase != null) return;
        if (await remote.LatestAsync(ct) is not { Open: true } request) return;
        var (last, mine) = (helper.Last, helper.Last is { } l && l.JobId == request.Job);
        switch (request.Step)
        {
            case RemoteCode.Asked:
                if (last is { Pending: > 0 }) { await FailAsync("No computador já tem uma mudança esperando você decidir entre salvar e desfazer. Resolve essa primeiro."); return; }
                if (helper.Programmers.FirstOrDefault(p => p.Id == request.Programmer) is not { State: Programmer.Ready } writer) { await FailAsync("Esse programador não está pronto no computador. Falta entrar na conta dele, ou instalar."); return; }
                var job = Guid.NewGuid().ToString("N")[..8];
                await remote.SayAsync(request.Number, RemoteCode.Working, $"Passei para o {writer.Name}.", ct, job);
                _startedUtc = DateTime.UtcNow;
                var began = await helper.StartRemoteAsync(remote.Repository, new(job, writer.Id, request.Text, rules.Bans.Where(b => b.Tools.Count == 0).Select(b => b.Target).OfType<string>().ToList()), ct);
                if (!began.Ok) await FailAsync(began.Text);
                return;

            case RemoteCode.Working when !mine:
                if (DateTime.UtcNow - _startedUtc > Patience) await FailAsync("O trabalho foi interrompido no computador. O código está como antes; pode pedir de novo.");
                return;

            case RemoteCode.Working:
                var said = ProgrammerTools.Report(last!, helper.Programmers).Replace(ProgrammerTools.WhatNow, "").Trim();
                if (!last!.Ok) await FailAsync(said);
                else if (last.Files.Count == 0) await remote.SayAsync(request.Number, RemoteCode.Answered, said, ct, close: true);
                else if (last.ChecksPassed == false)
                {
                    // De longe ninguém confere o código: o que falha nos testes não fica esperando um "publica".
                    var undone = await helper.OrderRemoteAsync(remote.Repository, "undo", null, ct);
                    await FailAsync($"Os testes falharam, então não vou publicar. {undone.Text}");
                }
                else await remote.SayAsync(request.Number, RemoteCode.Ready, $"{said}\n\n{string.Join('\n', last.Files.Select(f => $"- `{f.Path}` ({f.Kind}, +{f.Added} −{f.Removed})"))}", ct);
                return;

            case RemoteCode.Publish or RemoteCode.Undo when !mine:
                await FailAsync("O código mudou no computador depois desse pedido, então não mexi. Resolve por lá.");
                return;

            case RemoteCode.Publish:
                var sent = await helper.OrderRemoteAsync(remote.Repository, "publish", request.Job, ct);
                if (!sent.Ok) { await remote.SayAsync(request.Number, RemoteCode.Ready, $"Não publiquei: {sent.Text}", ct); return; }
                await remote.SayAsync(request.Number, RemoteCode.Published, sent.Text, ct, close: true);
                await helper.OrderRemoteAsync(remote.Repository, "apply", null, ct);
                return;

            case RemoteCode.Undo:
                await remote.SayAsync(request.Number, RemoteCode.Undone, (await helper.OrderRemoteAsync(remote.Repository, "undo", null, ct)).Text, ct, close: true);
                return;
        }

        Task FailAsync(string why) => remote.SayAsync(request.Number, RemoteCode.Failed, why, ct, close: true);
    }
}

/// <summary>As mesmas ferramentas de código da web, no aplicativo: aqui o pedido vai pelo GitHub.</summary>
public sealed class RemoteCodeTools(RemoteCode remote) : IToolProvider
{
    private const string NotConnected = "Para mudar o meu código eu preciso do GitHub conectado, em Serviços.";
    private const string Public = "vai para o GitHub, onde qualquer pessoa pode ler";
    private static readonly Dictionary<string, string> Names = new() { ["claude"] = "Claude", ["antigravity"] = "Antigravity" };

    private IReadOnlyList<ITool>? _tools;
    public IReadOnlyList<ITool> GetTools() => _tools ??= [.. Create()];

    private IEnumerable<ITool> Create()
    {
        yield return Tool("code_task", "Pede a um programador de IA uma mudança no código da própria Sexta-feira (criar, corrigir, melhorar). Passe o pedido completo, nas palavras da pessoa.",
            """{"type":"object","properties":{"request":{"type":"string"}},"required":["request"]}""", AskAsync, args =>
            {
                IReadOnlyList<ApprovalDetail> details = [new("pedido", args.Str("request") ?? ""), new("onde", Public)];
                return Chosen(args) is { } one ? new($"pedir para o {Names[one]} mexer no meu código", details)
                    : new("mexer no meu código", details) { Choice = new("Consigo pedir isso, pelo GitHub. Quem faz: o Claude ou o Antigravity?", "programmer", [.. Names.Select(n => new ChoiceOption(n.Key, n.Value, ProgrammerTools.Heard[n.Key]))]) };
            });
        yield return Tool("code_status", "Diz como está a última mudança pedida no código da Sexta-feira.", FunctionTool.NoParams, async (_, ct) => Tell(await remote.LatestAsync(ct)), harmless: true);
        yield return Tool("code_save", "Publica no GitHub a mudança de código que está pronta.", FunctionTool.NoParams, (_, ct) => DecideAsync(RemoteCode.Publish, ct), _ => new("publicar a mudança: ela entra na web e vira uma versão nova do aplicativo", []));
        yield return Tool("code_undo", "Desfaz a mudança de código que está pronta e ainda não foi publicada.", FunctionTool.NoParams, (_, ct) => DecideAsync(RemoteCode.Undo, ct), _ => new("desfazer a mudança no código", []));
        yield return Tool(ProgrammerTools.Decide, "", FunctionTool.NoParams, (a, ct) => DecideAsync(a.Str("action") == "save" ? RemoteCode.Publish : RemoteCode.Undo, ct), _ => new("", [])
        {
            Choice = new(Question, "action", [new("save", "publicar", ["public", "salv", "github", "sobe", "envi", "lanc"]), new("undo", "desfazer", ["desfa", "desfi", "volt", "descart", "cancel"])]),
        }, hidden: true);
    }

    private const string Question = "Quer que eu publique ou desfaça?";

    private FunctionTool Tool(string name, string description, string schema, Func<JsonElement, CancellationToken, Task<string>> run, Func<JsonElement, ApprovalRequest?>? ask = null, bool harmless = false, bool hidden = false) =>
        new("programmer", name, description, schema, async (a, _, ct) => { try { return await run(a, ct); } catch (RemoteCode.RefusedException ex) { return ex.Message; } })
        { AnswersDirectly = true, Harmless = harmless, Hidden = hidden, Asks = ask, Refuses = _ => remote.Token == null ? NotConnected : null };

    private static string? Chosen(JsonElement args)
    {
        if (args.Str("programmer") is { } id && Names.ContainsKey(id)) return id;
        var words = WakeWord.Normalize(args.Str("request") ?? "").Split(' ');
        var named = Names.Keys.Where(p => words.Any(w => ProgrammerTools.Heard[p].Any(h => h.Length > 4 && w.StartsWith(h, StringComparison.Ordinal)))).ToList();
        return named.Count == 1 ? named[0] : null;
    }

    private async Task<string> AskAsync(JsonElement args, CancellationToken ct)
    {
        if (args.Str("request")?.Trim() is not { Length: > 3 and <= 4000 } request) return "Me diz o que você quer mudar.";
        if (Chosen(args) is not { } programmer) return "Me diz qual deles você quer usar.";
        if (await remote.LatestAsync(ct) is { Open: true } open) return $"Já tem um pedido aberto. {Tell(open)}";
        await remote.AskAsync(programmer, request, ct);
        return $"Pedido feito. O {Names[programmer]} começa assim que a Sexta-feira e o ajudante estiverem abertos no computador. Com este aplicativo aberto, eu te aviso quando terminar.";
    }

    private async Task<string> DecideAsync(string step, CancellationToken ct)
    {
        if (await remote.LatestAsync(ct) is not { Open: true } request) return "Não tem nenhuma mudança esperando você decidir.";
        if (step == RemoteCode.Undo && request.Step == RemoteCode.Asked)
        {
            await remote.SayAsync(request.Number, RemoteCode.Undone, "Cancelado antes de começar.", ct, close: true);
            return "Cancelei o pedido antes de ele começar.";
        }
        if (request.Step != RemoteCode.Ready) return Tell(request);
        await remote.SayAsync(request.Number, step, step == RemoteCode.Publish ? "Pode publicar." : "Pode desfazer.", ct);
        return step == RemoteCode.Publish ? "Combinado. O computador publica em um ou dois minutos, e a versão nova do aplicativo aparece uns dez minutos depois." : "Combinado, o computador desfaz em um minuto.";
    }

    /// <summary>Como contar o pedido em voz alta.</summary>
    public static string Tell(RemoteRequest? r) => r == null ? "Nenhuma mudança no código por enquanto." : r.Step switch
    {
        RemoteCode.Asked => "O pedido está no GitHub, esperando o computador. Ele começa quando a Sexta-feira e o ajudante estiverem abertos lá.",
        RemoteCode.Working => "O programador ainda está trabalhando na mudança.",
        RemoteCode.Ready => $"{Spoken(r.Note)} {Question}",
        RemoteCode.Publish => "Você já mandou publicar. Falta o computador fazer.",
        RemoteCode.Undo => "Você já mandou desfazer. Falta o computador fazer.",
        _ => Spoken(r.Note),
    };

    private static string Spoken(string note) => SpeechText.Clean(note.ReplaceLineEndings("\n").Split("\n\n- ")[0]);
}

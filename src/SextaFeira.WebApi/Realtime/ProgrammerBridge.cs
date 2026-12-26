using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.SignalR;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Tools;

namespace SextaFeira.WebApi.Realtime;

/// <summary>
/// Liga os pedidos de código ao ajudante que roda no computador da pessoa. O servidor atende a rede local sem senha; por
/// isso, quem pede precisa ter a mesma chave do ajudante, que só ele entrega ao navegador.
/// </summary>
public sealed class ProgrammerBridge(IHubContext<CompanionHub> companions, IHubContext<AssistantHub> screens) : IProgrammerBridge, IComputerBridge, IRemoteProgrammer, IPageWindow
{
    private sealed record Link(string ConnectionId, CompanionHello Hello)
    {
        public PageView? Page { get; init; }
    }

    /// <param name="Offer">Resultado sobre o qual ela pergunta o que fazer.</param>
    public sealed record News(string Text, string? DeviceId, CodeResult? Offer);

    private readonly ConcurrentDictionary<string, Link> _links = new();
    private string? _active, _askedFrom; // _active: o ajudante do aparelho que falou por último

    private readonly ConcurrentDictionary<string, string?> _making = new(); // pedido de documento → aparelho que pediu

    public ConcurrentQueue<News> ToTell { get; } = new();
    /// <summary>Documentos prontos que ainda vão para o Google Drive.</summary>
    public ConcurrentQueue<(MadeResult Result, string? DeviceId)> ToDrive { get; } = new();

    public static string Screens(string key) => "ajudante:" + key;

    // ── Do lado dela ─────────────────────────────────────────────────────────

    private CompanionHello? Current => _active is { } id && _links.TryGetValue(id, out var link) ? link.Hello : _links.Values.FirstOrDefault()?.Hello;
    public bool Connected => !_links.IsEmpty;
    public IReadOnlyList<Programmer> Programmers => Current?.Programmers ?? [];
    public CodeResult? Last => Current?.Last;
    public string? Phase => Current?.Phase;

    private Link? Find(string? key) => key == null ? null : _links.Values.FirstOrDefault(l =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(l.Hello.Key), Encoding.UTF8.GetBytes(key)));

    public string? Refuse(string? key)
    {
        // Um ajudante estranho na rede não toma o lugar do da pessoa: vale o que tem a chave de quem está falando.
        if (Find(key) is { } mine) { _active = mine.ConnectionId; return null; }
        return !Connected ? "Para mexer no código eu preciso do ajudante aberto no computador. Na pasta do projeto, rode o arquivo ajudante e me pede de novo."
            : "Por segurança, só mudo o código a pedido de um aparelho liberado pelo ajudante. Abra o ajudante com a opção parear e use o navegador que ele abrir.";
    }

    public string? RefuseComputer(string? key) => Refuse(key) == null ? null
        : !Connected ? "Para mexer no seu computador eu preciso do ajudante aberto nele. Na pasta do projeto, rode o arquivo ajudante e me pede de novo."
            : "Por segurança, só mexo no computador a pedido de um aparelho liberado pelo ajudante. Abra o ajudante com a opção parear e use o navegador que ele abrir.";

    public Task<CompanionReply> ComputerAsync(string? key, ComputerOrder order, CancellationToken ct) => OrderAsync(key, "computer", order, ct, RefuseComputer(key), TimeSpan.FromSeconds(30));

    // ── A janela de navegador ────────────────────────────────────────────────

    public bool IsOpen => _links.Values.Any(l => l.Page?.Open == true);
    string? IPageWindow.Refuse(string? key) => RefuseComputer(key);

    public async Task<PageReply> DoAsync(string? key, PageOrder order, CancellationToken ct)
    {
        if (RefuseComputer(key) is { } no) return new(false, no);
        var link = Find(key)!;
        if (!link.Hello.Pages) return new(false, "Este computador não tem um navegador que eu possa mostrar aqui.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try { return await companions.Clients.Client(link.ConnectionId).InvokeAsync<PageReply>("page", order, limit.Token); }
        catch (Exception ex) when (ex is IOException or HubException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return new(false, "O ajudante não respondeu. Confere se a janela dele continua aberta.");
        }
    }

    /// <summary>Toque, roda e teclado da pessoa. Só de um aparelho com a chave, e só com a janela aberta. Nada é gravado.</summary>
    public Task InputAsync(string? key, PageInput input) => Watching(key) is { } link && input.Text.Length <= 5000 ? companions.Clients.Client(link.ConnectionId).SendAsync("pageInput", input) : Task.CompletedTask;
    public Task PlaceAsync(string? key, double width, double height) => Watching(key) is { } link ? companions.Clients.Client(link.ConnectionId).SendAsync("pagePlace", width, height) : Task.CompletedTask;
    private Link? Watching(string? key) => Find(key) is { Page.Open: true } link ? link : null;
    public PageView PageOf(string key) => Find(key)?.Page ?? new(false);

    public Task PageChangedAsync(string connectionId, PageView view)
    {
        if (!_links.TryGetValue(connectionId, out var link)) return Task.CompletedTask;
        _links[connectionId] = link with { Page = view };
        return screens.Clients.Group(Screens(link.Hello.Key)).SendAsync("pageView", view);
    }

    public Task FrameAsync(string connectionId, string jpeg) => _links.TryGetValue(connectionId, out var link) ? screens.Clients.Group(Screens(link.Hello.Key)).SendAsync("pageFrame", jpeg) : Task.CompletedTask;

    public async Task<CompanionReply> MakeAsync(string? key, string? deviceId, MakeJob job, CancellationToken ct)
    {
        _making[job.Id] = deviceId; // antes de pedir: uma falha rápida pode voltar primeiro que a resposta
        var reply = await OrderAsync(key, "make", job, ct, RefuseComputer(key), TimeSpan.FromSeconds(30));
        if (!reply.Ok) _making.TryRemove(job.Id, out _);
        return reply;
    }

    public void ShowSetup() { if (Current is { } c) _ = screens.Clients.Group(Screens(c.Key)).SendAsync("programmer", View(c.Key, setup: true)); }

    public async Task<CompanionReply> StartAsync(string? key, string? deviceId, string programmer, string request, IReadOnlyList<string> forbidden, CancellationToken ct)
    {
        _askedFrom = deviceId;
        return await OrderAsync(key, "start", new CodeJob(Guid.NewGuid().ToString("N")[..8], programmer, request, forbidden), ct);
    }

    public Task<CompanionReply> UndoAsync(string? key, CancellationToken ct) => OrderAsync(key, "undo", null, ct);
    public Task<CompanionReply> SaveAsync(string? key, CancellationToken ct) => OrderAsync(key, "save", null, ct);
    public Task<CompanionReply> ApplyAsync(string? key, CancellationToken ct) => OrderAsync(key, "apply", null, ct);

    public Task<CompanionReply> ActAsync(string? key, string action) => action switch
    {
        "undo" or "save" or "apply" => OrderAsync(key, action, null, CancellationToken.None),
        _ when action.StartsWith("login:", StringComparison.Ordinal) => OrderAsync(key, "login", action[6..], CancellationToken.None),
        _ => Task.FromResult(new CompanionReply(false, "Não conheço essa ação.")),
    };

    private async Task<CompanionReply> OrderAsync(string? key, string order, object? argument, CancellationToken ct, string? refused = null, TimeSpan? time = null)
    {
        if ((refused ?? Refuse(key)) is { } no) return new(false, no);
        return await SendAsync(Find(key)!.ConnectionId, order, argument, ct, time);
    }

    private async Task<CompanionReply> SendAsync(string connection, string order, object? argument, CancellationToken ct, TimeSpan? time = null)
    {
        var client = companions.Clients.Client(connection);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(time ?? TimeSpan.FromMinutes(3));
        try { return argument == null ? await client.InvokeAsync<CompanionReply>(order, limit.Token) : await client.InvokeAsync<CompanionReply>(order, argument, limit.Token); }
        catch (Exception ex) when (ex is IOException or HubException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return new(false, "O ajudante não respondeu. Confere se a janela dele continua aberta.");
        }
    }

    // ── Pedidos do celular, pelo GitHub ──────────────────────────────────────
    // Quem prova que é a pessoa é a conta do GitHub, não a chave. Dois ajudantes no mesmo repositório: nenhum atende.

    private readonly ConcurrentDictionary<string, string> _remote = new(); // trabalho → ajudante que o recebeu
    private Link? Serving(string repository) => _links.Values.Where(l => string.Equals(l.Hello.Repository, repository, StringComparison.OrdinalIgnoreCase)).ToList() is [var only] ? only : null;

    public bool Serves(string repository) => Serving(repository) != null;

    public async Task<CompanionReply> StartRemoteAsync(string repository, CodeJob job, CancellationToken ct)
    {
        if (Serving(repository) is not { } link) return new(false, "O ajudante não está aberto no computador.");
        _remote[job.Id] = link.ConnectionId;
        return await SendAsync(link.ConnectionId, "start", job, ct);
    }

    public async Task<CompanionReply> OrderRemoteAsync(string repository, string order, string? job, CancellationToken ct) => Serving(repository) is not { } link ? new(false, "O ajudante não está aberto no computador.")
        : order is "publish" or "undo" or "apply" ? await SendAsync(link.ConnectionId, order, job, ct) : new(false, "Não conheço essa ação.");

    // ── Do lado do ajudante ──────────────────────────────────────────────────

    public Task HelloAsync(string connectionId, CompanionHello hello)
    {
        _links[connectionId] = new(connectionId, hello);
        _active ??= connectionId;
        return RefreshAsync(hello.Key);
    }

    public async Task GoneAsync(string connectionId)
    {
        if (!_links.TryRemove(connectionId, out var link)) return;
        if (_active == connectionId) _active = null;
        if (link.Page?.Open == true) await screens.Clients.Group(Screens(link.Hello.Key)).SendAsync("pageView", new PageView(false));
        await RefreshAsync(link.Hello.Key);
    }

    public async Task UpdateAsync(string connectionId, Func<CompanionHello, CompanionHello> change)
    {
        if (!_links.TryGetValue(connectionId, out var link)) return;
        _links[connectionId] = link with { Hello = change(link.Hello) };
        await RefreshAsync(link.Hello.Key);
    }

    public void Finished(string connectionId, CodeResult result)
    {
        if (_remote.TryRemove(result.JobId, out _)) return; // a resposta volta para o celular
        if (_links.TryGetValue(connectionId, out var link))
            ToTell.Enqueue(new(ProgrammerTools.Report(result, link.Hello.Programmers), _askedFrom, result));
    }

    /// <summary>Só aceita o que foi pedido: um ajudante qualquer da rede não anuncia nem manda arquivos por conta própria.</summary>
    public void Made(MadeResult result)
    {
        if (!_making.TryRemove(result.Id, out var device)) return;
        if (result.Content != null) ToDrive.Enqueue((result, device)); else ToTell.Enqueue(new(result.Text, device, null));
    }

    public void Notice(string connectionId, string text)
    {
        if (!_links.TryGetValue(connectionId, out var link)) return;
        var open = link.Hello.Last is { Applied: true, Pending: > 0 } last ? last : null;
        ToTell.Enqueue(new(open == null ? text : $"{text} Se gostou, eu salvo no GitHub. Se não, eu desfaço.", _askedFrom, open));
    }

    private Task RefreshAsync(string key) => screens.Clients.Group(Screens(key)).SendAsync("programmer", View(key));

    /// <summary>O que o cartão mostra. Nunca inclui a chave.</summary>
    public object View(string key, bool setup = false) => Find(key) is { Hello: var h }
        ? new { connected = true, programmers = h.Programmers, phase = h.Phase, result = h.Last, setup }
        : new { connected = false, programmers = Array.Empty<Programmer>(), phase = (string?)null, result = (CodeResult?)null, setup };
}

/// <summary>Canal do ajudante. É ele quem se conecta aqui; o computador não abre porta nenhuma.</summary>
public sealed class CompanionHub(ProgrammerBridge bridge) : Hub
{
    public Task Hello(CompanionHello hello)
    {
        if (hello.Key.Length is < 32 or > 128) throw new HubException("Chave inválida.");
        return bridge.HelloAsync(Context.ConnectionId, hello);
    }

    public Task Phase(string phase) => bridge.UpdateAsync(Context.ConnectionId, h => h with { Phase = phase.Length == 0 ? null : phase });
    public Task Programmers(IReadOnlyList<Programmer> programmers) => bridge.UpdateAsync(Context.ConnectionId, h => h with { Programmers = programmers });
    public Task Changed(CodeResult result) => bridge.UpdateAsync(Context.ConnectionId, h => h with { Last = result });
    public async Task Finished(CodeResult result) { await bridge.UpdateAsync(Context.ConnectionId, h => h with { Last = result, Phase = null }); bridge.Finished(Context.ConnectionId, result); }
    public void Made(MadeResult result) => bridge.Made(result);
    public Task Page(PageView view) => bridge.PageChangedAsync(Context.ConnectionId, view);
    public Task PageFrame(string jpeg) => bridge.FrameAsync(Context.ConnectionId, jpeg);
    public void Notice(string text) => bridge.Notice(Context.ConnectionId, text);
    public override Task OnDisconnectedAsync(Exception? exception) => bridge.GoneAsync(Context.ConnectionId);
}

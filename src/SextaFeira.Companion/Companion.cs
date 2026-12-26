using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR.Client;
using SextaFeira.Application.Agent.Pages;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Companion;

/// <summary>
/// A ponte: é o ajudante que se conecta à Sexta-Feira, nunca o contrário, então nenhuma porta se abre neste computador.
/// Aceita só estas ordens, e um trabalho por vez.
/// </summary>
public sealed class Companion(Uri server, string key, JobRunner runner, IReadOnlyList<IProgrammerCli> programmers, Updater updater, Desk desk, Places places, SkillShelf skills, Action<string> log, PageBrowser? browser = null) : IAsyncDisposable
{
    private readonly HubConnection _hub = new HubConnectionBuilder().WithUrl(new Uri(server, "/hubs/companion")).Build();
    private readonly Channel<(string Method, object Argument)> _outbox = Channel.CreateUnbounded<(string, object)>();
    private readonly SemaphoreSlim _busy = new(1, 1), _making = new(1, 1); // escrever um documento não atrapalha uma mudança no código
    private IReadOnlyList<Programmer> _known = [];
    private CancellationTokenSource? _job;
    private string? _repository;

    public async Task RunAsync(Func<Task> connected, CancellationToken ct)
    {
        runner.PhaseChanged += phase => { if (phase != null) { log(phase); Tell("Phase", phase); } }; // o fim vai junto com o resultado
        _hub.On<CodeJob, CompanionReply>("start", job => Task.FromResult(Start(job, ct)));
        _hub.On<CompanionReply>("undo", () => UndoAsync(ct));
        _hub.On<CompanionReply>("save", () => AloneAsync(() => runner.SaveAsync(ct)));
        _hub.On<string, CompanionReply>("publish", id => AloneAsync(() => runner.PublishAsync(id, ct)));
        _hub.On<CompanionReply>("apply", () => ApplyAsync(ct));
        _hub.On<string, CompanionReply>("login", id => Task.FromResult(Login(id, ct)));

        var maker = new Maker(programmers, () => _known, places, desk, skills);
        _hub.On<ComputerOrder, CompanionReply>("computer", order => ComputerAsync(order, ct));
        if (browser != null)
        {
            var page = new PageDriver(browser);
            desk.Window = async (url, stop) => (await PageAsync(page, new(PageActions.Open, url), stop)).Ok;
            _hub.On<PageOrder, PageReply>("page", order => PageAsync(page, order, ct));
            _hub.On<PageInput>("pageInput", browser.InputAsync);
            _hub.On<double, double>("pagePlace", (width, height) => browser.Place(0, 0, width, height));
            browser.Changed += view => Tell("Page", view);
            // Espera a entrega antes da próxima: numa rede lenta a imagem pula quadros em vez de atrasar.
            browser.Frame = jpeg => _hub.State == HubConnectionState.Connected ? _hub.InvokeAsync("PageFrame", jpeg, ct) : Task.CompletedTask;
        }
        _hub.On<MakeJob, CompanionReply>("make", job => Task.FromResult(Make(maker, job, ct)));

        _known = await CheckAsync(ct);
        _repository = await runner.RepositoryAsync(ct);
        _ = desk.AppsAsync(ct); // a primeira lista de programas demora: já fica pronta
        foreach (var p in _known) log($"{p.Name}: {(p.State == Programmer.Ready ? "pronto" : p.State == Programmer.SignIn ? "falta entrar na conta" : "não instalado")}");
        var (first, waiting) = (true, false);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_hub.State == HubConnectionState.Disconnected)
                {
                    await _hub.StartAsync(ct);
                    await HelloAsync(ct);
                    if (browser is { View.Open: true }) Tell("Page", browser.View);
                    log("Conectado à Sexta-Feira.");
                    waiting = false;
                    if (first) { first = false; await connected(); }
                }
                using var turn = CancellationTokenSource.CreateLinkedTokenSource(ct);
                turn.CancelAfter(TimeSpan.FromSeconds(1));
                await _outbox.Reader.WaitToReadAsync(turn.Token);
                // Só sai da fila depois de entregue: ela pode estar reiniciando justo agora.
                while (_outbox.Reader.TryPeek(out var next)) { await _hub.InvokeAsync(next.Method, next.Argument, ct); _outbox.Reader.TryRead(out _); }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or InvalidOperationException or IOException or Microsoft.AspNetCore.SignalR.HubException)
            {
                if (!waiting) { waiting = true; log($"Esperando a Sexta-Feira em {server}..."); }
                await Task.Delay(2000, ct);
            }
        }
    }

    private Task HelloAsync(CancellationToken ct) => _hub.InvokeAsync("Hello", new CompanionHello(key, Environment.MachineName, _known, runner.Last?.Result, runner.Phase, _repository, browser != null), ct);

    private async Task<IReadOnlyList<Programmer>> CheckAsync(CancellationToken ct) => await Task.WhenAll(programmers.Select(p => p.CheckAsync(ct)));

    private CompanionReply Start(CodeJob job, CancellationToken stop)
    {
        if (programmers.All(p => p.Id != job.Programmer)) return new(false, "Não conheço esse programador.");
        if (!_busy.Wait(0)) return new(false, "Já estou com outra mudança em andamento.");
        log($"Pedido para {job.Programmer}: {job.Request}");
        _job = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var token = _job.Token;
        _ = Task.Run(async () =>
        {
            try { Tell("Finished", await runner.RunAsync(job, token)); log("Pronto."); }
            catch (Exception ex) { log($"Falha: {ex.Message}"); Tell("Phase", ""); Tell("Notice", "Algo deu errado no ajudante, e não consegui terminar a mudança. Dá uma olhada no código antes de continuar."); }
            finally { _busy.Release(); }
        }, CancellationToken.None);
        return new(true, "");
    }

    private async Task<CompanionReply> ComputerAsync(ComputerOrder order, CancellationToken ct)
    {
        log($"{order.Action}: {order.What}{(order.Place.Length > 0 ? $" ({order.Place})" : "")}");
        try { return await desk.RunAsync(order, ct); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            log($"Falha: {ex.Message}");
            return new(false, "O computador não deixou eu fazer isso.");
        }
    }

    private async Task<PageReply> PageAsync(PageDriver page, PageOrder order, CancellationToken ct)
    {
        log($"página: {order.Action}"); // o que a pessoa escreve nela não aparece aqui
        try { return await page.DoAsync(order, ct); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or System.Net.WebSockets.WebSocketException or HttpRequestException or TimeoutException or InvalidOperationException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            log($"Falha: {ex.Message}");
            return new(false, "O navegador do computador não respondeu.");
        }
    }

    private CompanionReply Make(Maker maker, MakeJob job, CancellationToken stop)
    {
        if (job.Kind is not (MakeJob.Document or MakeJob.Image) || !MakeJob.Formats.Contains(job.Format)) return new(false, "Não conheço esse tipo de arquivo.");
        if (maker.Choose(job) is not { } writer)
            return new(false, job.Kind == MakeJob.Image ? "Para gerar imagens eu uso o Gemini, pelo Antigravity. Abra a janela de serviços e entre na sua conta." : "Para escrever documentos eu preciso do Claude ou do Gemini. Abra a janela de serviços e entre na sua conta.");
        if (!job.ToDrive && places.Find(job.Place) is null) return new(false, $"Não achei a pasta {job.Place}. Posso salvar em Documentos, Downloads, Imagens ou na Área de Trabalho.");
        if (!_making.Wait(0)) return new(false, "Ainda estou terminando o pedido anterior. Já te aviso.");
        log($"{job.Kind} ({writer.Name}): {job.Request}");
        _ = Task.Run(async () =>
        {
            MadeResult result;
            try { result = await maker.RunAsync(job, stop); }
            catch (Exception ex) { log($"Falha: {ex.Message}"); result = new(job.Id, false, "Algo deu errado no ajudante, e não consegui terminar."); }
            finally { _making.Release(); }
            log(result.Ok ? $"Pronto. {result.Path}" : result.Text);
            Tell("Made", result);
        }, CancellationToken.None);
        return new(true, job.Kind == MakeJob.Image ? $"Vou pedir ao {(writer.Id == "antigravity" ? "Gemini" : writer.Name)}. Leva cerca de um minuto, e eu te aviso." : $"Combinado, vou preparar com o {(writer.Id == "antigravity" ? "Gemini" : writer.Name)}. Leva um ou dois minutos, e eu te aviso.");
    }

    private async Task<CompanionReply> UndoAsync(CancellationToken ct)
    {
        if (runner.Phase != null && _job is { } job) { await job.CancelAsync(); return new(true, "Parando. Vou deixar o código como estava."); }
        var applied = runner.Last?.Open().FirstOrDefault()?.Result.Applied == true;
        var reply = await AloneAsync(() => runner.UndoAsync(ct));
        if (!reply.Ok || !applied) return reply;
        await ApplyAsync(ct, mark: runner.Last?.Open().Any() == true);
        return new(true, $"{reply.Text} Agora estou voltando para a versão anterior. Já volto.");
    }

    /// <summary>Responde na hora e trabalha depois: ela vai sair do ar no meio.</summary>
    private async Task<CompanionReply> ApplyAsync(CancellationToken ct, bool mark = true)
    {
        if (!await updater.UsesDockerAsync(ct)) return new(false, "A mudança já está no código, mas eu não estou rodando no Docker. Me feche e abra de novo para usar a versão nova.");
        if (!_busy.Wait(0)) return new(false, "Já estou com outra coisa em andamento.");
        _ = Task.Run(async () =>
        {
            try
            {
                log("Montando a versão nova...");
                var reply = await updater.ApplyAsync(ct);
                if (reply.Ok && mark) { runner.MarkApplied(); TellLast(); }
                log(reply.Text);
                var web = runner.Last?.Result.Files.Any(f => f.Path.Contains("SextaFeira.Web/")) == true;
                Tell("Notice", reply.Ok && web ? $"{reply.Text} Recarregue a página para ver a tela nova." : reply.Text);
            }
            catch (Exception ex) { log($"Falha: {ex.Message}"); Tell("Notice", "Não consegui trocar de versão."); }
            finally { _busy.Release(); }
        }, CancellationToken.None);
        return new(true, "Combinado. Vou montar a versão nova, fico fora do ar por um instante e já volto.");
    }

    private CompanionReply Login(string id, CancellationToken ct)
    {
        if (programmers.FirstOrDefault(p => p.Id == id) is not { } cli) return new(false, "Não conheço esse programador.");
        _ = Task.Run(async () =>
        {
            try { await cli.LoginAsync(ct); } catch (Exception ex) { log($"Login: {ex.Message}"); }
            _known = await CheckAsync(ct);
            Tell("Programmers", _known);
        }, CancellationToken.None);
        return new(true, $"Abri a página do {cli.Name}. É só entrar na sua conta.");
    }

    private async Task<CompanionReply> AloneAsync(Func<Task<CompanionReply>> work)
    {
        if (!_busy.Wait(0)) return new(false, "Já estou com outra mudança em andamento.");
        try { var reply = await work(); TellLast(); return reply; }
        catch (InvalidOperationException ex) { log(ex.Message); return new(false, "O Git recusou essa operação."); }
        finally { _busy.Release(); }
    }

    private void TellLast() { if (runner.Last is { } last) Tell("Changed", last.Result); }
    private void Tell(string method, object argument) => _outbox.Writer.TryWrite((method, argument));

    public ValueTask DisposeAsync() => _hub.DisposeAsync();
}

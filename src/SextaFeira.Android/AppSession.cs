using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Android;

/// <summary>O que só o aparelho sabe fazer. Separado para a sessão ser testada no computador.</summary>
public interface IPhone
{
    string Version { get; }
    string Name { get; }
    string UpdateFolder { get; }
    bool UnmeteredNetwork { get; }
    long FreeDisk { get; }
    long FreeMemoryMb { get; }
    long MemoryOfMb(int? process);
    void KeepAwake(bool on);
    void Copy(string text);
    void Open(string url);
    void Install(string package);
}

/// <summary>
/// Atende a tela no lugar do servidor da web: mesmos nomes de eventos e de pedidos, com o cérebro no próprio aparelho.
/// </summary>
public sealed class AppSession : IDisposable
{
    private static readonly CultureInfo Br = new("pt-BR");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string Device = "este-celular";

    /// <summary>O que a página pode carregar: só ela mesma e as fontes.</summary>
    public const string PagePolicy = "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; font-src https://fonts.gstatic.com; img-src 'self' data: blob:; connect-src 'self'";

    private readonly Brain _brain;
    private readonly IPhone _phone;
    private readonly Action<string> _send;
    private readonly CancellationTokenSource _life = new();
    private readonly SemaphoreSlim _oneTurn = new(1, 1);
    private readonly StringBuilder _report = new();
    private readonly List<EngineSpeed> _speeds = [];
    private Conversation _conversation = FileConversationStore.CreateNew();
    private CancellationTokenSource? _turn;
    private Task _ahead = Task.CompletedTask;
    private AppModelState _model = new("loading", 0, Brain.Model.Size, 0, null);
    private AppUpdateState _update = new("none", "", 0, 0, null, null);
    private AppRelease? _release;
    private DateTime _checkedUpdateUtc;
    private int _busyModel, _busyUpdate;

    private sealed record AppModelState(string Phase, long Done, long Total, double Speed, string? Message);
    private sealed record AppUpdateState(string Phase, string Version, long Size, long Done, string? Notes, string? Message);

    /// <param name="send">Entrega um texto JSON à tela.</param>
    public AppSession(Brain brain, IPhone phone, Action<string> send)
    {
        (_brain, _phone, _send) = (brain, phone, send);
        _brain.Measured += s => { lock (_speeds) _speeds.Add(s); };
        _report.AppendLine($"Sexta-feira {phone.Version}, {phone.Name}; núcleos: {brain.Cores.Threads} (máscara {brain.Cores.Mask}); modelo {Brain.Model.Name}");
    }

    public void Start()
    {
        if (_brain.ModelReady) _ = LoadAsync();
        else AskToDownload(null);
        _ = CheckUpdateAsync(quiet: true);
    }

    /// <summary>O aplicativo voltou para a frente: procura versão nova de tempos em tempos.</summary>
    public void Resumed() { if (DateTime.UtcNow - _checkedUpdateUtc > TimeSpan.FromHours(4)) _ = CheckUpdateAsync(quiet: true); }

    // ── Canal com a tela ──────────────────────────────────────

    private void Emit(string name, object? data) => _send(JsonSerializer.Serialize(new { @event = name, data }, Json));

    /// <summary>Um pedido da tela: {"id":1,"method":"SendText","args":["oi"]}.</summary>
    public async Task ReceiveAsync(string message)
    {
        using var doc = JsonDocument.Parse(message);
        var id = doc.RootElement.GetProperty("id").GetInt32();
        try
        {
            // Copia os textos já: a resposta roda depois, quando o pedido original não existe mais.
            var args = doc.RootElement.GetProperty("args").EnumerateArray().Select(a => a.ValueKind == JsonValueKind.String ? a.GetString()! : "").ToArray();
            var data = await HandleAsync(doc.RootElement.GetProperty("method").GetString()!, i => i < args.Length ? args[i] : "");
            _send(JsonSerializer.Serialize(new { id, data }, Json));
        }
        catch (Exception ex) { _send(JsonSerializer.Serialize(new { id, error = ex.Message }, Json)); }
    }

    private async Task<object?> HandleAsync(string method, Func<int, string> arg)
    {
        switch (method)
        {
            case "Register":
                ShowConversation();
                Emit("devices", new[] { new { deviceId = Device, name = _phone.Name, kind = "phone", micActive = false } });
                Emit("appModel", _model);
                Emit("appUpdate", _update);
                return null;
            case "SendText": _ = Task.Run(() => TurnAsync(arg(0))); return null;
            case "Interrupt": _turn?.Cancel(); return null;
            case "NewConversation": _turn?.Cancel(); Switch(FileConversationStore.CreateNew()); return null;
            case "OpenConversation":
                if (_brain.Conversations.Load(arg(0)) is not { } saved) return false;
                _turn?.Cancel();
                Switch(saved);
                return true;
            case "DownloadModel": _ = Task.Run(DownloadModelAsync); return null;
            case "LoadModel": _ = Task.Run(LoadAsync); return null;
            case "CheckUpdate": return await CheckUpdateAsync(quiet: false);
            case "DownloadUpdate": _ = Task.Run(DownloadUpdateAsync); return null;
            case "InstallUpdate": InstallUpdate(); return null;
            case "CopyReport": _phone.Copy(Report()); return "Medidas copiadas. As conversas não vão junto.";
            case "AppInfo": return new { version = _phone.Version, model = Brain.Model.Name, userName = _brain.Settings.Current.UserName };
            case "SaveName":
                var settings = JsonSettingsStore.Clone(_brain.Settings.Current);
                settings.UserName = arg(0).Trim() is { Length: <= 40 } name ? name : arg(0).Trim()[..40];
                await _brain.Settings.SaveAsync(settings, _life.Token);
                return "Salvo.";
            case "Api": return Api(arg(0), arg(1));
            default: return null; // o que é só da web: microfone, ajudante, localização do navegador
        }
    }

    private object Api(string verb, string path) => (verb, path) switch
    {
        ("GET", "/api/conversations") => new { status = 200, body = (object)new { items = _brain.Conversations.List() } },
        _ => new { status = 404, body = (object)new { error = "Isto ainda não existe no aplicativo." } },
    };

    // ── Conversa ──────────────────────────────────────────────

    private void Switch(Conversation conversation) { _conversation = conversation; ShowConversation(); }

    private void ShowConversation() => Emit("conversation", new
    {
        id = _conversation.Id, title = _conversation.Title,
        messages = _conversation.All().Where(m => m.Role is Roles.User or Roles.Assistant && m.Content.Length > 0).Select(m => new { role = m.Role, text = m.Content }),
    });

    private async Task TurnAsync(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        if (_model.Phase is not ("ready" or "reading")) { Emit("notice", "O modelo ainda não está pronto."); return; }

        _turn?.Cancel(); // uma fala nova toma o lugar da resposta em andamento
        await _oneTurn.WaitAsync(_life.Token);
        var turnId = Guid.NewGuid().ToString("N")[..8];
        var conversation = _conversation;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        _turn = cts;
        var used = new List<string>();
        try
        {
            Emit("transcript", new { deviceId = Device, deviceName = "", text, accepted = true });
            Emit("state", new { state = "THINKING", detail = _model.Phase == "reading" ? "Terminando de ler as instruções..." : "Pensando...", deviceId = Device });
            try { await _ahead.WaitAsync(cts.Token); } catch (Exception) when (!cts.IsCancellationRequested) { }
            lock (_speeds) _speeds.Clear();
            var watch = Stopwatch.StartNew();
            var first = -1.0;
            await foreach (var e in _brain.AskAsync(conversation, text, cts.Token))
                switch (e)
                {
                    case AgentStatus s: Emit("state", new { state = s.State, detail = s.Detail, deviceId = Device }); break;
                    case AgentTextDelta d:
                        if (first < 0) first = watch.Elapsed.TotalSeconds;
                        Emit("assistantDelta", new { turnId, text = d.Text });
                        break;
                    case AgentToolStarted t: used.Add(t.Name); break;
                    case AgentToolFinished t:
                        Emit("tool", new { turnId, name = t.Name, label = ConversationAgent.Working(t.Name).TrimEnd('.'), phase = "end", ok = t.Success, preview = t.Preview, ms = t.ElapsedMs });
                        break;
                    case AgentApprovalRequested a:
                        Emit("approval", new { a.Request.Action, a.Request.Details, choices = a.Request.Choice?.Options.Select(o => o.Label) });
                        break;
                    case AgentShow show:
                        _phone.Open(show.Url);
                        Emit("page", new { url = show.Url, title = show.Title, opened = true });
                        break;
                    case AgentIgnored: Emit("notForMe", new { turnId, text, targetDeviceId = Device }); break;
                    case AgentTurnCompleted done:
                        Emit("assistantDone", new { turnId, text = done.Text, engine = "celular", model = done.Model, ttftMs = done.TimeToFirstTokenMs, totalMs = Math.Round(watch.Elapsed.TotalMilliseconds), targetDeviceId = Device, audioCount = 0 });
                        break;
                }
            _brain.Conversations.Save(conversation);
            Measure(first, watch.Elapsed, used);
            _ahead = Task.Run(async () => { try { await _brain.ReadAheadAsync(conversation, _life.Token); } catch (Exception) { } });
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException)
            {
                Note("responder", ex);
                Emit("notice", _brain.ServerProcess == null ? "O motor fechou, talvez por falta de memória. Vou carregar de novo." : "Deu um erro ao responder. Tente outra vez.");
                if (_brain.ServerProcess == null) _ = Task.Run(LoadAsync);
            }
            Emit("assistantDone", new { turnId, text = "", cancelled = true, targetDeviceId = Device, audioCount = 0 });
        }
        finally
        {
            if (_turn == cts) _turn = null;
            _oneTurn.Release();
        }
    }

    // ── Modelo ────────────────────────────────────────────────

    private void Model(string phase, string? message = null, long? done = null, double speed = 0) =>
        Emit("appModel", _model = new(phase, done ?? ModelDownloader.Downloaded(Brain.Model, _brain.ModelFolder), Brain.Model.Size, speed, message));

    private void AskToDownload(string? problem) => Model("missing", problem);

    private async Task DownloadModelAsync()
    {
        if (Interlocked.Exchange(ref _busyModel, 1) == 1) return;
        try
        {
            var missing = Brain.Model.Size - ModelDownloader.Downloaded(Brain.Model, _brain.ModelFolder);
            if (_phone.FreeDisk < missing + 300_000_000) { AskToDownload($"Falta espaço: libere {(missing + 300_000_000 - _phone.FreeDisk) / 1e9:0.0} GB."); return; }
            _phone.KeepAwake(true);
            Model("downloading");
            var (watch, first) = (Stopwatch.StartNew(), -1L);
            await _brain.DownloadAsync(new Direct(done =>
            {
                if (first < 0) first = done;
                Model(done >= Brain.Model.Size ? "checking" : "downloading", done: done, speed: (done - first) / Math.Max(1, watch.Elapsed.TotalSeconds));
            }), _life.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { Note("baixar o modelo", ex); AskToDownload(Plain(ex)); return; }
        finally { _phone.KeepAwake(false); _busyModel = 0; }
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (Interlocked.Exchange(ref _busyModel, 1) == 1) return;
        try
        {
            Model("loading");
            var (watch, before) = (Stopwatch.StartNew(), _phone.FreeMemoryMb);
            await _brain.StartAsync(_life.Token);
            _report.AppendLine($"carregar: {Seconds(_brain.LoadTime)}; memória livre: {before} MB antes, {_phone.FreeMemoryMb} MB depois; motor {_phone.MemoryOfMb(_brain.ServerProcess)} MB");
            Model("reading", "Lendo as instruções. É só na abertura; já pode escrever.");
            _ahead = _brain.ReadAheadAsync(_conversation, _life.Token);
            await _ahead;
            _report.AppendLine($"ler as instruções: {Seconds(watch.Elapsed - _brain.LoadTime)}");
            Model("ready", "Pronta. O modelo roda neste celular.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Note("carregar o modelo", ex); Model("error", "Toque em \"Copiar medidas\" e me mande o texto: ele diz o motivo."); }
        finally { _busyModel = 0; }
    }

    // ── Atualização ───────────────────────────────────────────

    private void Update(string phase, string? message = null, long done = 0) =>
        Emit("appUpdate", _update = new(phase, _release?.Version.ToString() ?? "", _release?.Package.Size ?? 0, done, _release?.Notes, message));

    private async Task<string> CheckUpdateAsync(bool quiet)
    {
        if (_update.Phase is "downloading" or "installing") return "A atualização já está em andamento.";
        try
        {
            _checkedUpdateUtc = DateTime.UtcNow;
            _release = await new AppReleases(_brain.Http).NewerThanAsync(Version.Parse(_phone.Version), _life.Token);
            RemoveOldPackages();
            if (_release == null) { Update("none"); return "Você já está na versão mais nova."; }
            if (ModelDownloader.IsReady(_release.Package, _phone.UpdateFolder)) Update("ready");
            else if (_phone.UnmeteredNetwork) _ = Task.Run(DownloadUpdateAsync); // no Wi-Fi baixa sozinha; nos dados móveis, pergunta
            else Update("available");
            return $"Tem a versão {_release.Version}.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!quiet) return "Não consegui falar com o GitHub agora.";
            _checkedUpdateUtc = default; // tenta de novo na próxima vez que o aplicativo abrir
            return "";
        }
    }

    private async Task DownloadUpdateAsync()
    {
        if (_release is not { } release || Interlocked.Exchange(ref _busyUpdate, 1) == 1) return;
        try
        {
            Update("downloading");
            await new ModelDownloader(_brain.Http).EnsureAsync(release.Package, _phone.UpdateFolder, new Direct(done => Update("downloading", done: done)), _life.Token);
            Update("ready");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Note("baixar a atualização", ex); Update("error", Plain(ex)); }
        finally { _busyUpdate = 0; }
    }

    private void InstallUpdate()
    {
        if (_release == null || !ModelDownloader.IsReady(_release.Package, _phone.UpdateFolder)) return;
        Update("installing");
        try { _phone.Install(ModelDownloader.PathOf(_release.Package, _phone.UpdateFolder)); }
        catch (Exception ex) { Note("instalar", ex); InstallFailed("O Android não deixou instalar."); }
    }

    /// <summary>A pessoa desistiu na janela do Android, ou ele recusou.</summary>
    public void InstallFailed(string why)
    {
        _report.AppendLine($"instalação: {why}");
        Update("ready", why);
        Emit("notice", why);
    }

    private void RemoveOldPackages()
    {
        if (!Directory.Exists(_phone.UpdateFolder)) return;
        foreach (var file in Directory.GetFiles(_phone.UpdateFolder, "SextaFeira-*.apk*").Where(f => _release == null || !Path.GetFileName(f).StartsWith(_release.Package.FileName, StringComparison.Ordinal)))
            File.Delete(file);
    }

    // ── Medidas: nunca o que foi dito ─────────────────────────

    private void Measure(double first, TimeSpan total, List<string> used)
    {
        string speeds;
        lock (_speeds) speeds = string.Join(" + ", _speeds.Select(s => $"leu {s.ReadTokens} a {s.ReadPerSecond.ToString("0", Br)}/s, escreveu {s.WrittenTokens} a {s.WrittenPerSecond.ToString("0.0", Br)}/s"));
        _report.AppendLine($"1ª palavra {first.ToString("0.0", Br)} s, tudo {Seconds(total)}; {(speeds.Length > 0 ? speeds : "sem o modelo")}; motor {_phone.MemoryOfMb(_brain.ServerProcess)} MB, livre {_phone.FreeMemoryMb} MB"
            + (used.Count > 0 ? $" [{string.Join(", ", used)}]" : ""));
    }

    private void Note(string where, Exception ex) => _report.AppendLine($"erro ao {where}: {ex.GetType().Name}: {ex.Message}").AppendLine(_brain.ServerLog);
    public string Report() => _report.ToString();
    private static string Plain(Exception ex) => ex is IOException or InvalidDataException ? ex.Message : "Não consegui baixar. Confira a internet.";
    private static string Seconds(TimeSpan t) => t.TotalSeconds.ToString("0.0", Br) + " s";

    /// <summary>Avisa na hora e na ordem; o Progress do .NET pode entregar fora de ordem.</summary>
    private sealed class Direct(Action<long> report) : IProgress<long> { public void Report(long value) => report(value); }

    public void Dispose() { _life.Cancel(); _brain.Dispose(); }
}

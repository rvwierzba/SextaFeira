using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Realtime;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.Infrastructure.Voice;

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
public sealed class AppSession : IScreens, IDisposable
{
    private static readonly CultureInfo Br = new("pt-BR");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string Screen = "tela"; // só existe uma

    /// <summary>O que a página pode carregar: só ela mesma e as fontes. O detector de voz é WebAssembly.</summary>
    public const string PagePolicy = "default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; font-src https://fonts.gstatic.com; img-src 'self' data: blob:; connect-src 'self'";

    private readonly Brain _brain;
    private readonly IPhone _phone;
    private readonly Action<string> _send;
    private readonly CancellationTokenSource _life = new();
    private readonly AssistantSessionService _talk;
    private readonly StringBuilder _report = new();
    private readonly List<EngineSpeed> _speeds = [];
    private readonly List<string> _used = [];
    private long _asked;
    private TimeSpan? _spoke; // da fala entendida ao primeiro som da resposta
    private AppModelState _speech = new("missing", 0, Brain.SpeechSize, 0, null);
    private AppModelState _extra = new("none", 0, Brain.ExtraSize, 0, null);
    private AppModelState _model = new("loading", 0, Brain.Model.Size, 0, null);
    private AppUpdateState _update = new("none", "", 0, 0, null, null);
    private AppRelease? _release;
    private DateTime _checkedUpdateUtc;
    private int _busyModel, _busyUpdate, _busySpeech, _busyExtra, _vectorStarts, _downloads;
    private bool _mic;

    private sealed record AppModelState(string Phase, long Done, long Total, double Speed, string? Message);
    private sealed record AppUpdateState(string Phase, string Version, long Size, long Done, string? Notes, string? Message);

    /// <param name="send">Entrega um texto JSON à tela.</param>
    public AppSession(Brain brain, IPhone phone, Action<string> send)
    {
        (_brain, _phone, _send) = (brain, phone, send);
        _talk = new(this, () => brain.Agent, brain.Ear, brain.Voice, brain.Settings, brain.Conversations, NullLogger<AssistantSessionService>.Instance,
            open: (_, page) => { phone.Open(page.Url); return Task.FromResult(true); }, resumeLast: false);
        _brain.Measured += s => { lock (_speeds) _speeds.Add(s); };
        _report.AppendLine($"Sexta-feira {phone.Version}, {phone.Name}; núcleos: {brain.Cores.Threads} (máscara {brain.Cores.Mask}); modelo {Brain.Model.Name}");
    }

    public void Start()
    {
        if (_brain.ModelReady) _ = LoadAsync();
        else AskToDownload(null);
        if (!Brain.SpeechDownloaded) Speech("missing");
        else if (File.Exists(LoadingSpeech) && !TriedBestEar) Speech("error", "Da última vez, o aplicativo fechou enquanto carregava a voz. Pode ter faltado memória: feche outros aplicativos antes de tentar.");
        else _ = LoadSpeechAsync();
        _ = KeepReadAsync();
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
            var args = doc.RootElement.GetProperty("args").EnumerateArray().Select(a => a.ToString()).ToArray();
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
                await _talk.RegisterAsync(Screen, arg(0), arg(1), "phone");
                Emit("appModel", _model);
                Emit("appVoice", _speech);
                Emit("appExtra", _extra);
                Emit("appUpdate", _update);
                return null;
            case "SendText": if (CanAnswer()) await _talk.HandleTextAsync(Screen, arg(0)); return null;
            case "SpeechStarted": _talk.SpeechStarted(Screen); return null;
            case "SendPartial": _ = Task.Run(() => _talk.HandlePartialAsync(Screen, Convert.FromBase64String(arg(0)))); return null;
            case "SendUtterance": if (CanAnswer()) _ = Task.Run(() => _talk.HandleUtteranceAsync(Screen, Convert.FromBase64String(arg(0)), arg(1) == "True")); return null;
            case "SendPause": _talk.HandlePause(Screen, Convert.FromBase64String(arg(0))); return null;
            case "SendPausedUtterance": if (CanAnswer()) _ = Task.Run(() => _talk.HandleUtteranceAsync(Screen, Convert.FromBase64String(arg(0)), overSpeaker: false, paused: true)); return null;
            case "PlaybackFinished": _talk.PlaybackFinished(Screen); return null;
            case "SetMicState":
                Awake(mic: arg(0) == "True"); // com o microfone ligado, a tela apagando cortaria a conversa
                await _talk.SetMicStateAsync(Screen, arg(0) == "True");
                return null;
            case "Interrupt": await _talk.InterruptAsync(); return null;
            case "NewConversation": await _talk.NewConversationAsync(); return null;
            case "OpenConversation": return await _talk.OpenConversationAsync(arg(0));
            case "DownloadVoice": _ = Task.Run(DownloadSpeechAsync); return null;
            case "LoadVoice": _ = Task.Run(LoadSpeechAsync); return null;
            case "DownloadExtra": _ = Task.Run(DownloadExtraAsync); return null;
            case "DownloadModel": _ = Task.Run(DownloadModelAsync); return null;
            case "LoadModel": _ = Task.Run(LoadAsync); return null;
            case "CheckUpdate": return await CheckUpdateAsync(quiet: false);
            case "DownloadUpdate": _ = Task.Run(DownloadUpdateAsync); return null;
            case "InstallUpdate": InstallUpdate(); return null;
            case "CopyReport": _phone.Copy($"{Report()}{(arg(0) is { Length: > 0 and < 300 } screen ? $"tela: {screen}\n" : "")}"); return "Medidas copiadas. As conversas não vão junto.";
            case "AppInfo": return new { version = _phone.Version, model = Brain.Model.Name, userName = _brain.Settings.Current.UserName };
            case "SaveName":
                var settings = JsonSettingsStore.Clone(_brain.Settings.Current);
                settings.UserName = arg(0).Trim() is { Length: <= 40 } name ? name : arg(0).Trim()[..40];
                await _brain.Settings.SaveAsync(settings, _life.Token);
                return "Salvo.";
            case "Api": return Api(arg(0), arg(1));
            default: return null; // o que é só da web: ajudante, localização do navegador
        }
    }

    private object Api(string verb, string path) => (verb, path) switch
    {
        ("GET", "/api/conversations") => new { status = 200, body = (object)new { items = _brain.Conversations.List() } },
        _ => new { status = 404, body = (object)new { error = "Isto ainda não existe no aplicativo." } },
    };

    // ── Conversa: a mesma da web (AssistantSessionService) ────

    private bool CanAnswer()
    {
        if (_model.Phase is "ready" or "reading") return true;
        Emit("notice", "O modelo ainda não está pronto.");
        return false;
    }

    Task IScreens.OneAsync(string connectionId, string name, object? data, CancellationToken ct) => ((IScreens)this).AllAsync(name, data, ct);

    Task IScreens.AllAsync(string name, object? data, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var json = JsonSerializer.SerializeToElement(data, Json);
        Emit(name, json);
        if (name == "tool" && json.GetProperty("phase").GetString() == "end") lock (_speeds) _used.Add(json.GetProperty("name").GetString()!);
        if (name == "transcript" && json.GetProperty("accepted").GetBoolean()) lock (_speeds) { _speeds.Clear(); _used.Clear(); _asked = Stopwatch.GetTimestamp(); _spoke = null; }
        if (name == "assistantAudio") lock (_speeds) _spoke ??= Stopwatch.GetElapsedTime(_asked);
        if (name == "assistantDone")
        {
            if (json.TryGetProperty("totalMs", out var total)) Measure(json.GetProperty("ttftMs").GetDouble() / 1000, TimeSpan.FromMilliseconds(total.GetDouble()));
            if (_brain.ServerProcess == null && _model.Phase is "ready" or "reading") // o Android fecha o motor quando falta memória
            {
                _report.AppendLine("o motor fechou").AppendLine(_brain.ServerLog);
                Emit("notice", "O motor fechou, talvez por falta de memória. Vou carregar de novo.");
                _ = Task.Run(LoadAsync);
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>Lê adiantado de novo quando a última leitura foi interrompida por uma fala.</summary>
    private async Task KeepReadAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), _life.Token);
                if (_model.Phase != "ready") continue;
                if (_talk.PrefetchPending) await _talk.PrefetchAsync(_life.Token);
                else await LearnAsync();
            }
        }
        catch (OperationCanceledException) { }
    }

    // ── Aprendizado e ouvido grande, os mesmos da web ─────────

    /// <summary>Prepara o aprendizado e treina com as novidades, sempre fora da conversa.</summary>
    private async Task LearnAsync()
    {
        if (!Brain.LearningDownloaded || _vectorStarts > 3) return; // o Android a fecha toda hora: sem memória para isto
        try
        {
            if (_brain.VectorsProcess == null || !_brain.Learner.Ready || !_brain.Experience.Ready)
            {
                if (_brain.VectorsProcess == null) _vectorStarts++;
                var (first, watch) = (!_brain.Learner.Ready, Stopwatch.StartNew());
                await _talk.WhenIdleAsync(_brain.PrepareLearningAsync, _life.Token);
                if (first && _brain.Learner.Ready) _report.AppendLine($"aprendizado: {Seconds(watch.Elapsed)} para preparar, {_brain.Learner.LearnedCount} exemplos seus; vetores {_phone.MemoryOfMb(_brain.VectorsProcess)} MB; memória livre: {_phone.FreeMemoryMb} MB");
            }
            else if (_brain.Learner.HasNews) await _talk.WhenIdleAsync(ct => Task.Run(() => _brain.Learner.RetrainAsync(ct), ct), _life.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_life.IsCancellationRequested) { Note("preparar o aprendizado", ex); }
    }

    private void Extra(string phase, string? message = null, long? done = null, double speed = 0) =>
        Emit("appExtra", _extra = new(phase, done ?? Brain.ExtraDone, Brain.ExtraSize, speed, message));

    private async Task DownloadExtraAsync()
    {
        if (Interlocked.Exchange(ref _busyExtra, 1) == 1) return;
        try
        {
            var missing = Brain.ExtraSize - Brain.ExtraDone;
            if (_phone.FreeDisk < missing + 300_000_000) { Extra("missing", $"Falta espaço: libere {(missing + 300_000_000 - _phone.FreeDisk) / 1e9:0.0} GB."); return; }
            Awake(download: +1);
            try
            {
                Extra("downloading");
                var (watch, first) = (Stopwatch.StartNew(), -1L);
                await _brain.DownloadExtraAsync(done =>
                {
                    if (first < 0) first = done;
                    Extra("downloading", done: done, speed: (done - first) / Math.Max(1, watch.Elapsed.TotalSeconds));
                }, learningReady: () => _vectorStarts = 0, _life.Token);
            }
            finally { Awake(download: -1); }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { Note("baixar o ouvido", ex); Extra("missing", Plain(ex)); return; }
        finally { _busyExtra = 0; }
        File.Delete(LightOnly);
        if (_speech.Phase == "ready") await LoadSpeechAsync();
    }

    // Com menos que isto livre depois de carregar a voz, o Android começaria a fechar coisas no meio da conversa.
    private const long MemoryForBestEarMb = 900;

    /// <summary>O ouvido grande já derrubou o aplicativo nesta versão, ou é lento demais neste celular: fica o leve.</summary>
    private static string LightOnly => Path.Combine(DataPaths.Root, "ouvido-leve");
    internal static bool OnlyLight(string version) => File.Exists(LightOnly) && File.ReadAllText(LightOnly) == version;

    /// <summary>
    /// O aplicativo fechou enquanto o ouvido grande carregava. Uma vez pode ter sido a própria pessoa; na segunda seguida, é
    /// falta de memória, e fica o leve até a próxima versão.
    /// </summary>
    internal static void BestEarFell(string version)
    {
        var once = version + " caiu uma vez";
        File.WriteAllText(LightOnly, File.Exists(LightOnly) && File.ReadAllText(LightOnly) is var was && (was == once || was == version) ? version : once);
    }

    private static bool TriedBestEar => File.Exists(LoadingSpeech) && File.ReadAllText(LoadingSpeech) == "melhor";

    /// <summary>Troca o ouvido leve pelo da web, se couber. O leve continua valendo enquanto isso, e se não der certo.</summary>
    private void LoadBestEar()
    {
        if (!Brain.BestEarDownloaded || OnlyLight(_phone.Version) || _brain.Ear.IsBest) return;
        var free = _phone.FreeMemoryMb;
        if (free is > 0 and < MemoryForBestEarMb) { _report.AppendLine($"ouvido grande: não carreguei, só {free} MB livres"); return; }
        File.WriteAllText(LoadingSpeech, "melhor");
        try
        {
            var watch = Stopwatch.StartNew();
            var fits = _brain.Ear.LoadBest(Parakeet.Folder);
            _report.AppendLine($"ouvido grande: {Seconds(watch.Elapsed)} para carregar, {(fits ? $"{_brain.Ear.SecondsForFour.ToString("0.00", Br)} s para ouvir 4 s" : "lento demais, fiquei com o leve")}; memória livre: {free} MB antes, {_phone.FreeMemoryMb} MB depois");
            if (fits) File.Delete(LightOnly);
            else File.WriteAllText(LightOnly, _phone.Version);
        }
        catch (Exception ex) { Note("carregar o ouvido grande", ex); File.WriteAllText(LightOnly, _phone.Version); }
    }

    // ── Voz e ouvido ──────────────────────────────────────────

    private void Speech(string phase, string? message = null, long? done = null, double speed = 0) =>
        Emit("appVoice", _speech = new(phase, done ?? Brain.SpeechDone, Brain.SpeechSize, speed, message));

    private async Task DownloadSpeechAsync()
    {
        if (Interlocked.Exchange(ref _busySpeech, 1) == 1) return;
        try
        {
            var missing = Brain.SpeechSize - Brain.SpeechDone;
            if (_phone.FreeDisk < missing + 300_000_000) { Speech("missing", $"Falta espaço: libere {(missing + 300_000_000 - _phone.FreeDisk) / 1e9:0.0} GB."); return; }
            Awake(download: +1);
            try
            {
                Speech("downloading");
                var (watch, first) = (Stopwatch.StartNew(), -1L);
                await _brain.DownloadSpeechAsync(done =>
                {
                    if (first < 0) first = done;
                    Speech("downloading", done: done, speed: (done - first) / Math.Max(1, watch.Elapsed.TotalSeconds));
                }, _life.Token);
            }
            finally { Awake(download: -1); }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { Note("baixar a voz", ex); Speech("missing", Plain(ex)); return; }
        finally { _busySpeech = 0; }
        await LoadSpeechAsync();
    }

    private async Task LoadSpeechAsync()
    {
        if (Interlocked.Exchange(ref _busySpeech, 1) == 1) return;
        try
        {
            if (TriedBestEar)
            {
                BestEarFell(_phone.Version);
                _report.AppendLine($"ouvido grande: o aplicativo fechou ao carregar, {(OnlyLight(_phone.Version) ? "fiquei com o leve" : "tento mais uma vez")}");
            }
            if (!_brain.Ear.IsReady) Speech("loading");
            await File.WriteAllTextAsync(LoadingSpeech, "");
            var (watch, before) = (Stopwatch.StartNew(), _phone.FreeMemoryMb);
            if (!_brain.Ear.IsReady) await Task.Run(_brain.Ear.LoadLight);
            var ear = watch.Elapsed;
            await Task.Run(_brain.Voice.Load);
            if (_speech.Phase != "ready") _report.AppendLine($"ouvido: {Seconds(ear)} para carregar, {_brain.Ear.SecondsForFour.ToString("0.00", Br)} s para ouvir 4 s; voz: {Seconds(watch.Elapsed - ear)}; memória livre: {before} MB antes, {_phone.FreeMemoryMb} MB depois; aplicativo {_phone.MemoryOfMb(Environment.ProcessId)} MB");
            Speech("ready"); // já dá para conversar; o ouvido melhor entra assim que carregar
            await Task.Run(LoadBestEar);
            Extra(Brain.BestEarDownloaded && Brain.LearningDownloaded ? "ready" : "missing");
        }
        catch (Exception ex) { Note("carregar a voz", ex); Speech("error", "Toque em \"Copiar medidas\" e me mande o texto: ele diz o motivo."); }
        finally { File.Delete(LoadingSpeech); _busySpeech = 0; }
    }

    /// <summary>Existe só durante o carregamento. Se sobrou, o Android fechou o aplicativo no meio: carregar sozinho de novo viraria um ciclo.</summary>
    private static string LoadingSpeech => Path.Combine(DataPaths.Root, "carregando-voz");

    private void Awake(int download = 0, bool? mic = null)
    {
        lock (_report) { _downloads += download; _mic = mic ?? _mic; _phone.KeepAwake(_downloads > 0 || _mic); }
    }

    // ── Modelo ────────────────────────────────────────────────

    private void Model(string phase, string? message = null, long? done = null, double speed = 0) =>
        Emit("appModel", _model = new(phase, done ?? ModelDownloader.Downloaded(Brain.Model, _brain.ModelFolder), Brain.Model.Size, speed, message));

    private void AskToDownload(string? problem) => Model("missing", problem);

    private async Task DownloadModelAsync()
    {
        if (Interlocked.Exchange(ref _busyModel, 1) == 1) return;
        var awake = false;
        try
        {
            var missing = Brain.Model.Size - ModelDownloader.Downloaded(Brain.Model, _brain.ModelFolder);
            if (_phone.FreeDisk < missing + 300_000_000) { AskToDownload($"Falta espaço: libere {(missing + 300_000_000 - _phone.FreeDisk) / 1e9:0.0} GB."); return; }
            Awake(download: +1);
            awake = true;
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
        finally { if (awake) Awake(download: -1); _busyModel = 0; }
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
            while (!await _talk.PrefetchAsync(_life.Token)) // quem fala tem a vez; a leitura continua depois
            {
                if (_brain.ServerProcess == null) throw new InvalidOperationException("O motor fechou enquanto lia as instruções.");
                await Task.Delay(500, _life.Token);
            }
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
        catch (Exception ex) when (!_life.IsCancellationRequested) // demora também cai aqui
        {
            Note("procurar atualização", ex);
            if (!quiet) return AppReleases.Why(ex);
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

    private void Measure(double first, TimeSpan total)
    {
        string speeds, used;
        TimeSpan? spoke;
        lock (_speeds)
        {
            speeds = string.Join(" + ", _speeds.Select(s => $"leu {s.ReadTokens} a {s.ReadPerSecond.ToString("0", Br)}/s, escreveu {s.WrittenTokens} a {s.WrittenPerSecond.ToString("0.0", Br)}/s"));
            (used, spoke) = (string.Join(", ", _used), _spoke);
        }
        _report.AppendLine($"1ª palavra {first.ToString("0.0", Br)} s, {(spoke is { } s ? $"1º som {Seconds(s)}, " : "")}tudo {Seconds(total)}; {(speeds.Length > 0 ? speeds : "sem o modelo")}; motor {_phone.MemoryOfMb(_brain.ServerProcess)} MB, livre {_phone.FreeMemoryMb} MB"
            + (used.Length > 0 ? $" [{used}]" : ""));
    }

    private void Note(string where, Exception ex) => _report.AppendLine($"erro ao {where}: {ex.GetType().Name}: {ex.Message}").AppendLine(_brain.ServerLog);
    public string Report() => _report.ToString();
    private static string Plain(Exception ex) => ex is IOException or InvalidDataException ? ex.Message : "Não consegui baixar. Confira a internet.";
    private static string Seconds(TimeSpan t) => t.TotalSeconds.ToString("0.0", Br) + " s";

    /// <summary>Avisa na hora e na ordem; o Progress do .NET pode entregar fora de ordem.</summary>
    private sealed class Direct(Action<long> report) : IProgress<long> { public void Report(long value) => report(value); }

    public void Dispose() { _life.Cancel(); _brain.Dispose(); }
}

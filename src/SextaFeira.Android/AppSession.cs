using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Mcp;
using SextaFeira.Infrastructure.Realtime;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.Infrastructure.Tools;
using SextaFeira.Infrastructure.Voice;

namespace SextaFeira.Android;

/// <summary>Uma vez em que o Android encerrou o aplicativo.</summary>
/// <param name="Fault">Foi defeito ou falta de memória, e não a pessoa fechando nem uma atualização.</param>
public sealed record PhoneExit(DateTime WhenUtc, string Why, bool Fault, long MemoryMb);

/// <summary>O que só o aparelho sabe fazer. Separado para a sessão ser testada no computador.</summary>
public interface IPhone : IPhoneHands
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
    /// <summary>Mantém o aplicativo acordado enquanto a pessoa está no navegador, entrando numa conta.</summary>
    void StayAlive(bool on);
    void Install(string package);
    /// <summary>As últimas vezes em que o aplicativo fechou, da mais nova para a mais antiga.</summary>
    IReadOnlyList<PhoneExit> Exits { get; }
    /// <summary>Os reconhecimentos de fala do aparelho, do que mais acerta para o que menos.</summary>
    IReadOnlyList<ISystemEar> SystemEars { get; }
    /// <summary>A voz do aparelho. Nula se não há.</summary>
    ISystemVoice? SystemVoice { get; }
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
    public const string PagePolicy = "default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; font-src https://fonts.gstatic.com; img-src 'self' data: blob: https://i.scdn.co; connect-src 'self'";

    private readonly Brain _brain;
    private readonly IPhone _phone;
    private readonly Action<string> _send;
    private readonly CancellationTokenSource _life = new();
    private readonly AssistantSessionService _talk;
    private readonly StringBuilder _report = new();
    private readonly List<EngineSpeed> _speeds = [];
    private readonly List<string> _used = [];
    private long _asked;
    private readonly long _opened = Stopwatch.GetTimestamp();
    private TimeSpan? _spoke; // da fala entendida ao primeiro som da resposta
    private AppModelState _speech = new("missing", 0, Brain.SpeechSize, 0, null);
    private bool _hears; // já dá para ligar o microfone
    private AppModelState _extra = new("none", 0, 0, 0, null);
    private AppModelState _model = new("loading", 0, Brain.Model.Size, 0, null);
    private AppUpdateState _update = new("none", "", 0, 0, null, null);
    private AppRelease? _release;
    private DateTime _checkedUpdateUtc;
    private bool _light; // só o essencial: sem aprendizado nem ouvido grande
    private int _busyModel, _busyUpdate, _busySpeech, _busyExtra, _vectorStarts, _downloads;
    private bool _mic;

    private sealed record AppModelState(string Phase, long Done, long Total, double Speed, string? Message);
    private sealed record AppUpdateState(string Phase, string Version, long Size, long Done, string? Notes, string? Message);

    /// <param name="send">Entrega um texto JSON à tela.</param>
    public AppSession(Brain brain, IPhone phone, Action<string> send)
    {
        (_brain, _phone, _send) = (brain, phone, send);
        _talk = new(this, () => brain.Agent, brain.Ear, new ChosenVoice(brain.Voice, () => brain.Settings.Current.Voice.GoogleVoice ? phone.SystemVoice : null), brain.Settings, brain.Conversations, NullLogger<AssistantSessionService>.Instance,
            open: async (_, page) => { await brain.Phone.GoAsync(page.Url, default); return true; }, resumeLast: false, pageOpen: () => brain.Window?.IsOpen == true);
        if (phone.Page is { } window) window.Changed += view => Emit("pageView", view);
        brain.Settings.Changed += changed => { Emit("settingsChanged", null); _ = Task.Run(FollowSettingsAsync); };
        brain.Services.SetupRequested += id => Emit("connectService", id);
        brain.Logins.Login += address => { phone.StayAlive(address != null); if (address != null) phone.Open(address.AbsoluteUri); };
        _brain.Measured += s => { lock (_speeds) _speeds.Add(s); };
        _report.AppendLine($"Sexta-feira {phone.Version}, {phone.Name}; núcleos: {brain.Cores.Threads} (máscara {brain.Cores.Mask}); modelo {Brain.Model.Name}");
    }

    /// <summary>
    /// Uma coisa de cada vez: a voz, depois o cérebro, depois o que é extra. Tudo junto, a memória e o processador de um
    /// celular não aguentavam, e o Android fechava o aplicativo.
    /// </summary>
    public async Task StartAsync()
    {
        ReadExits();
        _ = Task.Run(_brain.ReconnectAsync);
        if (Cloud) Model("ready", CloudReady);
        else if (!_brain.ModelReady) AskToDownload(null);
        if (!Brain.SpeechDownloaded) Speech("missing");
        else if (FellLoadingSpeech()) Speech("error", "O aplicativo caiu duas vezes carregando a voz, por falta de memória. Feche outros aplicativos antes de tentar.");
        else await LoadSpeechAsync();
        if (!Cloud && _brain.ModelReady) await LoadAsync();
        await LoadExtrasAsync();
        _ = CheckUpdateAsync(quiet: true);
        _ = WatchCodeAsync();
        await KeepReadAsync();
    }

    /// <summary>Com o aplicativo aberto, avisa quando a mudança pedida no código ficou pronta. Sem o GitHub conectado, não pergunta nada.</summary>
    private async Task WatchCodeAsync()
    {
        var file = Path.Combine(DataPaths.Root, "pedido-contado.txt");
        var told = File.Exists(file) ? await File.ReadAllTextAsync(file) : null;
        try
        {
            for (; ; await Task.Delay(TimeSpan.FromMinutes(1), _life.Token))
            {
                if (_brain.Code.Token == null) continue;
                try
                {
                    if (await _brain.Code.LatestAsync(_life.Token) is not { Step: RemoteCode.Ready or RemoteCode.Failed or RemoteCode.Answered or RemoteCode.Published } r || told == $"{r.Number} {r.Step} {r.Note.Length}") continue;
                    if (told == null && !r.Open) { }
                    else if (!await _talk.AnnounceAsync("Sobre a mudança no meu código: " + RemoteCodeTools.Tell(r), null, added: c => { if (r.Step == RemoteCode.Ready) _brain.Agent.Offer(c, ProgrammerTools.Decide); })) continue;
                    await File.WriteAllTextAsync(file, told = $"{r.Number} {r.Step} {r.Note.Length}");
                }
                catch (Exception ex) when (ex is RemoteCode.RefusedException or IOException or JsonException) { } // tenta no próximo minuto
            }
        }
        catch (OperationCanceledException) { }
    }

    private const string CloudReady = "Pronta. Penso com o Gemma, pela internet.";
    /// <summary>Quem pensa é o Gemma; o modelo do celular dorme.</summary>
    private bool Cloud => _brain.Router.HasCloud;

    /// <summary>Ligou ou desligou o Gemma: acorda ou tira da memória o modelo do celular.</summary>
    private async Task FollowSettingsAsync()
    {
        if (Cloud) { if (_model.Phase is not ("downloading" or "checking")) { while (_busyModel == 1) { _talk.CancelPrefetch(); await Task.Delay(100, _life.Token); } _brain.Local.Sleep(); Model("ready", CloudReady); } }
        else if (!_brain.Local.IsAwake) { if (_brain.ModelReady) await LoadAsync(); else AskToDownload(null); }
    }

    // ── Memória ───────────────────────────────────────────────

    // Livre abaixo disto, o Android já está escolhendo o que fechar.
    private const long TightMb = 450;
    /// <summary>O que cada extra pede de folga: ocupa uns 400 a 500 MB, e o resto do celular também precisa viver.</summary>
    internal const long MemoryForLearningMb = 1500, MemoryForBestEarMb = 1900;

    private bool Fits(long needed, string what)
    {
        if (_light) return false;
        if (_phone.FreeMemoryMb is var free && (free == 0 || free >= needed)) return true;
        lock (_report) if (_skipped.Add(what)) _report.AppendLine($"{what}: não carreguei, só {free} MB livres");
        return false;
    }
    private readonly HashSet<string> _skipped = [];

    /// <summary>Se o aplicativo caiu nesta versão, passa a usar só o essencial. Vale até a próxima versão.</summary>
    private void ReadExits()
    {
        var exits = _phone.Exits;
        foreach (var e in exits.Take(5)) _report.AppendLine($"fechou em {e.WhenUtc.ToLocalTime().ToString("dd/MM HH:mm", Br)}: {e.Why}, com {e.MemoryMb} MB");
        var seen = File.Exists(SeenExits) && long.TryParse(File.ReadAllText(SeenExits), out var ticks) ? ticks : 0;
        if (exits.Count > 0) File.WriteAllText(SeenExits, exits.Max(e => e.WhenUtc.Ticks).ToString());
        if (seen > 0 && exits.Any(e => e.Fault && e.WhenUtc.Ticks > seen)) File.WriteAllText(LightMode, _phone.Version);
        _light = File.Exists(LightMode) && File.ReadAllText(LightMode) == _phone.Version;
        if (_light) _report.AppendLine("modo leve: o aplicativo caiu nesta versão, então uso só o essencial");
    }
    private static string SeenExits => Path.Combine(DataPaths.Root, "saidas-vistas");
    private static string LightMode => Path.Combine(DataPaths.Root, "modo-leve");

    /// <summary>Solta o que é extra antes que o Android feche o aplicativo.</summary>
    public void FreeMemory()
    {
        if (_phone.FreeMemoryMb is not (> 0 and < TightMb and var free)) return;
        var dropped = _brain.VectorsProcess != null ? "o aprendizado" : Cloud && _brain.Local.IsAwake ? "o modelo do celular" : null;
        if (dropped == null) return;
        if (_brain.VectorsProcess != null) { _brain.StopLearning(); _light = true; } else _brain.Local.Sleep();
        _report.AppendLine($"memória apertada ({free} MB): soltei {dropped}");
    }

    private async Task LoadExtrasAsync()
    {
        if (Brain.SpeechDownloaded && _brain.Ear.IsReady)
        {
            if (!_brain.OtherLanguages) await TrySystemEarsAsync(); // o do Android só ouve português
            if (!_brain.Ear.IsSystem) await Task.Run(LoadBestEar);
        }
        var all = _brain.BestEarDownloaded && Brain.LearningDownloaded;
        // Só oferece o que vai conseguir usar: antes, pedia 951 MB para depois não caber.
        Extra(all ? "ready" : !_light && _speech.Phase == "ready" && _phone.FreeMemoryMb >= MemoryForBestEarMb ? "missing" : "none");
    }

    private string MissingVoice() => _phone.SystemVoice?.OpenInstaller() == true
        ? "Falta baixar a voz do Google em português. Abri a tela do Android: escolha português do Brasil, baixe e tente de novo."
        : "Este celular não tem a voz do Google.";
    private const string Sample = "Oi! Eu sou a Sexta-feira. É assim que eu falo.";
    private async Task<List<string>> SampleAsync(bool google)
    {
        if (google) return _phone.SystemVoice is { } v && await v.SpeakAsync(Sample, SpokenLanguage.Portuguese, _life.Token) is { } file && Pcm.PlainWav(file) is { } wav ? [Convert.ToBase64String(wav)] : [];
        var pieces = new List<string>();
        await foreach (var piece in _brain.Voice.Speak(Sample, _life.Token).ReadAllAsync(_life.Token)) pieces.Add(Convert.ToBase64String(piece));
        return pieces;
    }

    /// <summary>Liga ou desliga as outras línguas: baixa o que falta e troca o ouvido grande.</summary>
    private async Task<string> SetLanguagesAsync(bool on)
    {
        if (_busyExtra == 1) return "Espere o download terminar.";
        if (on && _phone.FreeMemoryMb is > 0 and < MemoryForBestEarMb) return "Agora não cabe na memória. Feche outros aplicativos e tente de novo.";
        var settings = JsonSettingsStore.Clone(_brain.Settings.Current);
        settings.Voice.OtherLanguages = on;
        await _brain.Settings.SaveAsync(settings, _life.Token);
        _brain.Ear.UseSystem(null);
        _askedSystemEar = false;
        Hearing();
        File.Delete(LightOnly); // é outro ouvido: vale tentar, mesmo que o anterior não tenha servido
        if (on && !_brain.BestEarDownloaded)
        {
            _ = Task.Run(async () => { await DownloadExtraAsync(); if (_brain.OtherLanguages && _brain.BestEarDownloaded) Emit("notice", LanguagesNow); });
            return "Baixando as outras línguas. Aviso quando terminar.";
        }
        await LoadExtrasAsync();
        return on ? LanguagesNow : "Voltei a ouvir só português.";
    }

    private bool HearsLanguages => _brain.Ear.Best == WorldEar.Folder;
    private string LanguagesNow => HearsLanguages ? "Pronto. Pode falar comigo em outras línguas." : "Este celular não aguentou o ouvido novo. Em outras línguas, escreva: eu respondo falando.";

    private bool _askedSystemEar;

    /// <summary>
    /// O reconhecimento do Android, se ele provar que entende português. O que passou nesta versão entra direto nas próximas
    /// aberturas: a prova leva segundos, e o resultado não muda.
    /// </summary>
    private async Task TrySystemEarsAsync()
    {
        if (_askedSystemEar) return;
        _askedSystemEar = true;
        foreach (var ear in Ears)
        {
            try
            {
                var watch = Stopwatch.StartNew();
                var why = await ear.PrepareAsync(_life.Token) ?? await SystemEarExam.RunAsync(ear, _brain.Voice, _life.Token);
                _report.AppendLine($"ouvido {ear.Name}: {why ?? "passou na prova"} ({Seconds(watch.Elapsed)})");
                if (why != null) continue;
                await File.WriteAllTextAsync(PassedEar, Passed(ear), _life.Token);
                _brain.Ear.UseSystem(ear);
                Hearing();
                return;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { _report.AppendLine($"ouvido {ear.Name}: {ex.GetType().Name}: {ex.Message}"); }
        }
        // Pode ter sido só a internet: sem outra chance, ficaria com o ouvido mais fraco até fechar o aplicativo.
        if (++_exams < 4 && Ears.Any(e => e.Online)) _ = Task.Run(async () =>
        {
            try { await Task.Delay(ExamAgain, _life.Token); } catch (OperationCanceledException) { return; }
            if (_brain.OtherLanguages || _brain.Ear.IsSystem) return;
            _askedSystemEar = false;
            await TrySystemEarsAsync();
        });
    }

    private int _exams;
    internal static TimeSpan ExamAgain { get; set; } = TimeSpan.FromMinutes(1.5);

    private IEnumerable<ISystemEar> Ears => _phone.SystemEars.Where(e => !e.Online || _brain.Settings.Current.Voice.GoogleEar);
    private static string PassedEar => Path.Combine(DataPaths.Root, "ouvido-aprovado");
    private string Passed(ISystemEar ear) => $"{_phone.Version} {ear.Name}";

    /// <summary>O ouvido que já passou na prova nesta versão. Assim o microfone abre na hora, sem esperar nenhum modelo.</summary>
    private async Task UseKnownEarAsync()
    {
        if (_brain.OtherLanguages || !File.Exists(PassedEar)) return;
        var known = await File.ReadAllTextAsync(PassedEar, _life.Token);
        if (Ears.FirstOrDefault(e => Passed(e) == known) is not { } ear) return;
        try
        {
            if (await ear.PrepareAsync(_life.Token) is { } why) { _report.AppendLine($"ouvido {ear.Name}: {why}"); return; }
            _askedSystemEar = true;
            _brain.Ear.UseSystem(ear);
            Hearing();
            _report.AppendLine($"microfone livre em {Seconds(Stopwatch.GetElapsedTime(_opened))}, com o ouvido {ear.Name}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { _report.AppendLine($"ouvido {ear.Name}: {ex.GetType().Name}: {ex.Message}"); }
    }

    private string EarName => _brain.Ear.SystemName ?? (_brain.Ear.Best != null ? "o ouvido grande" : "o ouvido leve");

    /// <summary>Conta à tela se o microfone já pode ser ligado e se o som deve vir ao vivo.</summary>
    private void Hearing()
    {
        _hears = _brain.Ear.IsReady;
        Emit("appEar", new { ready = _hears, live = _brain.Ear.IsSystem });
    }

    // ── A fala, ao vivo ───────────────────────────────────────

    private ISystemListening? _live;

    private void Listen(byte[] pcm, bool first)
    {
        if (first)
        {
            Interlocked.Exchange(ref _live, null)?.Cancel(); // antes de abrir: o Android só ouve uma coisa por vez
            Volatile.Write(ref _live, _brain.Ear.OpenLive(text => Emit("partial", HeardNames.Fix(text))));
        }
        Volatile.Read(ref _live)?.Write(pcm);
    }

    private void Understand(byte[] pcm, bool overSpeaker, bool paused)
    {
        var live = Interlocked.Exchange(ref _live, null);
        if (!CanAnswer()) { live?.Cancel(); return; }
        _ = Task.Run(async () =>
        {
            Task<TranscriptionResult>? heard = null;
            if (live != null)
            {
                heard = _brain.Ear.FinishLiveAsync(live, pcm.Length / 32000.0);
                _ = heard.ContinueWith(t => { lock (_report) _report.AppendLine(t.IsCompletedSuccessfully ? $"ouviu {Seconds(TimeSpan.FromSeconds(pcm.Length / 32000.0))} de fala; texto {Seconds(t.Result.Elapsed)} depois do fim" : $"o ouvido ao vivo falhou: {t.Exception?.InnerException?.Message}"); }, TaskScheduler.Default);
            }
            await _talk.HandleUtteranceAsync(Screen, pcm, overSpeaker, paused, heard);
        });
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
                Hearing();
                Emit("appExtra", _extra);
                Emit("appUpdate", _update);
                return null;
            case "SendText": if (CanAnswer()) await _talk.HandleTextAsync(Screen, arg(0)); return null;
            case "SpeechStarted": _talk.SpeechStarted(Screen); return null;
            case "SendAudio": Listen(Convert.FromBase64String(arg(0)), first: arg(1) == "True"); return null;
            case "DropAudio": Interlocked.Exchange(ref _live, null)?.Cancel(); return null;
            case "SendPartial": _ = Task.Run(() => _talk.HandlePartialAsync(Screen, Convert.FromBase64String(arg(0)))); return null;
            case "SendUtterance": Understand(Convert.FromBase64String(arg(0)), overSpeaker: arg(1) == "True", paused: false); return null;
            case "SendPause": _talk.HandlePause(Screen, Convert.FromBase64String(arg(0))); return null;
            case "SendPausedUtterance": Understand(Convert.FromBase64String(arg(0)), overSpeaker: false, paused: true); return null;
            case "PlaybackFinished": _talk.PlaybackFinished(Screen); return null;
            case "PagePlace":
                double At(int i) => double.TryParse(arg(i), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
                _phone.Page?.Place(At(0), At(1), At(2), At(3));
                return null;
            case "PageButton": if (_brain.Window is { } page && PageActions.Buttons.Contains(arg(0))) await page.DoAsync(null, new(arg(0)), _life.Token); return null;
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
            case "AppInfo": return new { version = _phone.Version, model = _brain.Router.ResolveActive().CurrentModel, cloud = Cloud, backup = _brain.ModelReady, backupSize = Brain.Model.Size, userName = _brain.Settings.Current.UserName, otherLanguages = _brain.OtherLanguages, languagesMissing = _brain.LanguagesMissing, hearsLanguages = HearsLanguages, googleVoice = _brain.Settings.Current.Voice.GoogleVoice, googleEar = _brain.Settings.Current.Voice.GoogleEar, ear = EarName };
            case "SaveName":
                var settings = JsonSettingsStore.Clone(_brain.Settings.Current);
                settings.UserName = arg(0).Trim() is { Length: <= 40 } name ? name : arg(0).Trim()[..40];
                await _brain.Settings.SaveAsync(settings, _life.Token);
                return "Salvo.";
            case "VoiceSample": return await SampleAsync(google: arg(0) == "True") is { Count: > 0 } heard ? new { pieces = heard, message = "É assim que eu falo." } : new { pieces = new List<string>(), message = arg(0) == "True" ? MissingVoice() : "A voz ainda não está pronta." };
            case "SetGoogleVoice":
                var google = arg(0) == "True";
                if (google && (await SampleAsync(google: true)).Count == 0) return MissingVoice();
                var chosen = JsonSettingsStore.Clone(_brain.Settings.Current);
                chosen.Voice.GoogleVoice = google;
                await _brain.Settings.SaveAsync(chosen, _life.Token);
                return google ? "Pronto. Agora falo com a voz do Google." : "Pronto. Voltei para a Erinome.";
            case "SetGoogleEar":
                var ears = JsonSettingsStore.Clone(_brain.Settings.Current);
                ears.Voice.GoogleEar = arg(0) == "True";
                await _brain.Settings.SaveAsync(ears, _life.Token);
                _brain.Ear.UseSystem(null);
                _askedSystemEar = false;
                Hearing();
                await LoadExtrasAsync();
                return ears.Voice.GoogleEar ? _brain.Ear.IsSystem ? $"Pronto. Agora ouço com {EarName}." : "O reconhecimento do Google não respondeu neste celular. Continuo com o meu." : "Pronto. O som da sua fala não sai mais do celular.";
            case "SetLanguages": return await SetLanguagesAsync(arg(0) == "True");
            case "Api": return await ApiAsync(arg(0), arg(1), arg(2));
            default: return null; // o que é só da web: ajudante, localização do navegador
        }
    }

    /// <summary>Os mesmos endereços e respostas do servidor da web, para as telas serem as mesmas.</summary>
    private async Task<object> ApiAsync(string verb, string path, string body)
    {
        static object Answer(bool ok, string message) => new { status = ok ? 200 : 400, body = ok ? (object)new { message } : new { error = message } };
        string? Field(string name)
        {
            using var doc = JsonDocument.Parse(body.Length > 0 ? body : "{}");
            return doc.RootElement.TryGetProperty(name, out var v) ? v.GetString() : null;
        }
        int Number(string name)
        {
            using var doc = JsonDocument.Parse(body.Length > 0 ? body : "{}");
            return doc.RootElement.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : 0;
        }
        switch (verb, path)
        {
            case ("GET", "/api/conversations"): return new { status = 200, body = new { items = _brain.Conversations.List() } };
            case ("GET", "/api/status"): return new { status = 200, body = new { cloudBrain = Cloud, brainReady = Cloud || _brain.ModelReady, canConfigure = true } };
            case ("GET", "/api/brain"):
                var b = await _brain.Selector.DescribeAsync(null, _life.Token);
                return new { status = 200, body = new { b.Engine, b.DisplayName, b.Model, b.Models, b.Unavailable, canConfigure = true } };
            case ("PUT", "/api/brain"):
                var (ok, message) = await _brain.Selector.SwitchAsync(Field("engine"), Field("model"), _life.Token);
                return Answer(ok, message);
            case ("PUT", "/api/brain/gemma"):
                var (connected, said) = await _brain.Selector.ConnectGemmaAsync(Field("key"), _life.Token);
                return Answer(connected, said);
            case ("GET", "/api/connections"): return new { status = 200, body = new { services = _brain.Services.List() } };
            case ("POST", "/api/connections/receive"):
                return await _brain.ReceiveAsync(Field("pass") ?? "", _life.Token) is { } got ? Answer(got.Ok, got.Message) : Answer(false, "Este código não é da Sexta-feira, ou veio pela metade.");
            case ("POST" or "DELETE", _) when path.StartsWith("/api/connections/", StringComparison.Ordinal):
                var id = path["/api/connections/".Length..];
                if (ConnectionService.Recipes(id) == null) return new { status = 404, body = new { error = "Serviço desconhecido." } };
                if (verb == "DELETE") { await _brain.Services.DisconnectAsync(id); return Answer(true, "Desconectado."); }
                return await _brain.Services.ConnectAsync(id, JsonSerializer.Deserialize<Dictionary<string, string?>>(body.Length > 0 ? body : "{}")!) is { } wrong ? Answer(false, wrong) : Answer(true, "");
            case ("GET", "/api/player"): return new { status = 200, body = new { connected = _brain.Spotify.Connected, now = await _brain.Spotify.NowAsync(_life.Token) is { } now ? now with { Volume = now.Volume ?? _phone.Volume() } : null } };
            case ("POST", "/api/player"):
                if (Field("action") is not ("play" or "pause" or "next" or "previous" or "volume" or "seek")) return Answer(false, "Comando desconhecido.");
                if (!await _brain.Spotify.DoAsync(Field("action")!, Number("amount"), _life.Token) && Field("action") != "seek") _brain.Phone.Control(Field("action")!, Number("amount"));
                return Answer(true, "");
            default: return new { status = 404, body = new { error = "Isto ainda não existe no aplicativo." } };
        }
    }

    // ── Conversa: a mesma da web (AssistantSessionService) ────

    private bool CanAnswer()
    {
        if (Cloud || _model.Phase is "ready" or "reading") return true;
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
            if (!Cloud && _brain.ServerProcess == null && _model.Phase is "ready" or "reading") // o Android fecha o motor quando falta memória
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
                FreeMemory();
                if (Cloud && _brain.Local.IsAwake && _brain.Local.Unused > TimeSpan.FromMinutes(3) && _brain.Router.ResolveActive() is { IsLocal: false }) _brain.Local.Sleep();
                if (!Cloud && _model.Phase != "ready") continue;
                // Com o Gemma, a abertura é de quem fala: o aprendizado liga outro programa e disputa o processador.
                if (Cloud && Stopwatch.GetElapsedTime(_opened) < TimeSpan.FromSeconds(60)) continue;
                if (_brain.Local.IsAwake && _talk.PrefetchPending) await _talk.PrefetchAsync(_life.Token);
                else await LearnAsync();
            }
        }
        catch (OperationCanceledException) { }
    }

    // ── Aprendizado e ouvido grande, os mesmos da web ─────────

    /// <summary>Prepara o aprendizado e treina com as novidades, sempre fora da conversa.</summary>
    private async Task LearnAsync()
    {
        if (!Brain.LearningDownloaded || _vectorStarts > 3 || _brain.VectorsProcess == null && !Fits(MemoryForLearningMb, "aprendizado")) return; // o Android a fecha toda hora: sem memória para isto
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
        Emit("appExtra", _extra = new(phase, done ?? _brain.ExtraDone, _brain.ExtraSize, speed, message));

    private async Task DownloadExtraAsync()
    {
        if (Interlocked.Exchange(ref _busyExtra, 1) == 1) return;
        try
        {
            var missing = _brain.ExtraSize - _brain.ExtraDone;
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
        if (_speech.Phase == "ready") await LoadExtrasAsync();
    }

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
        if (!_brain.BestEarDownloaded || OnlyLight(_phone.Version) || _brain.Ear.Best == _brain.BestEar) return;
        if (!Fits(MemoryForBestEarMb, "ouvido grande")) return;
        var free = _phone.FreeMemoryMb;
        File.WriteAllText(LoadingSpeech, "melhor");
        try
        {
            if (_brain.Ear.Best != null) _brain.Ear.LoadLight(); // dois ouvidos grandes ao mesmo tempo não cabem
            var watch = Stopwatch.StartNew();
            var fits = _brain.Ear.LoadBest(_brain.BestEar);
            _report.AppendLine($"ouvido grande: {Seconds(watch.Elapsed)} para carregar, {(fits ? $"{_brain.Ear.SecondsForFour.ToString("0.00", Br)} s para ouvir 4 s" : "lento demais, fiquei com o leve")}; memória livre: {free} MB antes, {_phone.FreeMemoryMb} MB depois");
            if (fits) File.Delete(LightOnly);
            else File.WriteAllText(LightOnly, _phone.Version);
        }
        catch (Exception ex) { Note("carregar o ouvido grande", ex); File.WriteAllText(LightOnly, _phone.Version); }
        finally { File.Delete(LoadingSpeech); }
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
        await LoadExtrasAsync();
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
            Speech("loading");
            await UseKnownEarAsync();
            await File.WriteAllTextAsync(LoadingSpeech, "");
            var (watch, before) = (Stopwatch.StartNew(), _phone.FreeMemoryMb);
            for (var again = false; ; again = true)
            {
                try
                {
                    // Primeiro o ouvido: a pessoa já pode falar enquanto a voz carrega.
                    if (_brain.Ear.SecondsForFour == 0) await Task.Run(_brain.Ear.LoadLight);
                    if (!_hears) _report.AppendLine($"microfone livre em {Seconds(Stopwatch.GetElapsedTime(_opened))}, com o ouvido leve");
                    Hearing();
                    var ear = watch.Elapsed;
                    await Task.Run(_brain.Voice.Load);
                    _report.AppendLine($"ouvido: {Seconds(ear)} para carregar, {_brain.Ear.SecondsForFour.ToString("0.00", Br)} s para ouvir 4 s; voz: {Seconds(watch.Elapsed - ear)}; memória livre: {before} MB antes, {_phone.FreeMemoryMb} MB depois; aplicativo {_phone.MemoryOfMb(Environment.ProcessId)} MB");
                    break;
                }
                catch (Exception ex) when (!again && !_life.IsCancellationRequested)
                {
                    Note("carregar a voz (tento de novo)", ex);
                    GC.Collect();
                    await Task.Delay(TimeSpan.FromSeconds(1.5), _life.Token);
                }
            }
            File.Delete(FellSpeech);
            Speech("ready");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Note("carregar a voz", ex); Speech("error", (_hears ? "Pode falar comigo mesmo assim: respondo por escrito. " : "") + "Se continuar, toque em \"Copiar medidas\" e me mande o texto."); }
        finally { File.Delete(LoadingSpeech); _busySpeech = 0; }
    }

    /// <summary>
    /// Existe só durante o carregamento. Sobra quando a pessoa fecha o aplicativo cedo, e aí não é defeito, ou quando o Android
    /// o derruba. Só na segunda queda de verdade ela para de tentar sozinha, para não virar um ciclo.
    /// </summary>
    private static string LoadingSpeech => Path.Combine(DataPaths.Root, "carregando-voz");
    private static string FellSpeech => Path.Combine(DataPaths.Root, "voz-caiu");

    private bool FellLoadingSpeech()
    {
        if (!File.Exists(LoadingSpeech) || TriedBestEar || _phone.Exits.FirstOrDefault() is not { Fault: true }) return false;
        if (File.Exists(FellSpeech)) return true;
        File.WriteAllText(FellSpeech, "");
        _report.AppendLine("o aplicativo caiu carregando a voz; tento de novo");
        return false;
    }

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
        if (Cloud) Model("ready", "O modelo de reserva está pronto."); else await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (Interlocked.Exchange(ref _busyModel, 1) == 1) return;
        try
        {
            Model("loading");
            var (watch, before) = (Stopwatch.StartNew(), _phone.FreeMemoryMb);
            await _brain.Local.WakeAsync(_life.Token);
            _report.AppendLine($"carregar: {Seconds(_brain.LoadTime)}; memória livre: {before} MB antes, {_phone.FreeMemoryMb} MB depois; motor {_phone.MemoryOfMb(_brain.ServerProcess)} MB");
            Model("reading", "Lendo as instruções. É só na abertura; já pode escrever.");
            while (!await _talk.PrefetchAsync(_life.Token)) // quem fala tem a vez; a leitura continua depois
            {
                if (Cloud) return; // ligou o Gemma no meio: não precisa mais
                if (_brain.ServerProcess == null) throw new InvalidOperationException("O motor fechou enquanto lia as instruções.");
                await Task.Delay(500, _life.Token);
            }
            _report.AppendLine($"ler as instruções: {Seconds(watch.Elapsed - _brain.LoadTime)}");
            if (!Cloud) Model("ready", "Pronta. O modelo roda neste celular.");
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

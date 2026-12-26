using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.Infrastructure.Voice;

namespace SextaFeira.Infrastructure.Realtime;

/// <summary>Leva os eventos às telas: SignalR na web, uma porta de mensagens no aplicativo.</summary>
public interface IScreens
{
    Task AllAsync(string name, object? data = null, CancellationToken ct = default);
    Task OneAsync(string connectionId, string name, object? data = null, CancellationToken ct = default);
}

public sealed class DeviceInfo
{
    public required string ConnectionId { get; init; }
    public required string DeviceId { get; init; }
    public string Name { get; set; } = "Dispositivo";
    public string Kind { get; set; } = "desktop";
    public bool MicActive { get; set; }
    public DateTime ConnectedAtUtc { get; init; } = DateTime.UtcNow;
    public DateTime FollowUpUntilUtc { get; set; } = DateTime.MinValue;
    public string LastIgnored { get; set; } = "";
    public DateTime IgnoredAtUtc { get; set; } = DateTime.MinValue;
    /// <summary>O que este dispositivo está falando agora e até quando, no máximo, deve durar.</summary>
    public string SpokenText { get; set; } = "";
    /// <summary>Última coisa que falou, mesmo que já tenha terminado (o eco chega ao servidor depois).</summary>
    public string LastSpoken { get; set; } = "";
    public DateTime LastSpokeAtUtc { get; set; } = DateTime.MinValue;
    public DateTime SpeakingUntilUtc { get; set; } = DateTime.MinValue;
    public bool IsSpeaking => SpokenText.Length > 0 && DateTime.UtcNow < SpeakingUntilUtc;
    /// <summary>A pessoa está falando agora neste dispositivo (até chegar a fala completa, ou no máximo até esta hora).</summary>
    public DateTime TalkingUntilUtc { get; set; } = DateTime.MinValue;
    public bool IsTalking => DateTime.UtcNow < TalkingUntilUtc;
    /// <summary>Chave do ajudante guardada neste aparelho. Nunca é mostrada aos outros.</summary>
    public string? CompanionKey { get; set; }
    /// <summary>Este navegador fala com a voz dele, porque a pessoa escolheu: recebe o texto em vez do som.</summary>
    public bool OwnVoice { get; set; }
    public void StopSpeaking() { SpokenText = ""; SpeakingUntilUtc = DateTime.MinValue; }
}

/// <summary>
/// Coordena a conversa entre todos os dispositivos: recebe fala/texto, decide se é para a assistente
/// (palavra de ativação / janela de continuação), roda o agente e devolve texto + áudio frase a frase.
/// É a mesma na web e no aplicativo: o que muda de um para o outro entra pelo construtor.
/// </summary>
public sealed class AssistantSessionService
{
    private const int MinUtteranceBytes = 16000 * 2 * 3 / 10; // 300 ms

    private readonly IScreens _screens;
    private readonly Func<ConversationAgent> _agent;
    private readonly ISpeechToText _stt;
    private readonly ITextToSpeech _tts;
    private readonly ISettingsStore _settings;
    private readonly ILogger<AssistantSessionService> _logger;
    private readonly ConcurrentDictionary<string, DeviceInfo> _devices = new();
    private readonly object _turnLock = new();
    private readonly FileConversationStore _conversations;
    private readonly Func<DeviceInfo, AgentShow, Task<bool>>? _open;
    private readonly Func<bool>? _pageOpen;
    private Turn? _activeTurn;
    private Task _lastTurnTask = Task.CompletedTask;

    /// <summary>Um pedido em andamento.</summary>
    private sealed class Turn(DeviceInfo device, string text, bool addressed, Conversation conversation)
    {
        public DeviceInfo Device { get; } = device;
        public string Text { get; } = text;
        public bool Addressed { get; } = addressed;
        public Conversation Conversation { get; } = conversation;
        public bool Spoken { get; init; }
        /// <summary>O áudio da fala, para ouvir de novo inteira se a pessoa continuar depois de uma pausa.</summary>
        public byte[]? Pcm { get; init; }
        public CancellationTokenSource Cts { get; } = new(TimeSpan.FromMinutes(10));
        /// <summary>Já falou algo ou usou uma ferramenta: não dá mais para refazer do zero.</summary>
        public bool Acted { get; set; }
        /// <summary>Tamanho do histórico antes deste turno.</summary>
        public int Mark { get; set; } = -1;
    }

    public Conversation Conversation { get; private set; }

    /// <param name="open">Abre a página no aparelho. Falso, ou sem isto: a própria tela tenta.</param>
    /// <param name="resumeLast">Volta para a última conversa ao ligar; no celular começa outra, que abre mais rápido.</param>
    public AssistantSessionService(IScreens screens, Func<ConversationAgent> agent, ISpeechToText stt, ITextToSpeech tts, ISettingsStore settings, FileConversationStore conversations,
        ILogger<AssistantSessionService> logger, Func<DeviceInfo, AgentShow, Task<bool>>? open = null, bool resumeLast = true, Func<bool>? pageOpen = null)
    {
        (_screens, _agent, _stt, _tts, _settings, _logger) = (screens, agent, stt, tts, settings, logger);
        (_conversations, _open, _pageOpen) = (conversations, open, pageOpen);
        Conversation = (resumeLast && conversations.List(1).FirstOrDefault() is { } last ? conversations.Load(last.Id) : null) ?? FileConversationStore.CreateNew();
    }

    public IReadOnlyList<DeviceInfo> Devices => _devices.Values.OrderBy(d => d.ConnectedAtUtc).ToList();

    // ── Dispositivos ─────────────────────────────────────────────────────────

    public async Task RegisterAsync(string connectionId, string deviceId, string name, string kind)
    {
        _devices[connectionId] = new DeviceInfo { ConnectionId = connectionId, DeviceId = deviceId, Name = name, Kind = kind };
        await _screens.OneAsync(connectionId, "conversation", ConversationPayload(Conversation));
        await BroadcastDevicesAsync();
    }

    public async Task UnregisterAsync(string connectionId)
    {
        _devices.TryRemove(connectionId, out _);
        _slots.TryRemove(connectionId, out _);
        await BroadcastDevicesAsync();
    }

    public void Pair(string connectionId, string key) { if (_devices.TryGetValue(connectionId, out var d)) d.CompanionKey = key; }
    public void UseOwnVoice(string connectionId, bool on) { if (_devices.TryGetValue(connectionId, out var d)) d.OwnVoice = on; }
    public DeviceInfo? Device(string connectionId) => _devices.GetValueOrDefault(connectionId);

    public async Task SetMicStateAsync(string connectionId, bool active)
    {
        if (_devices.TryGetValue(connectionId, out var d))
        {
            // Quem acabou de ligar o microfone vai falar com ela: exigir o nome aqui parecia defeito.
            if (active && !d.MicActive) d.FollowUpUntilUtc = DateTime.UtcNow.AddSeconds(_settings.Current.Voice.FollowUpWindowSeconds);
            d.MicActive = active;
        }
        await BroadcastDevicesAsync();
    }

    public void PlaybackFinished(string connectionId)
    {
        if (!_devices.TryGetValue(connectionId, out var d)) return;
        d.StopSpeaking();
        d.FollowUpUntilUtc = DateTime.UtcNow.AddSeconds(_settings.Current.Voice.FollowUpWindowSeconds);
    }

    private Task BroadcastDevicesAsync() =>
        _screens.AllAsync("devices", Devices.Select(d => new { d.DeviceId, d.Name, d.Kind, d.MicActive }));

    // ── Entrada ──────────────────────────────────────────────────────────────

    // Fila por dispositivo com "a mais recente vence": enquanto uma fala é transcrita, só a última que chegar
    // fica esperando. Evita acumular minutos de atraso quando há ruído/mídia de fundo.
    private sealed record Utterance(byte[] Pcm, DateTime StartedUtc, bool OverSpeaker);
    private sealed class UtteranceSlot { public bool Busy; public Utterance? Pending; public EarlyEar? Early; }
    /// <summary>A fala entendida já na pausa, antes de se saber se a pessoa terminou.</summary>
    private sealed record EarlyEar(CancellationTokenSource Stop, Task<TranscriptionResult> Result);
    private readonly ConcurrentDictionary<string, UtteranceSlot> _slots = new();

    /// <summary>A pessoa começou a falar. Se há uma resposta a caminho, ela espera para não atropelar.</summary>
    public void SpeechStarted(string connectionId)
    {
        if (_devices.TryGetValue(connectionId, out var device)) device.TalkingUntilUtc = DateTime.UtcNow.AddSeconds(30);
        CancelPrefetch(); // o processador agora é de quem está falando
    }

    // ── Leitura adiantada do modelo local ────────────────────────────────────

    private readonly object _prefetchLock = new();
    private CancellationTokenSource? _prefetch;

    /// <summary>A última leitura foi interrompida ou falhou; o aquecimento tenta de novo quando ninguém estiver falando.</summary>
    public bool PrefetchPending { get { lock (_prefetchLock) return _unread && _prefetch == null; } }
    private bool _unread;

    public void CancelPrefetch() { lock (_prefetchLock) _prefetch?.Cancel(); }

    /// <summary>Roda um trabalho pesado só se ninguém estiver falando nem houver leitura em andamento, e o larga se alguém começar. Falso se não terminou.</summary>
    public async Task<bool> WhenIdleAsync(Func<CancellationToken, Task> work, CancellationToken stop)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        lock (_prefetchLock)
        {
            if (_prefetch != null) return false;
            _prefetch = cts;
        }
        try
        {
            if (IsTurnActive || _devices.Values.Any(d => d.IsTalking || d.IsSpeaking)) return false;
            await work(cts.Token);
            return true;
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return false; }
        finally { lock (_prefetchLock) if (_prefetch == cts) _prefetch = null; }
    }

    /// <summary>Deixa o modelo local com a conversa atual já lida. Falso se foi interrompido ou falhou.</summary>
    public async Task<bool> PrefetchAsync(CancellationToken stop = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        cts.CancelAfter(TimeSpan.FromMinutes(5));
        lock (_prefetchLock) { _prefetch?.Cancel(); _prefetch = cts; _unread = true; }
        try
        {
            // Depois de publicar: um turno que comece a partir daqui cancela esta leitura.
            if (IsTurnActive || _devices.Values.Any(d => d.IsTalking)) return false;
            await _agent().PrefetchAsync(Conversation, cts.Token);
            lock (_prefetchLock) if (_prefetch == cts) _unread = false;
            return true;
        }
        catch (Exception ex) when (!stop.IsCancellationRequested)
        {
            if (ex is not OperationCanceledException) _logger.LogWarning(ex, "Falha ao adiantar a leitura do modelo local.");
            return false;
        }
        finally { lock (_prefetchLock) if (_prefetch == cts) _prefetch = null; }
    }

    /// <summary>Parada há horas: a conversa nova começa agora, com tudo lido, e não na próxima fala.</summary>
    public async Task RenewIfIdleAsync()
    {
        if (!IsTurnActive && IsStale) await SwitchToAsync(FileConversationStore.CreateNew());
    }

    private bool IsStale => _settings.Current.NewConversationAfterHours is > 0 and var hours
        && Conversation.Count > 0 && DateTime.UtcNow - Conversation.LastActivityUtc > TimeSpan.FromHours(hours) && DateTime.UtcNow - _openedUtc > TimeSpan.FromHours(hours);

    private DateTime _openedUtc = DateTime.MinValue; // reabrir uma conversa antiga também conta como uso

    private static readonly TimeSpan MaxHold = TimeSpan.FromSeconds(15); // TV ligada não pode calá-la para sempre

    /// <summary>Espera a pessoa parar de falar e o que ela disse ser entendido (se completar o pedido, este turno é cancelado).</summary>
    private async Task WaitWhileTalkingAsync(DeviceInfo device, CancellationToken ct, TimeSpan atLeast = default)
    {
        var start = DateTime.UtcNow;
        while (DateTime.UtcNow - start is var waited && waited < MaxHold &&
               (waited < atLeast || device.IsTalking || (_slots.TryGetValue(device.ConnectionId, out var slot) && slot.Busy)))
            await Task.Delay(40, ct);
    }

    private int _partialBusy;
    private CancellationTokenSource? _partialStop;

    /// <summary>Legenda provisória. Uma de cada vez, e nunca enquanto há fala completa esperando transcrição.</summary>
    public async Task HandlePartialAsync(string connectionId, byte[] pcm16)
    {
        if (pcm16.Length < MinUtteranceBytes || !_stt.IsReady || !_stt.IsFast) return;
        if (_slots.Values.Any(s => s.Busy) || Interlocked.Exchange(ref _partialBusy, 1) == 1) return;
        using var stop = new CancellationTokenSource();
        try
        {
            Volatile.Write(ref _partialStop, stop);
            var text = HeardNames.Fix((await _stt.TranscribeAsync(pcm16, stop.Token)).Text.Trim());
            if (text.Length > 0) await _screens.OneAsync(connectionId, "partial", text);
        }
        catch (Exception ex) { _logger.LogDebug(ex, "Falha na legenda provisória"); }
        finally { Interlocked.CompareExchange(ref _partialStop, null, stop); Volatile.Write(ref _partialBusy, 0); }
    }

    /// <summary>A pessoa parou de falar: a legenda provisória não pode atrasar a leitura que vale.</summary>
    private void DropPartial() { try { Interlocked.Exchange(ref _partialStop, null)?.Cancel(); } catch (ObjectDisposedException) { } }

    /// <summary>
    /// A pessoa fez uma pausa curta: entende o que já foi dito enquanto o microfone espera para ver se acabou. Se acabou, a
    /// resposta começa uns 0,3 s antes; se ela continuou, este trabalho é largado no meio.
    /// </summary>
    public void HandlePause(string connectionId, byte[] pcm16)
    {
        if (pcm16.Length < MinUtteranceBytes || !_stt.IsReady || !_devices.ContainsKey(connectionId)) return;
        var slot = _slots.GetOrAdd(connectionId, _ => new UtteranceSlot());
        lock (slot)
        {
            if (slot.Busy) return;
            slot.Early?.Stop.Cancel();
            DropPartial();
            var stop = new CancellationTokenSource();
            slot.Early = new(stop, _stt.TranscribeAsync(pcm16, stop.Token));
            _ = slot.Early.Result.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); // largada: ninguém espera por ela
        }
    }

    /// <param name="paused">Só veio silêncio depois do último <see cref="HandlePause"/>: vale o que ele entendeu.</param>
    /// <param name="live">O que foi entendido enquanto a pessoa falava, no aparelho que ouve ao vivo.</param>
    public async Task HandleUtteranceAsync(string connectionId, byte[] pcm16, bool overSpeaker, bool paused = false, Task<TranscriptionResult>? live = null)
    {
        DropPartial();
        if (pcm16.Length < MinUtteranceBytes) { if (_devices.TryGetValue(connectionId, out var d)) d.TalkingUntilUtc = DateTime.MinValue; return; }
        // Quando a pessoa COMEÇOU a falar: é isso que vale para a janela de continuação, não a hora em que a transcrição ficou pronta.
        var startedUtc = DateTime.UtcNow.AddSeconds(-pcm16.Length / 32000.0);
        var slot = _slots.GetOrAdd(connectionId, _ => new UtteranceSlot());
        EarlyEar? early;
        lock (slot)
        {
            (early, slot.Early) = (slot.Early, null);
            if (!paused || live != null || slot.Busy) { early?.Stop.Cancel(); early = null; }
            if (_devices.TryGetValue(connectionId, out var device)) device.TalkingUntilUtc = DateTime.MinValue;
            if (slot.Busy)
            {
                // Vários pedaços enquanto ela transcrevia o primeiro: são a mesma fala, nenhum se perde.
                slot.Pending = slot.Pending is { } waiting && SpokenPieces.Join(waiting.Pcm, pcm16) is { } both
                    ? new(both, waiting.StartedUtc, waiting.OverSpeaker && overSpeaker)
                    : new(pcm16, startedUtc, overSpeaker);
                return;
            }
            slot.Busy = true;
        }

        Utterance? next = new(pcm16, startedUtc, overSpeaker);
        while (next is { } item)
        {
            try { await ProcessUtteranceAsync(connectionId, item.Pcm, item.StartedUtc, item.OverSpeaker, live ?? early?.Result, reads: live == null); }
            catch (Exception ex) { _logger.LogWarning(ex, "Falha ao processar fala"); }
            (early, live) = (null, null); // valiam só para a primeira
            lock (slot)
            {
                next = slot.Pending;
                slot.Pending = null;
                if (next == null) slot.Busy = false;
            }
        }
    }

    /// <summary>Depois que a janela fecha, por quanto tempo uma pergunta ou pedido ainda vale sem o nome.</summary>
    private static readonly TimeSpan RecentConversation = TimeSpan.FromMinutes(2);

    private async Task ProcessUtteranceAsync(string connectionId, byte[] pcm16, DateTime startedUtc, bool overSpeaker, Task<TranscriptionResult>? early = null, bool reads = true)
    {
        if (!_devices.TryGetValue(connectionId, out var device)) return;

        if (!_stt.IsReady)
        {
            await _screens.OneAsync(connectionId, "notice", $"Reconhecimento de voz ainda não está pronto: {_stt.Status}");
            return;
        }

        await _screens.OneAsync(connectionId, "state", new { state = "TRANSCRIBING", detail = "Entendendo...", deviceId = device.DeviceId });

        TranscriptionResult tr;
        try
        {
            tr = null!;
            if (early != null) try { tr = await early; } catch (Exception ex) { _logger.LogDebug(ex, "A leitura da pausa falhou; ouvindo de novo."); }
            tr ??= await _stt.TranscribeAsync(pcm16);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Falha no STT");
            await _screens.OneAsync(connectionId, "notice", "Falha ao transcrever o áudio.");
            return;
        }

        var text = HeardNames.Fix(tr.Text.Trim());
        _logger.LogInformation("[{Device}] ouviu ({Ms} ms): {Text}", device.Name, (int)tr.Elapsed.TotalMilliseconds, text);

        if (text.Length == 0 || tr.NoSpeechProbability > 0.85)
        {
            await SendTranscriptAsync(device, text, false, "silêncio");
            await SendIdleIfNoTurnAsync(connectionId, device);
            return;
        }

        var voice = _settings.Current.Voice;
        // A gravação pode ter pego o começo da resposta dela depois do que a pessoa disse.
        if (startedUtc < device.LastSpokeAtUtc) text = ConversationGate.TrimEcho(text, device.LastSpoken);
        Turn? active;
        lock (_turnLock) active = _activeTurn;
        var speaking = device.IsSpeaking;
        var decision = ConversationGate.Decide(text, new GateContext(
            voice.WakeWords,
            voice.RequireWakeWord,
            InFollowUpWindow: startedUtc <= device.FollowUpUntilUtc,
            TurnActive: active != null || speaking,
            CanContinueTurn: active is { Acted: false } && active.Device == device && !speaking,
            SpokenNow: speaking ? device.SpokenText : overSpeaker ? device.LastSpoken : "",
            HeardOverSpeaker: overSpeaker,
            InConversation: speaking || overSpeaker || active?.Device == device,
            RecentConversation: DateTime.UtcNow - device.FollowUpUntilUtc < RecentConversation,
            LastIgnored: DateTime.UtcNow - device.IgnoredAtUtc < TimeSpan.FromSeconds(40) ? device.LastIgnored : "",
            ForPage: _pageOpen?.Invoke() == true && Application.Agent.Pages.PageTalk.IsCommand(text)));
        (device.LastIgnored, device.IgnoredAtUtc) = decision.Reason == ConversationGate.NoWakeWord ? (text, DateTime.UtcNow) : ("", DateTime.MinValue);
        _logger.LogInformation("[{Device}] decisão: {Action} {Reason}", device.Name, decision.Action, decision.Reason);

        switch (decision.Action)
        {
            case GateAction.Ignore:
                await SendTranscriptAsync(device, text, false, decision.Reason);
                await SendIdleIfNoTurnAsync(connectionId, device);
                return;
            case GateAction.Stop:
                await SendTranscriptAsync(device, text, true, null);
                await InterruptAsync();
                device.FollowUpUntilUtc = DateTime.UtcNow.AddSeconds(voice.FollowUpWindowSeconds);
                return;
            case GateAction.Acknowledge:
                await InterruptAsync();
                await SendTranscriptAsync(device, text, true, null);
                await SpeakAsync(device, PickAcknowledgement());
                return;
        }

        var finalText = decision.Text;
        var continues = decision.Action == GateAction.Continue ? active : null;
        string? whole = null;
        if (reads && continues != null && SpokenPieces.Join(continues.Pcm, pcm16) is { } joined)
        {
            WakeWord.TryStrip(HeardNames.Fix((await _stt.TranscribeAsync(joined)).Text.Trim()), voice.WakeWords, out var full);
            whole = SpokenPieces.Best(full, continues.Text, finalText);
            _logger.LogInformation("[{Device}] fala inteira: {Text}", device.Name, whole);
        }
        await StartTurnAsync(device, finalText, decision.Addressed, continues, pcm16, whole);
    }

    public async Task HandleTextAsync(string connectionId, string text)
    {
        if (!_devices.TryGetValue(connectionId, out var device) || string.IsNullOrWhiteSpace(text)) return;
        text = text.Trim();
        await StartTurnAsync(device, text.Length > 4000 ? text[..4000] : text, addressed: true);
    }

    public async Task InterruptAsync()
    {
        CancelActiveTurn();
        foreach (var d in _devices.Values) d.StopSpeaking();
        await _screens.AllAsync("stopAudio");
    }

    // ── Conversas ────────────────────────────────────────────────────────────

    public IReadOnlyList<ConversationSummary> ListConversations() => _conversations.List();

    public Task NewConversationAsync() => SwitchToAsync(FileConversationStore.CreateNew());

    public async Task<bool> OpenConversationAsync(string id)
    {
        if (id == Conversation.Id) return true;
        if (_conversations.Load(id) is not { } c) return false;
        await SwitchToAsync(c);
        return true;
    }

    private async Task SwitchToAsync(Conversation c)
    {
        await InterruptAsync();
        Conversation = c;
        _openedUtc = DateTime.UtcNow;
        await _screens.AllAsync("conversation", ConversationPayload(c));
        _ = PrefetchAsync();
    }

    private static object ConversationPayload(Conversation c) => new
    {
        c.Id, c.Title,
        messages = c.All().Where(m => m.Role is Roles.User or Roles.Assistant && m.Content.Length > 0).TakeLast(60)
            .Select(m => new { role = m.Role, text = m.Content }),
    };

    // ── Turno do agente ──────────────────────────────────────────────────────

    public bool IsTurnActive { get { lock (_turnLock) return _activeTurn != null; } }

    private void CancelActiveTurn()
    {
        lock (_turnLock)
        {
            _activeTurn?.Cts.Cancel();
            _activeTurn = null;
        }
    }

    /// <param name="continues">Turno que esta fala completa (a pessoa fez uma pausa no meio da frase): os dois viram um pedido só.</param>
    private async Task StartTurnAsync(DeviceInfo device, string text, bool addressed, Turn? continues = null, byte[]? pcm = null, string? whole = null)
    {
        var spoken = pcm != null;
        CancelPrefetch();
        if (!IsTurnActive && IsStale) Conversation = FileConversationStore.CreateNew();

        foreach (var d in _devices.Values) d.StopSpeaking();
        await _screens.AllAsync("stopAudio");

        lock (_turnLock)
        {
            // Pode ter começado a agir entre a decisão e agora; aí vira um pedido novo, sem desfazer nada.
            if (continues is { Acted: true } || continues != _activeTurn) continues = null;
            if (continues != null)
            {
                text = whole ?? $"{continues.Text} {text}";
                addressed |= continues.Addressed;
                if (pcm != null) pcm = SpokenPieces.Join(continues.Pcm, pcm);
            }
            _activeTurn?.Cts.Cancel();
            var turn = new Turn(device, text, addressed, Conversation) { Spoken = spoken, Pcm = pcm };
            _activeTurn = turn;
            CancelPrefetch(); // pode ter começado enquanto o áudio parava
            // Espera o turno anterior terminar de se desfazer, senão os dois escreveriam no histórico ao mesmo tempo.
            var previous = _lastTurnTask;
            _lastTurnTask = Task.Run(async () =>
            {
                await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (continues != null) turn.Conversation.TruncateTo(continues.Mark);
                await RunTurnAsync(turn);
            });
        }
        await SendTranscriptAsync(device, text, true, null, continues != null);
    }

    private async Task RunTurnAsync(Turn turn)
    {
        var (device, conversation) = (turn.Device, turn.Conversation);
        var ct = turn.Cts.Token;
        var turnId = Guid.NewGuid().ToString("N")[..8];
        var audioQueue = Channel.CreateUnbounded<(string Text, string Language, ChannelReader<byte[]>? Audio)>();
        var (seq, sent) = (0, 0); // frases ditas e pedaços de áudio enviados

        // Envia o áudio na ordem certa, enquanto o próximo trecho já está sendo sintetizado.
        var audioSender = Task.Run(async () =>
        {
            await foreach (var item in audioQueue.Reader.ReadAllAsync(ct))
            {
                var hasAudio = item.Audio == null || await item.Audio.WaitToReadAsync(ct);
                await WaitWhileTalkingAsync(device, ct); // a pessoa voltou a falar: não começa por cima
                lock (_turnLock) { ct.ThrowIfCancellationRequested(); turn.Acted = true; }
                if (!hasAudio) continue; // sem voz fica a legenda, nunca outra voz
                MarkSpeaking(device, item.Text);
                if (item.Audio == null) await SendTextToSpeakAsync(device, turnId, sent++, item.Text, item.Language, ct);
                else await foreach (var wav in item.Audio.ReadAllAsync(ct)) await SendAudioAsync(device, turnId, sent++, wav, ct);
            }
        }, ct);

        try
        {
            var agent = _agent();
            var context = new ToolContext(conversation.Id, device.DeviceId, CompanionKey: device.CompanionKey);

            ct.ThrowIfCancellationRequested();
            turn.Mark = conversation.Count;
            if (turn.Spoken)
            {
                var unfinished = EndOfTurn.LooksUnfinished(turn.Text);
                if (unfinished) await _screens.AllAsync("state", new { state = "THINKING", detail = "Pode continuar...", deviceId = device.DeviceId }, ct);
                await WaitWhileTalkingAsync(device, ct, unfinished ? TimeSpan.FromSeconds(2.2) : default);
            }
            // Silêncio longo parece travamento. Só avisa se nada foi dito até lá.
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                var language = SpokenLanguage.Detect(turn.Text);
                var wait = SpokenLanguage.IsPortuguese(language) ? "Só mais um instante." : SpokenLanguage.Wait(language);
                if (Interlocked.CompareExchange(ref seq, 1, 0) == 0) audioQueue.Writer.TryWrite((wait, language, Voice(device, wait, language, ct)));
            }, ct);
            await foreach (var evt in agent.RunTurnAsync(conversation, turn.Text, context, device.Name, turn.Addressed, ct))
            {
                if (evt is AgentToolStarted) // a ferramenta só roda depois deste ponto
                {
                    await WaitWhileTalkingAsync(device, ct);
                    lock (_turnLock) { ct.ThrowIfCancellationRequested(); turn.Acted = true; }
                }
                switch (evt)
                {
                    case AgentStatus s:
                        await _screens.AllAsync("state", new { state = s.State, detail = s.Detail, deviceId = device.DeviceId }, ct);
                        break;
                    case AgentTextDelta d:
                        await _screens.AllAsync("assistantDelta", new { turnId, text = d.Text }, ct);
                        break;
                    case AgentSentence sentence:
                        Interlocked.Increment(ref seq);
                        audioQueue.Writer.TryWrite((sentence.Text, sentence.Language, Voice(device, sentence.Text, sentence.Language, ct)));
                        break;
                    case AgentToolStarted t:
                        await _screens.AllAsync("tool", new { turnId, name = t.Name, phase = "start", args = t.Arguments }, ct);
                        break;
                    case AgentShow page:
                        _ = ShowAsync(device, page);
                        break;
                    case AgentToolFinished t:
                        await _screens.AllAsync("tool", new { turnId, name = t.Name, label = ConversationAgent.Working(t.Name).TrimEnd('.'), phase = "end", ok = t.Success, preview = t.Preview, ms = (int)t.ElapsedMs }, ct);
                        break;
                    case AgentApprovalRequested a:
                        await _screens.AllAsync("approval", new { a.Request.Action, a.Request.Details, choices = a.Request.Choice?.Options.Select(o => o.Label), question = a.Request.Choice?.Question }, ct);
                        break;
                    case AgentIgnored:
                        _logger.LogInformation("[{Device}] o modelo entendeu que não era com ela.", device.Name);
                        await _screens.AllAsync("notForMe", new { turnId, text = turn.Text, targetDeviceId = device.DeviceId }, ct);
                        break;
                    case AgentTurnCompleted done:
                        Interlocked.CompareExchange(ref seq, -1, 0); // resposta sem voz: o aviso não entra mais
                        audioQueue.Writer.TryComplete();
                        await audioSender;
                        OpenFollowUp(device);
                        await _screens.AllAsync("assistantDone", new
                        {
                            turnId, text = done.Text, engine = done.Engine, model = done.Model,
                            ttftMs = done.TimeToFirstTokenMs, totalMs = done.TotalMs,
                            targetDeviceId = device.DeviceId, audioCount = sent,
                        }, CancellationToken.None);
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            await _screens.AllAsync("assistantDone", new { turnId, text = "", cancelled = true, targetDeviceId = device.DeviceId, audioCount = 0 });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erro no turno");
            await _screens.AllAsync("notice", $"Erro: {ex.Message}");
            await _screens.AllAsync("assistantDone", new { turnId, text = "", cancelled = true, targetDeviceId = device.DeviceId, audioCount = 0 });
        }
        finally
        {
            audioQueue.Writer.TryComplete();
            lock (_turnLock) { if (_activeTurn == turn) _activeTurn = null; }
            _conversations.Save(conversation);
            _ = PrefetchAsync();
        }
    }

    /// <summary>Anota o que o dispositivo vai falar. A duração é uma estimativa folgada (~80 ms por caractere);
    /// o aviso PlaybackFinished do dispositivo encerra na hora certa.</summary>
    private static void MarkSpeaking(DeviceInfo device, string text)
    {
        var from = device.SpeakingUntilUtc > DateTime.UtcNow ? device.SpeakingUntilUtc : DateTime.UtcNow.AddSeconds(1);
        if (device.SpokenText.Length == 0) device.LastSpokeAtUtc = DateTime.UtcNow;
        device.SpokenText = $"{device.SpokenText} {text}".Trim();
        device.LastSpoken = device.SpokenText;
        device.SpeakingUntilUtc = from.AddMilliseconds(text.Length * 80);
    }

    private void OpenFollowUp(DeviceInfo device)
    {
        var from = device.IsSpeaking ? device.SpeakingUntilUtc : DateTime.UtcNow;
        device.FollowUpUntilUtc = from.AddSeconds(_settings.Current.Voice.FollowUpWindowSeconds);
    }

    /// <summary>Avisa em voz alta por iniciativa própria (timer, lembrete). Falso se não há onde ou se é má hora.</summary>
    public async Task<bool> AnnounceAsync(string text, string? deviceId, IReadOnlyList<AgentMessage>? trail = null, Action<Conversation>? added = null)
    {
        if (IsTurnActive) return false;
        var devices = _devices.Values.ToList();
        var device = devices.FirstOrDefault(d => d.DeviceId == deviceId) ?? devices.FirstOrDefault(d => d.MicActive) ?? devices.FirstOrDefault();
        if (device == null || device.IsSpeaking || device.IsTalking) return false;
        foreach (var m in trail ?? []) Conversation.Add(m);
        Conversation.Add(AgentMessage.Assistant(text)); // para entender "adia mais dez minutos"
        added?.Invoke(Conversation);
        _conversations.Save(Conversation);
        await SpeakAsync(device, text);
        return true;
    }

    /// <summary>Nulo quando quem fala é o navegador.</summary>
    private ChannelReader<byte[]>? Voice(DeviceInfo device, string text, string language, CancellationToken ct) => device.OwnVoice ? null : _tts.Speak(text, ct, language);

    private Task SendTextToSpeakAsync(DeviceInfo device, string turnId, int seq, string text, string language, CancellationToken ct) =>
        _screens.AllAsync("assistantAudio", new { turnId, seq, targetDeviceId = device.DeviceId, text, language }, ct);

    private Task SendAudioAsync(DeviceInfo device, string turnId, int seq, byte[] wav, CancellationToken ct) =>
        _screens.AllAsync("assistantAudio", new { turnId, seq, targetDeviceId = device.DeviceId, audio = Convert.ToBase64String(wav) }, ct);

    private async Task SpeakAsync(DeviceInfo device, string text)
    {
        MarkSpeaking(device, text);
        OpenFollowUp(device);
        var turnId = Guid.NewGuid().ToString("N")[..8];
        var sent = 0;
        await _screens.AllAsync("assistantDelta", new { turnId, text });
        if (device.OwnVoice) await SendTextToSpeakAsync(device, turnId, sent++, text, SpokenLanguage.Portuguese, CancellationToken.None);
        else await foreach (var wav in _tts.Speak(text).ReadAllAsync()) await SendAudioAsync(device, turnId, sent++, wav, CancellationToken.None);
        await _screens.AllAsync("assistantDone", new { turnId, text, targetDeviceId = device.DeviceId, audioCount = sent, engine = "local", model = "" });
    }

    /// <summary>Abre a página para quem pediu. Se o aparelho não conseguir, a própria tela tenta e, se for bloqueada, mostra um botão.</summary>
    private async Task ShowAsync(DeviceInfo device, AgentShow page)
    {
        var opened = false;
        try { opened = _open != null && await _open(device, page); }
        catch (Exception ex) { _logger.LogWarning(ex, "A página não abriu; a tela tenta."); }
        await _screens.OneAsync(device.ConnectionId, "page", new { url = page.Url, title = page.Title, opened });
    }

    private static readonly string[] Acks = ["Oi! Tô aqui.", "Pode falar.", "Sim?", "Tô ouvindo.", "Fala comigo."];
    private static string PickAcknowledgement() => Acks[Random.Shared.Next(Acks.Length)];

    private Task SendTranscriptAsync(DeviceInfo device, string text, bool accepted, string? reason, bool continues = false) =>
        _screens.AllAsync("transcript", new { deviceId = device.DeviceId, deviceName = device.Name, text, accepted, reason, continues });

    private Task SendIdleIfNoTurnAsync(string connectionId, DeviceInfo device) =>
        IsTurnActive ? Task.CompletedTask : _screens.OneAsync(connectionId, "state", new { state = "IDLE", detail = "", deviceId = device.DeviceId });
}

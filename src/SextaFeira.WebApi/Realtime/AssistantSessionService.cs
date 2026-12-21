using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.Infrastructure.Voice;

namespace SextaFeira.WebApi.Realtime;

public sealed class DeviceInfo
{
    public required string ConnectionId { get; init; }
    public required string DeviceId { get; init; }
    public string Name { get; set; } = "Dispositivo";
    public string Kind { get; set; } = "desktop";
    public bool MicActive { get; set; }
    public DateTime ConnectedAtUtc { get; init; } = DateTime.UtcNow;
    public DateTime FollowUpUntilUtc { get; set; } = DateTime.MinValue;
    /// <summary>O que este dispositivo está falando agora e até quando, no máximo, deve durar.</summary>
    public string SpokenText { get; set; } = "";
    public DateTime SpeakingUntilUtc { get; set; } = DateTime.MinValue;
    public bool IsSpeaking => SpokenText.Length > 0 && DateTime.UtcNow < SpeakingUntilUtc;
    public void StopSpeaking() { SpokenText = ""; SpeakingUntilUtc = DateTime.MinValue; }
}

/// <summary>
/// Coordena a conversa entre todos os dispositivos: recebe fala/texto, decide se é para a assistente
/// (palavra de ativação / janela de continuação), roda o agente e devolve texto + áudio frase a frase.
/// </summary>
public sealed class AssistantSessionService
{
    private const int MinUtteranceBytes = 16000 * 2 * 3 / 10; // 300 ms

    private readonly IHubContext<AssistantHub> _hub;
    private readonly IServiceScopeFactory _scopes;
    private readonly ISpeechToText _stt;
    private readonly ITextToSpeech _tts;
    private readonly ISettingsStore _settings;
    private readonly ILogger<AssistantSessionService> _logger;
    private readonly ConcurrentDictionary<string, DeviceInfo> _devices = new();
    private readonly object _turnLock = new();
    private readonly FileConversationStore _conversations;
    private readonly CloudTranscriber _cloud;
    private Turn? _activeTurn;
    private Task _lastTurnTask = Task.CompletedTask;

    /// <summary>Um pedido em andamento.</summary>
    private sealed class Turn(DeviceInfo device, string text, bool addressed, Conversation conversation)
    {
        public DeviceInfo Device { get; } = device;
        public string Text { get; } = text;
        public bool Addressed { get; } = addressed;
        public Conversation Conversation { get; } = conversation;
        public DateTime StartedAtUtc { get; } = DateTime.UtcNow;
        public CancellationTokenSource Cts { get; } = new(TimeSpan.FromMinutes(10));
        /// <summary>Já falou algo ou usou uma ferramenta: não dá mais para refazer do zero.</summary>
        public bool Acted { get; set; }
        /// <summary>Tamanho do histórico antes deste turno.</summary>
        public int Mark { get; set; } = -1;
    }

    public Conversation Conversation { get; private set; }

    public AssistantSessionService(IHubContext<AssistantHub> hub, IServiceScopeFactory scopes, ISpeechToText stt,
        ITextToSpeech tts, ISettingsStore settings, FileConversationStore conversations, CloudTranscriber cloud, ILogger<AssistantSessionService> logger)
    {
        _hub = hub;
        _scopes = scopes;
        _stt = stt;
        _tts = tts;
        _settings = settings;
        _logger = logger;
        _conversations = conversations;
        _cloud = cloud;
        // Retoma a última conversa depois de um reinício.
        Conversation = (conversations.List(1).FirstOrDefault() is { } last ? conversations.Load(last.Id) : null) ?? FileConversationStore.CreateNew();
    }

    public IReadOnlyList<DeviceInfo> Devices => _devices.Values.OrderBy(d => d.ConnectedAtUtc).ToList();

    // ── Dispositivos ─────────────────────────────────────────────────────────

    public async Task RegisterAsync(string connectionId, string deviceId, string name, string kind)
    {
        _devices[connectionId] = new DeviceInfo { ConnectionId = connectionId, DeviceId = deviceId, Name = name, Kind = kind };
        await _hub.Clients.Client(connectionId).SendAsync("conversation", ConversationPayload(Conversation));
        await BroadcastDevicesAsync();
    }

    public async Task UnregisterAsync(string connectionId)
    {
        _devices.TryRemove(connectionId, out _);
        _slots.TryRemove(connectionId, out _);
        await BroadcastDevicesAsync();
    }

    public async Task SetMicStateAsync(string connectionId, bool active)
    {
        if (_devices.TryGetValue(connectionId, out var d)) d.MicActive = active;
        await BroadcastDevicesAsync();
    }

    public void PlaybackFinished(string connectionId)
    {
        if (!_devices.TryGetValue(connectionId, out var d)) return;
        d.StopSpeaking();
        d.FollowUpUntilUtc = DateTime.UtcNow.AddSeconds(_settings.Current.Voice.FollowUpWindowSeconds);
    }

    private Task BroadcastDevicesAsync() =>
        _hub.Clients.All.SendAsync("devices", Devices.Select(d => new { d.DeviceId, d.Name, d.Kind, d.MicActive }));

    // ── Entrada ──────────────────────────────────────────────────────────────

    // Fila por dispositivo com "a mais recente vence": enquanto uma fala é transcrita, só a última que chegar
    // fica esperando. Evita acumular minutos de atraso quando há ruído/mídia de fundo.
    private sealed class UtteranceSlot { public bool Busy; public (byte[] Pcm, DateTime StartedUtc)? Pending; }
    private readonly ConcurrentDictionary<string, UtteranceSlot> _slots = new();

    public async Task HandleUtteranceAsync(string connectionId, byte[] pcm16)
    {
        if (pcm16.Length < MinUtteranceBytes) return;
        // Quando a pessoa COMEÇOU a falar: é isso que vale para a janela de continuação, não a hora em que a transcrição ficou pronta.
        var startedUtc = DateTime.UtcNow.AddSeconds(-pcm16.Length / 32000.0);
        var slot = _slots.GetOrAdd(connectionId, _ => new UtteranceSlot());
        lock (slot)
        {
            if (slot.Busy)
            {
                if (slot.Pending != null) _logger.LogDebug("Descartando fala antiga pendente de {Connection}", connectionId);
                slot.Pending = (pcm16, startedUtc);
                return;
            }
            slot.Busy = true;
        }

        (byte[] Pcm, DateTime StartedUtc)? next = (pcm16, startedUtc);
        while (next is { } item)
        {
            try { await ProcessUtteranceAsync(connectionId, item.Pcm, item.StartedUtc); }
            catch (Exception ex) { _logger.LogWarning(ex, "Falha ao processar fala"); }
            lock (slot)
            {
                next = slot.Pending;
                slot.Pending = null;
                if (next == null) slot.Busy = false;
            }
        }
    }

    private async Task ProcessUtteranceAsync(string connectionId, byte[] pcm16, DateTime startedUtc)
    {
        if (!_devices.TryGetValue(connectionId, out var device)) return;

        if (!_stt.IsReady)
        {
            await _hub.Clients.Client(connectionId).SendAsync("notice", $"Reconhecimento de voz ainda não está pronto: {_stt.Status}");
            return;
        }

        await _hub.Clients.Client(connectionId).SendAsync("state", new { state = "TRANSCRIBING", detail = "Entendendo...", deviceId = device.DeviceId });

        TranscriptionResult tr;
        try { tr = await _stt.TranscribeAsync(pcm16); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Falha no STT");
            await _hub.Clients.Client(connectionId).SendAsync("notice", "Falha ao transcrever o áudio.");
            return;
        }

        var text = tr.Text.Trim();
        _logger.LogInformation("[{Device}] ouviu ({Ms} ms): {Text}", device.Name, (int)tr.Elapsed.TotalMilliseconds, text);

        if (text.Length == 0 || tr.NoSpeechProbability > 0.85)
        {
            await SendTranscriptAsync(device, text, false, "silêncio");
            await SendIdleIfNoTurnAsync(connectionId, device);
            return;
        }

        var voice = _settings.Current.Voice;
        Turn? active;
        lock (_turnLock) active = _activeTurn;
        var speaking = device.IsSpeaking;
        var decision = ConversationGate.Decide(text, new GateContext(
            voice.WakeWords,
            voice.RequireWakeWord,
            InFollowUpWindow: startedUtc <= device.FollowUpUntilUtc,
            TurnActive: active != null || speaking,
            CanContinueTurn: active is { Acted: false } && active.Device == device && !speaking &&
                             startedUtc - active.StartedAtUtc < TimeSpan.FromSeconds(6),
            SpokenNow: speaking ? device.SpokenText : ""));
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

        // Só daqui para baixo a fala é com ela; só então o áudio pode ir para a transcrição na nuvem (se ativada).
        var finalText = decision.Text;
        if (await _cloud.TranscribeAsync(pcm16) is { Length: > 0 } better)
        {
            WakeWord.TryStrip(better, voice.WakeWords, out var command);
            if (command.Length > 0) finalText = command;
        }

        var continues = decision.Action == GateAction.Continue ? active : null;
        await StartTurnAsync(device, finalText, decision.Addressed, continues);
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
        await _hub.Clients.All.SendAsync("stopAudio");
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
        await _hub.Clients.All.SendAsync("conversation", ConversationPayload(c));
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
    private async Task StartTurnAsync(DeviceInfo device, string text, bool addressed, Turn? continues = null)
    {
        await SendTranscriptAsync(device, text, true, null);

        var idleHours = _settings.Current.NewConversationAfterHours;
        if (idleHours > 0 && Conversation.Count > 0 && !IsTurnActive && DateTime.UtcNow - Conversation.LastActivityUtc > TimeSpan.FromHours(idleHours))
            Conversation = FileConversationStore.CreateNew();

        foreach (var d in _devices.Values) d.StopSpeaking();
        await _hub.Clients.All.SendAsync("stopAudio");

        lock (_turnLock)
        {
            // Pode ter começado a agir entre a decisão e agora; aí vira um pedido novo, sem desfazer nada.
            if (continues is { Acted: true } || continues != _activeTurn) continues = null;
            if (continues != null) { text = $"{continues.Text} {text}"; addressed |= continues.Addressed; }
            _activeTurn?.Cts.Cancel();
            var turn = new Turn(device, text, addressed, Conversation);
            _activeTurn = turn;
            // Espera o turno anterior terminar de se desfazer, senão os dois escreveriam no histórico ao mesmo tempo.
            var previous = _lastTurnTask;
            _lastTurnTask = Task.Run(async () =>
            {
                await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (continues != null) turn.Conversation.TruncateTo(continues.Mark);
                await RunTurnAsync(turn);
            });
        }
    }

    private async Task RunTurnAsync(Turn turn)
    {
        var (device, conversation) = (turn.Device, turn.Conversation);
        var ct = turn.Cts.Token;
        var turnId = Guid.NewGuid().ToString("N")[..8];
        var audioQueue = Channel.CreateUnbounded<(int Seq, string Text, Task<byte[]> Audio)>();
        var seq = 0;

        // Envia o áudio na ordem certa, enquanto o próximo trecho já está sendo sintetizado.
        var audioSender = Task.Run(async () =>
        {
            await foreach (var item in audioQueue.Reader.ReadAllAsync(ct))
            {
                byte[] audio;
                try { audio = await item.Audio; } catch (OperationCanceledException) { return; } catch { audio = []; }
                ct.ThrowIfCancellationRequested();
                await _hub.Clients.All.SendAsync("assistantAudio", new
                {
                    turnId, seq = item.Seq, text = item.Text, targetDeviceId = device.DeviceId,
                    audio = audio.Length > 0 ? Convert.ToBase64String(audio) : null,
                }, ct);
            }
        }, ct);

        try
        {
            using var scope = _scopes.CreateScope();
            var agent = scope.ServiceProvider.GetRequiredService<ConversationAgent>();
            var context = new ToolContext(conversation.Id, device.DeviceId);

            ct.ThrowIfCancellationRequested();
            turn.Mark = conversation.Count;
            await foreach (var evt in agent.RunTurnAsync(conversation, turn.Text, context, device.Name, turn.Addressed, ct))
            {
                if (evt is AgentSentence or AgentToolStarted)
                    lock (_turnLock) { ct.ThrowIfCancellationRequested(); turn.Acted = true; }
                switch (evt)
                {
                    case AgentStatus s:
                        await _hub.Clients.All.SendAsync("state", new { state = s.State, detail = s.Detail, deviceId = device.DeviceId }, ct);
                        break;
                    case AgentTextDelta d:
                        await _hub.Clients.All.SendAsync("assistantDelta", new { turnId, text = d.Text }, ct);
                        break;
                    case AgentSentence sentence:
                        MarkSpeaking(device, sentence.Text);
                        audioQueue.Writer.TryWrite((seq++, sentence.Text, _tts.SynthesizeAsync(sentence.Text, ct)));
                        break;
                    case AgentToolStarted t:
                        await _hub.Clients.All.SendAsync("tool", new { turnId, name = t.Name, phase = "start", args = t.Arguments }, ct);
                        break;
                    case AgentToolFinished t:
                        await _hub.Clients.All.SendAsync("tool", new { turnId, name = t.Name, phase = "end", ok = t.Success, preview = t.Preview, ms = (int)t.ElapsedMs }, ct);
                        break;
                    case AgentIgnored:
                        _logger.LogInformation("[{Device}] o modelo entendeu que não era com ela.", device.Name);
                        await _hub.Clients.All.SendAsync("notForMe", new { turnId, text = turn.Text, targetDeviceId = device.DeviceId }, ct);
                        break;
                    case AgentTurnCompleted done:
                        audioQueue.Writer.TryComplete();
                        await audioSender;
                        OpenFollowUp(device);
                        await _hub.Clients.All.SendAsync("assistantDone", new
                        {
                            turnId, text = done.Text, engine = done.Engine, model = done.Model,
                            ttftMs = done.TimeToFirstTokenMs, totalMs = done.TotalMs,
                            targetDeviceId = device.DeviceId, audioCount = seq,
                        }, CancellationToken.None);
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            await _hub.Clients.All.SendAsync("assistantDone", new { turnId, text = "", cancelled = true, targetDeviceId = device.DeviceId, audioCount = 0 });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erro no turno");
            await _hub.Clients.All.SendAsync("notice", $"Erro: {ex.Message}");
            await _hub.Clients.All.SendAsync("assistantDone", new { turnId, text = "", cancelled = true, targetDeviceId = device.DeviceId, audioCount = 0 });
        }
        finally
        {
            audioQueue.Writer.TryComplete();
            lock (_turnLock) { if (_activeTurn == turn) _activeTurn = null; }
            _conversations.Save(conversation);
        }
    }

    /// <summary>Anota o que o dispositivo vai falar. A duração é uma estimativa folgada (~80 ms por caractere);
    /// o aviso PlaybackFinished do dispositivo encerra na hora certa.</summary>
    private static void MarkSpeaking(DeviceInfo device, string text)
    {
        var from = device.SpeakingUntilUtc > DateTime.UtcNow ? device.SpeakingUntilUtc : DateTime.UtcNow.AddSeconds(1);
        device.SpokenText = $"{device.SpokenText} {text}".Trim();
        device.SpeakingUntilUtc = from.AddMilliseconds(text.Length * 80);
    }

    private void OpenFollowUp(DeviceInfo device)
    {
        var from = device.IsSpeaking ? device.SpeakingUntilUtc : DateTime.UtcNow;
        device.FollowUpUntilUtc = from.AddSeconds(_settings.Current.Voice.FollowUpWindowSeconds);
    }

    /// <summary>Avisa em voz alta por iniciativa própria (timer, lembrete). Falso se não há onde ou se é má hora.</summary>
    public async Task<bool> AnnounceAsync(string text, string? deviceId)
    {
        if (IsTurnActive) return false;
        var devices = _devices.Values.ToList();
        var device = devices.FirstOrDefault(d => d.DeviceId == deviceId) ?? devices.FirstOrDefault(d => d.MicActive) ?? devices.FirstOrDefault();
        if (device == null || device.IsSpeaking) return false;
        Conversation.Add(AgentMessage.Assistant(text)); // para entender "adia mais dez minutos"
        _conversations.Save(Conversation);
        await SpeakAsync(device, text);
        return true;
    }

    private async Task SpeakAsync(DeviceInfo device, string text)
    {
        MarkSpeaking(device, text);
        OpenFollowUp(device);
        var turnId = Guid.NewGuid().ToString("N")[..8];
        var audio = await _tts.SynthesizeAsync(text);
        await _hub.Clients.All.SendAsync("assistantDelta", new { turnId, text });
        await _hub.Clients.All.SendAsync("assistantAudio", new
        {
            turnId, seq = 0, text, targetDeviceId = device.DeviceId,
            audio = audio.Length > 0 ? Convert.ToBase64String(audio) : null,
        });
        await _hub.Clients.All.SendAsync("assistantDone", new { turnId, text, targetDeviceId = device.DeviceId, audioCount = 1, engine = "local", model = "" });
    }

    private static readonly string[] Acks = ["Oi! Tô aqui.", "Pode falar.", "Sim?", "Tô ouvindo.", "Fala comigo."];
    private static string PickAcknowledgement() => Acks[Random.Shared.Next(Acks.Length)];

    private Task SendTranscriptAsync(DeviceInfo device, string text, bool accepted, string? reason) =>
        _hub.Clients.All.SendAsync("transcript", new { deviceId = device.DeviceId, deviceName = device.Name, text, accepted, reason });

    private Task SendIdleIfNoTurnAsync(string connectionId, DeviceInfo device) =>
        IsTurnActive ? Task.CompletedTask : _hub.Clients.Client(connectionId).SendAsync("state", new { state = "IDLE", detail = "", deviceId = device.DeviceId });
}

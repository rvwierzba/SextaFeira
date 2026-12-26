using Microsoft.AspNetCore.SignalR;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Realtime;

namespace SextaFeira.WebApi.Realtime;

/// <summary>Canal em tempo real com cada dispositivo (PC, celular, tablet...).</summary>
public sealed class AssistantHub : Hub
{
    private readonly AssistantSessionService _session;

    private readonly ProgrammerBridge _programmers;

    private readonly BrowserLocator _locator;

    public AssistantHub(AssistantSessionService session, ProgrammerBridge programmers, BrowserLocator locator) => (_session, _programmers, _locator) = (session, programmers, locator);

    /// <summary>Onde este aparelho está, com a permissão dada no navegador. Vazio: não pode ou não quer dizer.</summary>
    public void Position(double? latitude, double? longitude, double? accuracy) => _locator.Answer(_session.Device(Context.ConnectionId)?.DeviceId, latitude, longitude, accuracy);

    /// <summary>Este aparelho recebeu do ajudante a chave que o libera para pedir mudanças no código.</summary>
    public async Task PairCompanion(string key)
    {
        if (key.Length is < 32 or > 128) return;
        _session.Pair(Context.ConnectionId, key);
        await Groups.AddToGroupAsync(Context.ConnectionId, ProgrammerBridge.Screens(key));
        await Clients.Caller.SendAsync("programmer", _programmers.View(key));
        await Clients.Caller.SendAsync("pageView", _programmers.PageOf(key));
    }

    /// <summary>Botões do cartão de mudanças: o clique da pessoa já é a autorização.</summary>
    public Task<CompanionReply> CodeAction(string action) =>
        _programmers.ActAsync(_session.Device(Context.ConnectionId)?.CompanionKey, action);

    private string? Key => _session.Device(Context.ConnectionId)?.CompanionKey;

    /// <summary>A janela de navegador: o que a pessoa faz nela com o mouse e o teclado.</summary>
    public Task PageInput(PageInput input) => _programmers.InputAsync(Key, input);
    public Task PagePlace(double x, double y, double width, double height) => _programmers.PlaceAsync(Key, width, height);
    public Task PageButton(string action) => PageActions.Buttons.Contains(action) ? _programmers.DoAsync(Key, new(action), Context.ConnectionAborted) : Task.CompletedTask;

    public Task Register(string deviceId, string name, string kind) =>
        _session.RegisterAsync(Context.ConnectionId, deviceId, name, kind);

    public Task SetMicState(bool active) => _session.SetMicStateAsync(Context.ConnectionId, active);

    /// <summary>Uma fala completa: PCM 16-bit mono 16 kHz (segmentada no cliente por detecção de voz).</summary>
    /// <remarks>Chega em base64 porque o protocolo JSON do SignalR não transporta Uint8Array.</remarks>
    /// <param name="overSpeaker">A gravação começou enquanto a voz dela tocava neste dispositivo.</param>
    public void SendUtterance(string pcm16Base64, bool overSpeaker)
    {
        // Não bloqueia o canal enquanto transcreve (o SignalR processa uma chamada por vez por cliente).
        var connectionId = Context.ConnectionId;
        var pcm = Convert.FromBase64String(pcm16Base64);
        _ = Task.Run(() => _session.HandleUtteranceAsync(connectionId, pcm, overSpeaker));
    }

    /// <summary>Pausa curta: o que já foi dito começa a ser entendido (ver HandlePause).</summary>
    public void SendPause(string pcm16Base64) => _session.HandlePause(Context.ConnectionId, Convert.FromBase64String(pcm16Base64));

    /// <summary>A fala terminou na última pausa enviada.</summary>
    public void SendPausedUtterance(string pcm16Base64)
    {
        var connectionId = Context.ConnectionId;
        var pcm = Convert.FromBase64String(pcm16Base64);
        _ = Task.Run(() => _session.HandleUtteranceAsync(connectionId, pcm, overSpeaker: false, paused: true));
    }

    /// <summary>A pessoa escolheu a voz do Google neste navegador: ele recebe o texto das frases e fala.</summary>
    public void UseOwnVoice(bool on) => _session.UseOwnVoice(Context.ConnectionId, on);

    public void SpeechStarted() => _session.SpeechStarted(Context.ConnectionId);

    /// <summary>O que foi dito até agora, com a pessoa ainda falando. Só alimenta a legenda; nada é decidido com isso.</summary>
    public void SendPartial(string pcm16Base64)
    {
        var connectionId = Context.ConnectionId;
        var pcm = Convert.FromBase64String(pcm16Base64);
        _ = Task.Run(() => _session.HandlePartialAsync(connectionId, pcm));
    }

    public Task SendText(string text) => _session.HandleTextAsync(Context.ConnectionId, text);

    public Task Interrupt() => _session.InterruptAsync();

    public void PlaybackFinished() => _session.PlaybackFinished(Context.ConnectionId);

    public Task NewConversation() => _session.NewConversationAsync();

    public Task<bool> OpenConversation(string id) => _session.OpenConversationAsync(id);

    public override Task OnDisconnectedAsync(Exception? exception) => _session.UnregisterAsync(Context.ConnectionId);
}

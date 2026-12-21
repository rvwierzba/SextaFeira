using Microsoft.AspNetCore.SignalR;

namespace SextaFeira.WebApi.Realtime;

/// <summary>Canal em tempo real com cada dispositivo (PC, celular, tablet...).</summary>
public sealed class AssistantHub : Hub
{
    private readonly AssistantSessionService _session;

    public AssistantHub(AssistantSessionService session) => _session = session;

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
